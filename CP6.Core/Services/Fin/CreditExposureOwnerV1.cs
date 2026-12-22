using System.Data;
using System.Data.Common;
using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.Contracts.FinCredit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

public sealed record CreditMoneyV1(string Currency, string Amount);
public sealed record CreditSafeMoneyV1(CreditMoneyV1? Value, string Visibility, string[] ReasonCodes)
{
    internal static CreditSafeMoneyV1 Known(string currency, string amount) => new(new(currency, amount), "VISIBLE", []);
    internal static CreditSafeMoneyV1 Unknown { get; } = new(null, "UNPROVEN", ["EXPOSURE_UNKNOWN"]);
    internal static CreditSafeMoneyV1 Redacted { get; } = new(null, "REDACTED", []);
}

public sealed record CreditExposureFrontierV1(string SourceOwner, string CommitSequence, string Digest);
public sealed record CreditReservationDeductionV1(string SourceDigest, Guid ReservationId, string ETag, string Delta);
public sealed record CreditExposureViewV1(string Completeness, string[] ReasonCodes, string? SourceAsOf,
    CreditSafeMoneyV1 ArBookedExposure, CreditSafeMoneyV1 OrderUnbilledExposure,
    CreditSafeMoneyV1 ActiveReservedDelta, CreditSafeMoneyV1 TotalExposure,
    CreditExposureFrontierV1[] Frontiers, string? Digest)
{
    // 未扣除份额的历史切点沿用原有字节表示。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CreditReservationDeductionV1? Deduction { get; init; }
    public bool IsExecutionPermit => false;
}

public sealed record PartnerCreditContextV1(Guid PartnerId, CreditRefV1? PartnerRef, CreditPolicyRefV1? PolicyRef,
    CreditSafeMoneyV1 Limit, CreditExposureViewV1 Exposure, string Availability, string AsOf)
{
    public string Completeness => Exposure.Completeness;
    public CreditSafeMoneyV1 BookedExposure => Exposure.ArBookedExposure;
    public CreditSafeMoneyV1 ActiveReserved => Exposure.ActiveReservedDelta;
    public string[] ReasonCodes => Exposure.ReasonCodes;
    public string[] RedactedFields => Exposure.ArBookedExposure.Visibility == "REDACTED"
        ? ["bookedExposure", "activeReserved", "limit", "exposure"] : [];
    public bool IsExecutionPermit => false;
}

public sealed record OrderCreditContextV1(CreditEvaluationSubjectV1? Subject, CreditRefV1? PermissionSnapshotRef,
    CreditPolicyRefV1? PolicyRef, string? OrderEtag, string? CanonicalPolicyAmount,
    string SourceCompleteness, string[] ReasonCodes, string AsOf)
{
    public bool IsExecutionPermit => false;
}

/// <summary>在同一 Main 原生快照内读取信用敞口并持久保存只观察的评估。</summary>
public sealed partial class CreditExposureOwnerV1(CP6Context db, IamAdministrationV1 iam, OperationsOwnerV1 operations,
    ManufacturingFinanceScopeV1 finance, CreditPolicyOwnerV1 policies, BusinessPartnerFinanceReferenceReader partnerFinance,
    OrderReadOwnerV1 orderRead, IArSourceReader ar, TimeProvider clock,
    Microsoft.AspNetCore.DataProtection.IDataProtectionProvider? protection = null,
    BusinessPartnerMappingAuthorityV1? mappingAuthority = null)
{
    internal const string ExposureAction = "credit-exposure-read";
    internal const string EvaluateAction = "credit-evaluate";
    internal const string ResultAction = "credit-result-read";
    private readonly CreditRegistryStoreV1 store = new(db);
    private readonly CreditSalesExposureV1 sales = new(db, orderRead);
    private readonly CreditExposureDirectoryV1 directories = new(db);
    private readonly MainOwnerOperationJournalV1 journal = new(db);

    private sealed record Partner(Guid Id, string Key, bool Customer, BusinessPartnerFinanceReferenceViewV1 Source);
    private sealed record Cut(CreditExposureViewV1 View, ArSourceReadResultV1? Ar, CreditExposureDirectorySnapshotV1? Directory);
    private sealed record ReadScope(ManufacturingFinanceScopeV1.LedgerRow Ledger, bool AmountVisible);

    public Task<PartnerCreditContextV1> PartnerAsync(Guid context, Guid bp, string action, string? requestedAsOf,
        CancellationToken ct) =>
        Run<PartnerCreditContextV1>(context, ExposureAction, allowRedaction: true, async (access, scope, token) =>
        {
            var now = clock.GetUtcNow();
            var asOf = ParseAsOf(requestedAsOf, now);
            RequireAction(action);
            var partner = await ReadPartner(context, access, scope, bp, null, token);
            if (!scope.AmountVisible || partner.Source.Availability == "NOT_AUTHORIZED")
                return new(bp, null, null, CreditSafeMoneyV1.Redacted, Redacted(), "UNPROVEN", UtcText(asOf));
            var inventory = await sales.Inventory(partner.Key, access.ActorId, token);
            var policy = await policies.EffectiveInUowAsync(scope.Ledger.Id, access.ActorId, action, asOf, token);
            var cut = await ReadCut(scope.Ledger, partner, inventory, policy, access.ActorId, asOf, token);
            var limit = ResolveLimit(policy, partner.Source);
            return new(bp, PartnerReference(partner), policy is null ? null : CreditPolicyWireV1.Reference(policy),
                policy is not null && limit.Limit is { } value ? CreditSafeMoneyV1.Known(policy.PolicyCurrency, value) : CreditSafeMoneyV1.Unknown,
                cut.View, cut.View.Completeness == "COMPLETE" ? limit.Disposition switch
                {
                    "FINITE" or "EXPLICIT_UNLIMITED" => "READY",
                    "MANUAL_REVIEW" => "MANUAL_REVIEW",
                    "BLOCK" or "ZERO" => "BLOCKED",
                    _ => "UNPROVEN"
                } : "UNPROVEN", UtcText(asOf));
        }, ct);

    public Task<OrderCreditContextV1> OrderAsync(Guid context, Guid id, string action, CancellationToken ct) =>
        Run<OrderCreditContextV1>(context, ExposureAction, allowRedaction: false, async (access, scope, token) =>
        {
            RequireAction(action);
            var order = await sales.Order(id, access.ActorId, token);
            var partner = await ReadPartner(context, access, scope, null, order.CustomerKey, token);
            if (partner.Source.Availability == "NOT_AUTHORIZED") throw GlSourceWireV1.Hidden();
            var inventory = await sales.Inventory(partner.Key, access.ActorId, token, order);
            var now = clock.GetUtcNow();
            var policy = await policies.EffectiveInUowAsync(scope.Ledger.Id, access.ActorId, action, now, token);
            var cut = await ReadCut(scope.Ledger, partner, inventory, policy, access.ActorId, now, token);
            var subject = OrderSubject(policy, partner, order, cut, action);
            var known = subject?.ExposureDeltaPolicyAmount is not null && cut.View.Completeness == "COMPLETE";
            return new(subject, PermissionReference(access), policy is null ? null : CreditPolicyWireV1.Reference(policy),
                subject is null ? null : $"\"{subject.OrderRef.Id}:{subject.OrderRef.Digest}\"",
                subject?.TargetCommittedPolicyAmount, known ? "COMPLETE" : "UNKNOWN",
                known ? [] : cut.View.ReasonCodes.Length == 0 ? ["ORDER_SOURCE_UNPROVEN"] : cut.View.ReasonCodes, UtcText(now));
        }, ct);

    public Task<CreditAdoptionManifestV1> AdoptionManifestAsync(Guid context, Guid bp, CancellationToken ct) =>
        Run(context, ExposureAction, allowRedaction: false, async (access, scope, token) =>
        {
            var partner = await ReadPartner(context, access, scope, bp, null, token);
            if (partner.Source.Availability == "NOT_AUTHORIZED") throw GlSourceWireV1.Hidden();
            var inventory = await sales.Inventory(partner.Key, access.ActorId, token);
            var ledger = await store.LockReadableLedger(scope.Ledger.Id, access.ActorId, token);
            await store.Hold(ledger.Id, false, token);
            await ar.ReadInUowAsync(ledger.Scope(db.CurrentTenantId), access.ActorId, new(scope.Ledger.BusinessDate), token);
            var bound = await store.ReadRoot(ledger.Id, token, committedOnly: true);
            var directory = bound is not null && bound.Target.AsSpan().SequenceEqual(Bytes(ledger.Scope(db.CurrentTenantId)))
                ? await directories.Read(ledger.Id, bp, CreditIdentityWireV1.Read<CreditScopeV1>(bound.Source),
                    scope.Ledger.BusinessDate, inventory, clock.GetUtcNow(), token)
                : null;
            return CreditExposureDirectoryV1.Manifest(inventory, directory);
        }, ct);

    private async Task<Partner> ReadPartner(Guid context, OperationsAccessV1 access, ReadScope scope,
        Guid? id, string? key, CancellationToken ct)
    {
        var reader = await access.SourceAsync(OperationsOwnerV1.BusinessPartner, ct);
        var permitted = await reader.BusinessPartners().Where(row => id != null ? row.Id == id : row.BpCd == key)
            .Select(row => new { row.Id, row.BpCd, row.CustomerFlg }).Take(2).ToArrayAsync(ct);
        if (permitted.Length != 1) throw GlSourceWireV1.Hidden();
        var selected = permitted[0];
        var source = new BusinessPartnerFinanceReferenceViewV1("NOT_AUTHORIZED");
        if (scope.AmountVisible)
        {
            try
            {
                source = await partnerFinance.ReadProfileReferenceAsync(access, db.Database.CurrentTransaction!.GetDbTransaction(),
                    selected.Id, context, scope.Ledger.LegalEntityKey, BusinessPartnerFinanceReferenceReader.CreditMaster, ct);
            }
            catch (OrderPriceCorrectionException error) when (error.Status == 403 && error.Message == "ACTION_FORBIDDEN")
            { /* 普通伙伴仍可读，专业金额读取被撤销。 */ }
        }
        return new(selected.Id, selected.BpCd, selected.CustomerFlg == true, source);
    }

    private async Task<Cut> ReadCut(ManufacturingFinanceScopeV1.LedgerRow ledger, Partner partner,
        CreditSalesInventoryV1 inventory, CreditPolicyVersionV1? policy, Guid actor, DateTimeOffset asOf, CancellationToken ct, bool held = false)
    {
        var target = await store.LockReadableLedger(ledger.Id, actor, ct);
        if (!held) await HoldPartner(ledger.Id, partner.Id, ct);
        var day = asOf.UtcDateTime.Date == clock.GetUtcNow().UtcDateTime.Date
            ? ledger.BusinessDate : DateOnly.FromDateTime(asOf.UtcDateTime);
        var original = await ar.ReadInUowAsync(target.Scope(db.CurrentTenantId), actor, new(day), ct);
        if (policy is null) return new(Unknown("POLICY_UNAVAILABLE"), original, null);
        var directory = await directories.Read(ledger.Id, partner.Id, policy.Scope, day, inventory, clock.GetUtcNow(), ct);
        directory = await bookings.IncludeChanges(ledger.Id, directory, ct);
        var rules = policy.ExposureRules.ToDictionary(rule => rule.Kind, StringComparer.Ordinal);
        var booked = CreditExposureArV1.Measure(original, partner.Key, policy.PolicyCurrency, rules);
        if (booked.Booked is null) return new(Unknown(booked.Reason!), original, directory);
        var sourceAge = clock.GetUtcNow() - original.Cut.KnowledgeCut;
        if (rules.Values.Any(rule => rule.Required
                && (rule.Kind is "POSTED_OPEN_AR" or "PARTIALLY_SETTLED_OPEN_AR" or "APPLIED_RECEIPT" or "EFFECTIVE_CREDIT_MEMO")
                && sourceAge > TimeSpan.FromSeconds(rule.MaxAgeSeconds)))
            return new(Unknown("AR_CUT_STALE"), original, directory);
        var order = CreditExposureDirectoryV1.Measure(directory, inventory, booked, policy, clock.GetUtcNow());
        if (order.Reason is not null) return new(Unknown(order.Reason), original, directory);
        var frontier = original.Frontier.Select(row => new CreditExposureFrontierV1(row.Stream,
            row.Sequence.ToString(CultureInfo.InvariantCulture), row.ProofDigest)).ToList();
        var proven = directory!;
        frontier.Add(new("Sales", proven.Body.Revision.ToString(CultureInfo.InvariantCulture), proven.SalesProof.Digest));
        frontier.Add(new("FIN-CREDIT", proven.Body.Revision.ToString(CultureInfo.InvariantCulture), proven.CreditProof.Digest));
        try
        {
            var total = CreditAmount.Sum(new[] { booked.Booked, order.Unbilled!, order.Reserved! }.Select(ParseAmount))
                .ToFieldString(CreditAmountProfile.Signed);
            var oldest = StringComparer.Ordinal.Compare(UtcText(original.Cut.KnowledgeCut), proven.Body.SourceAsOf) < 0
                ? UtcText(original.Cut.KnowledgeCut) : proven.Body.SourceAsOf;
            var digest = Digest("FIN-CREDIT/1/CUT", new
            {
                policy.Scope, partner.Id, Policy = policy.Digest, day, original.CertificateId, original.Cut.CommitSequence,
                Frontier = frontier, Directory = proven.Digest, booked.Booked, order.Unbilled, order.Reserved, total
            });
            var currency = policy.PolicyCurrency;
            return new(new("COMPLETE", [], oldest, CreditSafeMoneyV1.Known(currency, booked.Booked),
                CreditSafeMoneyV1.Known(currency, order.Unbilled!), CreditSafeMoneyV1.Known(currency, order.Reserved!),
                CreditSafeMoneyV1.Known(currency, total), frontier.ToArray(), digest), original, directory);
        }
        catch (FormatException) { return new(Unknown("EXPOSURE_AMOUNT_OUT_OF_RANGE"), original, directory); }
    }

    private Task HoldPartner(Guid ledger, Guid partner, CancellationToken ct)
    {
        var key = $"FIN-CREDIT/1:PARTNER:{db.CurrentTenantId:D}:{ledger:D}:{partner:D}";
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))", ct);
    }

    private async Task<T> Run<T>(Guid context, string action, bool allowRedaction,
        Func<OperationsAccessV1, ReadScope, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (context == Guid.Empty) throw GlSourceWireV1.Hidden();
        try
        {
            return await iam.ExecuteWithKnownAbortAsync(null, operations.CurrentSubjectAsync, async (current, token) =>
            {
                var authority = await operations.AuthorityAsync(OperationsOwnerV1.FinCost, action, token);
                var access = new OperationsAccessV1(db, operations, authority);
                if (access.ActorId != current.UserId) throw GlSourceWireV1.Hidden();
                var visible = await store.RequireReader(access.ActorId, token, allowRedaction);
                var ledger = await finance.RequireContextAsync(context, access.ActorId, token);
                var result = await body(access, new(ledger, visible), token);
                await operations.ValidateFinalAuthorityAsync(access, current.UserId, token);
                var finalLedger = await finance.RequireContextAsync(context, access.ActorId, token);
                if (ledger.Id != finalLedger.Id || ledger.Scope(db.CurrentTenantId) != finalLedger.Scope(db.CurrentTenantId)
                    || ledger.Currency != finalLedger.Currency || ledger.BusinessDate != finalLedger.BusinessDate
                    || visible != await store.RequireReader(access.ActorId, token, allowRedaction))
                    throw GlSourceWireV1.Hidden();
                return result;
            }, ct, IsolationLevel.Serializable);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404
            && error.Message is not ("CREDIT_WRITE_DENIED" or "EXCEPTION_DECIDE_DENIED"))
        {
            if (error.Status == 404 && error.Message == "NOT_FOUND_OR_NOT_VISIBLE") throw;
            throw new OrderPriceCorrectionException("NOT_FOUND_OR_NOT_VISIBLE", 404, error);
        }
        catch (IamAdministrationExceptionV1 error) when (error.Status == 403) { throw GlSourceWireV1.Hidden(); }
        catch (IamAdministrationExceptionV1 error) when (error.Message is "IAM_OPERATION_UNKNOWN" or "TECHNICAL_RETRY")
        { throw Error(error.Message, 503); }
        catch (CurrentPermissionUnavailableException) { throw GlSourceWireV1.Hidden(); }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        { throw GlSourceWireV1.Hidden(); }
        catch (DbException error) { throw new OrderPriceCorrectionException("OWNER_UNAVAILABLE", 503, error); }
    }

    private static DateTimeOffset ParseAsOf(string? value, DateTimeOffset now)
        => value is null ? now : Utc(value, out var parsed) && parsed <= now ? parsed : throw Error("CREDIT_AS_OF_INVALID", 400);

    private static void RequireAction(string? action)
    {
        if (!CreditPolicyWireV1.Action(action)) throw Error("CREDIT_ACTION_INVALID", 400);
    }

    private static CreditLimitResultV1 ResolveLimit(CreditPolicyVersionV1? policy, BusinessPartnerFinanceReferenceViewV1 source)
        => policy is null ? new("POLICY_UNAVAILABLE", null, null)
            : source is not { Availability: "FOUND", Enabled: true, Reference: { Owner: "FIN-CREDIT", Purpose: "BP_CREDIT_MASTER_REFERENCE" } }
            || source.CreditLimit is not null && source.Currency != policy.PolicyCurrency
                ? new("LIMIT_UNPROVEN", null, null)
                : CreditPolicyWireV1.ApplyLimit(policy, source.CreditLimit);

    private static CreditRefV1? PartnerReference(Partner partner)
        => partner.Customer && partner.Source.BpRevision is { } revision && partner.Source.Reference is { } reference
            ? new("Main.BusinessPartner", "BusinessPartner", partner.Id.ToString("D"), revision,
                "CREDIT_PARTNER", Digest("FIN-CREDIT/1/PARTNER", new { partner.Id, partner.Key, revision, reference }))
            : null;

    private static CreditRefV1 PermissionReference(OperationsAccessV1 access) =>
        new("Main.IAM", "PermissionSnapshot", access.ActorId.ToString("D"), "1", "CREDIT_DISCLOSURE",
            Digest("FIN-CREDIT/1/PERMISSION", new { access.ActorId, access.ReadScopeVersion }));

    private static CreditAmount ParseAmount(string value) => CreditAmount.Parse(value, CreditAmountProfile.Signed);
    private static CreditExposureViewV1 Unknown(string code) =>
        new("UNKNOWN", [code], null, CreditSafeMoneyV1.Unknown, CreditSafeMoneyV1.Unknown, CreditSafeMoneyV1.Unknown,
            CreditSafeMoneyV1.Unknown, [], null);
    private static CreditExposureViewV1 Redacted() =>
        new("UNKNOWN", [], null, CreditSafeMoneyV1.Redacted, CreditSafeMoneyV1.Redacted, CreditSafeMoneyV1.Redacted,
            CreditSafeMoneyV1.Redacted, [], null);
}
