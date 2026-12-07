using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

/// <summary>有效信用政策及原版本读取。完整敞口、预留和最终销售动作由各自 Owner 完成。</summary>
public sealed class CreditPolicyOwnerV1(CP6Context db, IamAdministrationV1 iam, IHttpContextAccessor http,
    ManufacturingFinanceScopeV1 finance, CreditGlRegistryV1 registry, BusinessPartnerFinanceReferenceReader partners, TimeProvider clock)
{
    private readonly CreditRegistryStoreV1 store = new(db);

    public Task<CreditPolicyViewV1> ReadEffectiveAsync(Guid context, string? legalEntityId, string? action, string? asOf,
        CancellationToken ct)
        => ReadWithContext(context, async (ledger, actor, token) =>
        {
            if (!CreditPolicyWireV1.Action(action)) throw Error("CREDIT_ACTION_INVALID", 400);
            if (legalEntityId is not null && !Id(legalEntityId)) throw Error("CREDIT_LEGAL_ENTITY_INVALID", 400);
            var instant = clock.GetUtcNow();
            if (asOf is not null && !Utc(asOf, out instant)) throw Error("CREDIT_AS_OF_INVALID", 400);
            var modesVisible = await store.RequireReader(actor, token, allowModeRedaction: true);
            var target = await store.LockReadableLedger(ledger, actor, token);
            var policy = await Effective(ledger, target, action!, instant, token, legalEntityId)
                ?? throw Error("POLICY_UNAVAILABLE");
            return new CreditPolicyViewV1(CreditPolicyWireV1.Reference(policy), policy.Scope, policy.Status,
                policy.EffectiveFrom, policy.EffectiveTo, policy.PolicyCurrency, action!, modesVisible,
                modesVisible ? policy.MissingLimitMode : null, modesVisible ? policy.ZeroLimitMode : null,
                policy.ExposureRules.Select(rule => rule.Kind).ToArray(), modesVisible ? policy.ReservationTtlSeconds : null,
                $"\"{policy.Digest}\"", UtcText(instant), modesVisible ? [] : ["missingLimitMode", "zeroLimitMode", "reservationTtlSeconds"]);
        }, ct);

    public Task<CreditBindingUseV1> ReadUseAsync(Guid context, string operationKey, CancellationToken ct)
        => ReadWithContext(context, (ledger, actor, token) => registry.ReadUseInUowAsync(ledger, actor, operationKey, token), ct);

    private async Task<T> ReadWithContext<T>(Guid context, Func<Guid, Guid, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        if (context == Guid.Empty) throw GlSourceWireV1.Hidden();
        try
        {
            return await iam.ExecuteWithKnownAbortAsync(null, _ => Task.FromResult(CurrentPermissionContext.RequireCurrentUser(db, http)),
                async (current, token) =>
                {
                    var ledger = await finance.RequireContextAsync(context, current.UserId, token);
                    var result = await read(ledger.Id, current.UserId, token);
                    var final = await finance.RequireContextAsync(context, current.UserId, token);
                    if (final.Id != ledger.Id || final.Scope(db.CurrentTenantId) != ledger.Scope(db.CurrentTenantId))
                        throw GlSourceWireV1.Hidden();
                    return result;
                }, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw GlSourceWireV1.Hidden();
        }
        catch (CurrentPermissionUnavailableException)
        {
            throw GlSourceWireV1.Hidden();
        }
        catch (IamAdministrationExceptionV1 error)
        {
            throw error.Status == 403 ? GlSourceWireV1.Hidden() : Error(error.Message, error.Status);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            throw GlSourceWireV1.Hidden();
        }
        catch (DbException)
        {
            throw Error("CREDIT_STORE_UNAVAILABLE", 503);
        }
    }

    internal async Task<CreditPolicyVersionV1> RegisterInUowAsync(Guid ledger, Guid actor, CreditPolicyVersionV1 policy,
        CancellationToken ct)
    {
        var target = await store.ReadableLedger(ledger, actor, ct);
        await store.Hold(ledger, true, ct);
        await store.RequireRegistrar(ledger, actor, "POLICY", ct);
        CreditPolicyWireV1.Validate(policy);
        await RequireRoot(ledger, target, policy.Scope, ct);
        var original = await store.ReadPolicy(ledger, policy.PolicyId, policy.Version, ct);
        if (original is not null)
        {
            if (!original.AsSpan().SequenceEqual(Bytes(policy))) throw Error("CREDIT_POLICY_VERSION_CONFLICT", 409);
            return Read<CreditPolicyVersionV1>(original);
        }

        if (policy.PredecessorRef is { } predecessor)
        {
            var old = await store.ReadPolicy(ledger, predecessor.Id, predecessor.Version, ct);
            Require(old is not null && CreditPolicyWireV1.Reference(Read<CreditPolicyVersionV1>(old)) == predecessor
                && predecessor.Id == policy.PolicyId && Earlier(predecessor.Version, policy.Version), "CREDIT_POLICY_PREDECESSOR_INVALID");
        }
        if (policy.Status == "ACTIVE" && !await IsApproved(ledger, policy, ct, committedOnly: false))
            throw Error("POLICY_UNAVAILABLE");
        Utc(policy.EffectiveFrom, out var from);
        var until = Utc(policy.EffectiveTo, out var to) ? to : (DateTimeOffset?)null;
        try { await store.InsertPolicy(ledger, actor, policy, from, until, ct); }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.ExclusionViolation
            && error.ConstraintName == "credit_policy_intervals_disjoint")
        {
            throw Error("CREDIT_POLICY_INTERVAL_CONFLICT", 409);
        }
        return policy;
    }

    internal async Task<CreditPolicyVersionV1?> EffectiveInUowAsync(Guid ledger, Guid actor, string action, DateTimeOffset asOf,
        CancellationToken ct)
    {
        var target = await store.ReadableLedger(ledger, actor, ct);
        return await Effective(ledger, target, action, asOf, ct);
    }

    private async Task<CreditPolicyVersionV1?> Effective(Guid ledger, GlLedgerV1 target, string action, DateTimeOffset asOf,
        CancellationToken ct, string? legalEntityId = null)
    {
        await store.Hold(ledger, false, ct);
        var root = await store.ReadRoot(ledger, ct, committedOnly: true);
        if (legalEntityId is not null && (root is null || Read<CreditScopeV1>(root.Source).LegalEntityId != legalEntityId))
            throw GlSourceWireV1.Hidden();
        if (root is null || !root.Target.AsSpan().SequenceEqual(Bytes(target.Scope(db.CurrentTenantId)))) return null;
        var rows = await store.EffectivePolicies(ledger, action, asOf.ToUniversalTime(), ct);
        if (rows.Length != 1) return null;
        var policy = Read<CreditPolicyVersionV1>(rows[0]);
        if (!root.Source.AsSpan().SequenceEqual(Bytes(policy.Scope))
            || !await IsApproved(ledger, policy, ct, committedOnly: true)) return null;
        return policy;
    }

    // 主线伙伴 Owner 查客户、原链接、发布前沿及读权。缺证与已核证的空额度是两个分支。
    internal async Task<CreditLimitResultV1> ReadCurrentPartnerLimitInUowAsync(OperationsAccessV1 access, Guid context,
        Guid bp, string action, CancellationToken ct)
    {
        store.RequireTransaction();
        if (!access.OwnsContext(db)) throw Error("CREDIT_NATIVE_UOW_REQUIRED", 503);
        var ledger = await finance.RequireContextAsync(context, access.ActorId, ct);
        // 先取伙伴的同事务读门，再进入信用政策门。
        var source = await partners.ReadProfileReferenceAsync(access, db.Database.CurrentTransaction!.GetDbTransaction(),
            bp, context, ledger.LegalEntityKey, BusinessPartnerFinanceReferenceReader.CreditMaster, ct);
        var policy = await EffectiveInUowAsync(ledger.Id, access.ActorId, action, clock.GetUtcNow(), ct);
        if (policy is null) return new("POLICY_UNAVAILABLE", null, null);
        if (source is not { Availability: "FOUND", Enabled: true,
            Reference: { Owner: "FIN-CREDIT", Purpose: "BP_CREDIT_MASTER_REFERENCE" } }
            || source.CreditLimit is not null && source.Currency != policy.PolicyCurrency)
            return new("LIMIT_UNPROVEN", null, null);
        return CreditPolicyWireV1.ApplyLimit(policy, source.CreditLimit);
    }

    private async Task RequireRoot(Guid ledger, GlLedgerV1 target, CreditScopeV1 scope, CancellationToken ct)
    {
        var root = await store.ReadRoot(ledger, ct);
        Require(root is not null && root.Source.AsSpan().SequenceEqual(Bytes(scope))
            && root.Target.AsSpan().SequenceEqual(Bytes(target.Scope(db.CurrentTenantId))), "SCOPE_BINDING_MISSING");
    }

    private async Task<bool> IsApproved(Guid ledger, CreditPolicyVersionV1 policy, CancellationToken ct, bool committedOnly)
    {
        // 专业证据必须绑定这一政策修订及其摘要。
        var claim = new { policy.Scope, policy.PolicyId, policy.Version, policy.Digest };
        return policy.ApprovedByOwnerRef is { } approval
            && await store.HasEvidence(ledger, "POLICY_APPROVAL", approval, claim, ct, committedOnly)
            && (!CreditPolicyWireV1.NeedsUnlimitedProof(policy) || policy.UnlimitedReasonRef is { } reason
                && await store.HasEvidence(ledger, "EXPLICIT_UNLIMITED_REASON", reason, claim, ct, committedOnly));
    }

    private static bool Earlier(string first, string second) =>
        first.Length < second.Length || first.Length == second.Length && string.CompareOrdinal(first, second) < 0;
}
