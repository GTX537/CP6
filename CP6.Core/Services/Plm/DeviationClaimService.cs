using System.Data;
using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.DeviationClaimRules;
using static CP6.Core.Services.Plm.EngineeringDeviationRules;

namespace CP6.Core.Services.Plm;

public sealed class DeviationClaimService(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
    EngineeringDeviationPolicyService policies, ReleaseReservationService reservations, TimeProvider clock)
{
    internal const string BizType = "PLM_DEV_CLAIM";
    private readonly DeviationClaimStore store = new(db, fence);

    private async Task<OperationsAccessV1> Access(CancellationToken ct)
    {
        var query = await owner.AuthorityAsync(Resource, "query", ct);
        EngineeringDeviationPolicyService.FieldsFor(query, false);
        return new(db, owner, query);
    }

    private async Task<T> Transaction<T>(bool write,
        Func<ScopeAuthorizationLeaseV1, OperationsAccessV1, Task<T>> work, CancellationToken ct, Action? atDecision = null)
    {
        if (!owner.Owns(db) || !fence.Owns(db) || !policies.Owns(db) || !db.Database.IsNpgsql() || db.Database.CurrentTransaction != null
            || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges())
            throw Fail("AUTHORITY_FENCE_UNAVAILABLE",503);
        var committing = false;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var lease = await reservations.Acquire(ct);
            var access = await Access(ct);
            var result = await work(lease, access);
            await owner.ValidateFinalAuthorityAsync(access, access.ActorId, ct);
            await fence.ValidateAsync(lease, ct);
            ct.ThrowIfCancellationRequested();
            atDecision?.Invoke();
            committing = true;
            await tx.CommitAsync(ct);
            return result;
        }
        catch (Exception e) when (committing && write) { throw new OrderPriceCorrectionException("OPERATIONS_OUTCOME_UNKNOWN",503,e); }
        catch (ScopeAuthorizationExceptionV1 e) { throw new OrderPriceCorrectionException(e.Message,e.Status,e); }
        catch (Exception e) when (e is DbException or DbUpdateException or TimeoutException or CurrentPermissionUnavailableException)
        { throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE",503,e); }
    }

    private static string[] Actions(OperationsAccessV1 access, string[] rel) =>
        access.EngineeringQueryReadActions().Concat(rel).Append("mes-work-order:query").Distinct().Order(StringComparer.Ordinal).ToArray();

    private async Task<DeviationClaimLimit[]> Limits(OperationsAccessV1 access, ReleaseReservationReceipt rel, bool hold,
        CancellationToken ct, Action<DateTimeOffset>? limitWindow = null)
    {
        var revision = await store.FrozenRevision(rel, ct);
        await EngineeringDeviationPolicyService.RequireSource(access, revision.Id, ct);
        if (hold) await policies.HoldClaimSource(revision.Id, ct);
        var scopes = await policies.Scopes().Where(s => s.Source == revision.Id).OrderBy(s => s.Id).ToArrayAsync(ct);
        var result = new List<DeviationClaimLimit>();
        var writer = access.Authorities.FirstOrDefault(a => a.Resource == Resource && a.Action == "claim");
        foreach (var scope in scopes)
        {
            if (hold) await policies.HoldScope(scope.Id, ct);
            var now = clock.GetUtcNow();
            var state = await policies.EffectiveState(scope.Id, now, ct, limitWindow);
            if (OutsideRequest(state, revision, rel)) continue;
            EngineeringDeviationPolicyService.RequireObject(access.Authorities[0], scope);
            if (writer != null) EngineeringDeviationPolicyService.RequireObject(writer, scope);
            result.Add(Limit(state, rel, await DeviationClaimStore.Held(db, fence.EnvironmentId, scope.Id, ct), now));
            limitWindow?.Invoke(state.Accepted!.Policy.Proposal.Until!.Value);
        }
        if (result.Count == 0) throw Fail("DEV_CLAIM_SCOPE_UNKNOWN",409);
        return result.ToArray();
    }

    private async Task Writer(OperationsAccessV1 access, CancellationToken ct)
    {
        var writer = await owner.AuthorityAsync(Resource, "claim", ct);
        EngineeringDeviationPolicyService.FieldsFor(writer, true);
        access.Authorities.Add(writer);
    }

    public Task<DeviationClaimPreview> PreviewAsync(ExecutionIntentIdentity intent, CancellationToken ct) =>
        Transaction(false, async (lease, access) =>
        {
            var view = await reservations.ReadOriginalAsync(db, lease, intent, ct);
            var rel = view.Receipt ?? throw Fail("REL_RESERVATION_REQUIRED",409);
            if (view.Closed || view.IntentState != "PENDING" || view.Authorization != rel.Authorization)
                throw Fail("DEV_CLAIM_SOURCE_INACTIVE",409);
            var limits = await Limits(access, rel, false, ct);
            return new DeviationClaimPreview(new(intent, rel.Reference, limits.Select(l => l.Policy).ToArray()), limits, Actions(access, view.ReadActions));
        }, ct);

    private async Task<DeviationClaimOriginal> Original(ScopeAuthorizationLeaseV1 lease, OperationsAccessV1 access,
        ExecutionIntentIdentity intent, MainOwnerOperationJournalV1.Original row, CancellationToken ct)
    {
        if (row.Actor != access.ActorId) throw Fail("OBJECT_FORBIDDEN",403);
        var view = await reservations.ReadOriginalAsync(db, lease, intent, ct);
        var rel = view.Receipt ?? throw Fail("DEV_CLAIM_ORIGINAL_UNAVAILABLE",503);
        var revision = await store.FrozenRevision(rel, ct);
        await EngineeringDeviationPolicyService.RequireSource(access, revision.Id, ct);
        foreach (var id in row.Objects)
            EngineeringDeviationPolicyService.RequireObject(access.Authorities[0],
                await policies.Scopes().SingleOrDefaultAsync(s => s.Id == id && s.Source == revision.Id, ct));
        var receipt = await store.Receipt(row, intent, rel, access.ActorId, ct);
        return new(receipt, row.Digest!, Actions(access, view.ReadActions));
    }

    public async Task<DeviationClaimOriginal?> ReadAsync(string key, CancellationToken ct)
    {
        if (!EngineeringProductValuesV1.ValidText(key,128) || key != key.Trim()) throw Fail("EXECUTION_REQUEST_KEY_INVALID",400);
        try
        {
            return await Transaction<DeviationClaimOriginal?>(false, async (lease, access) =>
            {
                var intent = await store.Observed(key, access.ActorId, ct);
                if (intent == null) return null;
                var row = await store.Row(intent.ReservedRoot, ct) ?? throw Fail("DEV_CLAIM_ORIGINAL_UNAVAILABLE",503);
                return await Original(lease, access, intent, row, ct);
            }, ct);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { return null; }
    }

    // 质量回执引用的历史 Claim 仍由 DEV 原读门判定，在外层事务完成前复核读取者。
    internal async Task<DeviationClaimOriginal?> ReadForQualityAsync(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        OperationsAccessV1 caller, ExecutionIntentIdentity expected, CancellationToken ct)
    {
        if (!ReferenceEquals(db,transaction) || db.Database.CurrentTransaction == null) throw Fail("AUTHORITY_FENCE_UNAVAILABLE",503);
        var access = await Access(ct);
        var observed = await store.Observed(expected.ExecutionRequestKey,access.ActorId,ct);
        if (access.ActorId != caller.ActorId || observed != expected) return null;
        var row = await store.Row(observed.ReservedRoot,ct) ?? throw Fail("DEV_CLAIM_ORIGINAL_UNAVAILABLE",503);
        var original = await Original(lease,access,observed,row,ct);
        caller.AtCommit(t => owner.ValidateFinalAuthorityAsync(access,caller.ActorId,t));
        return original;
    }

    public Task<DeviationClaimOriginal> ClaimAsync(byte[] input, CancellationToken ct)
    {
        var bytes = input.ToArray();
        var c = Decode(bytes);
        var digest = MainOwnerOperationJournalV1.Digest(bytes);
        Action? checkWindow = null;
        return EngineeringIterationService.RetrySerialization(() => Transaction(true, async (lease, access) =>
        {
            checkWindow = null;
            var observed = await store.Observed(c.Intent.ExecutionRequestKey, access.ActorId, ct);
            if (observed != null)
            {
                var original = await store.Row(observed.ReservedRoot, ct) ?? throw Fail("DEV_CLAIM_ORIGINAL_UNAVAILABLE",503);
                var prior = await Original(lease, access, observed, original, ct);
                if (!MainOwnerOperationJournalV1.Matches(original,bytes)) throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT",409);
                return prior;
            }
            var rel = await reservations.HoldForAdmissionAsync(db, lease, new(c.Intent,c.Reservation), ct);
            await Writer(access, ct);
            var source = rel.Original;
            var limits = await Limits(access, source, true, ct);
            if (!c.Limits.ToHashSet().SetEquals(limits.Select(l => l.Policy))) throw Fail("DEV_CLAIM_LIMIT_SET_CHANGED",412);
            var from = Number(source.ScopeFrom);
            var to = Number(source.ScopeTo);
            var rangeBasis = DeviationClaimStore.RangeBasis(source);
            string? rejection = null;
            foreach (var l in limits)
            {
                if (Number(l.Used) + Number(l.Held) + Number(l.MaximumExposure) > Number(l.Total))
                { rejection = "DEV_CLAIM_LIMIT_EXCEEDED"; break; }
                if (await store.Overlaps(l.Policy.ScopeId, rangeBasis, from, to, ct))
                { rejection = "DEV_CLAIM_SHARE_OVERLAPS"; break; }
            }
            var seals = rejection == null ? limits.Select(l => new DeviationClaimSeal(Guid.NewGuid(), l.Policy, digest)).ToArray() : [];
            var receipt = new DeviationClaimReceipt(rejection == null ? "HELD" : "REJECTED", rejection,
                source.ExecutionRequestKey, source.ExecutionDigest, source.ReservedRoot, source.Reference, source.Authorization,
                source.ScopeFrom, source.ScopeTo, limits, seals);
            await store.Store(receipt, rangeBasis, access.ActorId, bytes, access.ReadScopeVersion, ct);
            await rel.ConfirmAsync(ct);
            checkWindow = await CheckPolicies(access, rel, receipt, ct);
            return new DeviationClaimOriginal(receipt, digest, Actions(access, rel.ReadActions));
        }, ct, () => checkWindow?.Invoke()), ct);
    }

    private async Task<Action> CheckPolicies(OperationsAccessV1 a, ReleaseReservationAdmission rel,
        DeviationClaimReceipt receipt, CancellationToken ct, bool hold = false)
    {
        var until = DateTimeOffset.MaxValue;
        var limits = await Limits(a, rel.Original, hold, ct, end => { if (end < until) until = end; });
        if (!limits.Select(l => l.Policy).SequenceEqual(receipt.Limits.Select(l => l.Policy)))
            throw Fail("DEV_CLAIM_LIMIT_SET_CHANGED",412);
        if (receipt.State == "HELD" && limits.Any(l => Number(l.Used) + Number(l.Held) > Number(l.Total)))
            throw Fail("DEV_CLAIM_LIMIT_EXCEEDED",409);
        return () =>
        {
            rel.CheckWindow();
            if (clock.GetUtcNow() >= until) throw Fail("DEV_CLAIM_POLICY_INACTIVE",409);
        };
    }

    // 真实执行 Owner 持有根事务与租约，并在写入执行效果的最后决定点再次 Confirm。
    public Task<DeviationClaimAdmission> HoldForAdmissionAsync(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        ReleaseReservationExpected expected, DeviationClaimSeal[] seals, CancellationToken ct) =>
        HoldAdmission(transaction, lease, expected, seals, false, ct);

    internal Task<DeviationClaimAdmission> HoldCreatedForAdmissionAsync(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        ReleaseReservationExpected expected, DeviationClaimSeal[] seals, CancellationToken ct) =>
        HoldAdmission(transaction, lease, expected, seals, true, ct);

    private async Task<DeviationClaimAdmission> HoldAdmission(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        ReleaseReservationExpected expected, DeviationClaimSeal[] seals, bool created, CancellationToken ct)
    {
        if (!ReferenceEquals(transaction,db) || !owner.Owns(db) || !fence.Owns(db) || !policies.Owns(db)) throw Fail("AUTHORITY_FENCE_UNAVAILABLE",503);
        if (created) await RequireCommittedClaimSources(ct);
        var rel = created
            ? await reservations.HoldCreatedForAdmissionAsync(db, lease, expected, ct)
            : await reservations.HoldForAdmissionAsync(db, lease, expected, ct);
        var a = await Access(ct);
        await Writer(a, ct);
        var limits = await Limits(a, rel.Original, true, ct);
        var row = created
            ? await new MainOwnerOperationJournalV1(db).ReadCommitted(DeviationClaimStore.Journal, expected.Intent.ReservedRoot, ct)
            : await store.Row(expected.Intent.ReservedRoot, ct);
        if (row is null) throw Fail("DEV_CLAIM_NOT_CONFIRMED",409);
        var receipt = await store.Receipt(row, expected.Intent, rel.Original, a.ActorId, ct);
        if (receipt.State != "HELD" || seals == null || seals.Length != receipt.Seals.Length || !receipt.Seals.ToHashSet().SetEquals(seals)
            || !limits.Select(l => l.Policy).SequenceEqual(receipt.Limits.Select(l => l.Policy)))
            throw Fail("DEV_CLAIM_NOT_CONFIRMED",409);
        Action window = rel.CheckWindow;
        async Task<DeviationClaimReceipt> Confirm(CancellationToken token)
        {
            if (created) await RequireCommittedClaimSources(token);
            await rel.ConfirmAsync(token);
            await owner.ValidateFinalAuthorityAsync(a,a.ActorId,token);
            window = await CheckPolicies(a, rel, receipt, token, hold: true);
            window();
            return receipt;
        }
        await Confirm(ct);
        return new(receipt, () => window(), Confirm);
    }

    private Task RequireCommittedClaimSources(CancellationToken ct) => ResourceGateStoreV1.RequireNoLocalWrites(db,
        ["cp6_main_owner_v1.deviation_scopes", "cp6_main_owner_v1.deviation_versions",
            "cp6_main_owner_v1.deviation_claim_originals", "cp6_main_owner_v1.deviation_claim_shares"], ct);
}
