using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.DeviationClaimRules;
using static CP6.Core.Services.Plm.EngineeringDeviationRules;

namespace CP6.Core.Services.Plm;

internal sealed class DeviationClaimStore(CP6Context db, ScopeAuthorizationFenceV1 fence)
{
    internal const string Journal = "Main.Plm.DeviationClaim.v1";
    private MainOwnerOperationJournalV1 Operations => new(db);
    private Guid Tenant => db.CurrentTenantId;
    private Guid Environment => fence.EnvironmentId;

    internal Task<ExecutionIntentIdentity?> Observed(string key, Guid actor, CancellationToken ct) =>
        db.Database.SqlQuery<ExecutionIntentIdentity>($"""
            SELECT execution_key AS "ExecutionRequestKey",reserved_root AS "ReservedRoot",execution_digest AS "RequestDigest"
            FROM cp6_main_owner_v1.deviation_claim_originals
            WHERE environment_id={Environment} AND tenant_id={Tenant} AND actor_id={actor} AND execution_key={key}
            """).SingleOrDefaultAsync(ct);

    internal async Task<EngineeringRevisionRefV1> FrozenRevision(ReleaseReservationReceipt r, CancellationToken ct) =>
        await db.Database.SqlQuery<EngineeringRevisionRefV1>($"""
            SELECT CAST({EngineeringRevisionValuesV1.RevisionOwner} AS text) AS "Owner",b.revision_id AS "Id",
              b.revision_version::text AS "Version",v.body_digest AS "Digest"
            FROM cp6_engineering_baseline_v1.baselines b JOIN cp6_engineering_revision_v1.working_versions v
              ON v.tenant_id=b.tenant_id AND v.revision_id=b.revision_id AND v.revision=b.revision_version
            WHERE b.environment_id={Environment} AND b.tenant_id={Tenant} AND b.baseline_id={r.Baseline.Id} AND b.digest={r.Baseline.Digest}
            """).SingleOrDefaultAsync(ct) ?? throw Fail("DEV_CLAIM_SOURCE_UNAVAILABLE", 503);

    internal static Task<decimal> Held(CP6Context db, Guid environment, Guid scope, CancellationToken ct) =>
        db.Database.SqlQuery<decimal>($"""
            SELECT COALESCE(sum(exposure),0) AS "Value" FROM cp6_main_owner_v1.deviation_claim_shares
            WHERE environment_id={environment} AND tenant_id={db.CurrentTenantId} AND scope_id={scope}
            """).SingleAsync(ct);

    internal static string RangeBasis(ReleaseReservationReceipt rel) =>
        MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(new { rel.Baseline, rel.Configuration, rel.Site,
            Primary = rel.Shares[0].Limit with { Maximum = "" } }));

    internal Task<bool> Overlaps(Guid scope, string rangeBasis, decimal from, decimal to, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.deviation_claim_shares
              WHERE environment_id={Environment} AND tenant_id={Tenant} AND scope_id={scope}
                AND (range_basis<>{rangeBasis} OR range_from<{to} AND range_to>{from})) AS "Value"
            """).SingleAsync(ct);

    internal Task<MainOwnerOperationJournalV1.Original?> Row(Guid root, CancellationToken ct) => Operations.Read(Journal, root, ct);

    private sealed record Share(Guid Scope, Guid Claim, string Basis, decimal Exposure, string RangeBasis, decimal From, decimal To);
    private static string Basis(ReleaseUseMeter limit) =>
        MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(limit with { Maximum = "" }));

    internal async Task<DeviationClaimReceipt> Receipt(MainOwnerOperationJournalV1.Original row,
        ExecutionIntentIdentity intent, ReleaseReservationReceipt rel, Guid actor, CancellationToken ct)
    {
        if (row.Actor != actor) throw Fail("OBJECT_FORBIDDEN",403);
        var r = JsonSerializer.Deserialize<DeviationClaimReceipt>(row.Result);
        if (r == null || row.Contract != Journal || row.State != "COMMITTED" || row.Input == null
            || !MainOwnerOperationJournalV1.Matches(row, row.Input) || r.ReservedRoot != intent.ReservedRoot
            || r.ExecutionDigest != intent.RequestDigest || r.ExecutionRequestKey != intent.ExecutionRequestKey
            || r.Reservation != rel.Reference || r.Authorization != rel.Authorization || r.ScopeFrom != rel.ScopeFrom
            || r.ScopeTo != rel.ScopeTo || r.Limits.Length == 0 || !row.Objects.SequenceEqual(r.Limits.Select(l => l.Policy.ScopeId)))
            throw Fail("DEV_CLAIM_ORIGINAL_UNAVAILABLE",503);
        var command = Decode(row.Input);
        if (command.Intent != intent || command.Reservation != r.Reservation || !command.Limits.ToHashSet().SetEquals(r.Limits.Select(l => l.Policy))
            || await Observed(intent.ExecutionRequestKey, actor, ct) != intent)
            throw Fail("DEV_CLAIM_ORIGINAL_UNAVAILABLE",503);
        var shares = await db.Database.SqlQuery<Share>($"""
            SELECT scope_id AS "Scope",claim_id AS "Claim",basis_digest AS "Basis",exposure AS "Exposure",
              range_basis AS "RangeBasis",range_from AS "From",range_to AS "To" FROM cp6_main_owner_v1.deviation_claim_shares
            WHERE environment_id={Environment} AND tenant_id={Tenant} AND reserved_root={r.ReservedRoot}
            """).ToDictionaryAsync(x => x.Scope, ct);
        if (r.State == "REJECTED" && r.Reason != null && shares.Count == 0 && r.Seals.Length == 0) return r;
        if (r.State != "HELD" || r.Reason != null || shares.Count != r.Limits.Length || r.Seals.Length != shares.Count)
            throw Fail("DEV_CLAIM_ORIGINAL_UNAVAILABLE",503);
        var rangeBasis = RangeBasis(rel);
        foreach (var (limit, seal) in r.Limits.Zip(r.Seals))
            if (seal.Policy != limit.Policy || seal.InputDigest != row.Digest || !shares.TryGetValue(seal.Policy.ScopeId, out var share)
                || share.Claim != seal.ClaimId || share.Exposure != Number(limit.MaximumExposure) || share.Basis != Basis(limit.ReservationLimit)
                || share.RangeBasis != rangeBasis || share.From != Number(r.ScopeFrom) || share.To != Number(r.ScopeTo)
                || !rel.Shares.Any(s => s.Limit == limit.ReservationLimit && s.Granted == limit.MaximumExposure))
                throw Fail("DEV_CLAIM_ORIGINAL_UNAVAILABLE",503);
        return r;
    }

    internal async Task Store(DeviationClaimReceipt receipt, string rangeBasis, Guid actor, byte[] bytes, string authority, CancellationToken ct)
    {
        var root = receipt.ReservedRoot;
        await Operations.Store(Journal, Journal, root, actor, bytes, receipt, receipt.Limits.Select(l => l.Policy.ScopeId).ToArray(),
            new { Environment, receipt.ExecutionRequestKey, receipt.Reservation, receipt.State, receipt.Reason, authority }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.deviation_claim_originals
              (environment_id,tenant_id,execution_key,reserved_root,actor_id,execution_digest)
            VALUES ({Environment},{Tenant},{receipt.ExecutionRequestKey},{root},{actor},{receipt.ExecutionDigest})
            """, ct);
        foreach (var (limit, seal) in receipt.Limits.Zip(receipt.Seals))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.deviation_claim_shares
                  (environment_id,tenant_id,reserved_root,scope_id,claim_id,basis_digest,exposure,range_basis,range_from,range_to)
                VALUES ({Environment},{Tenant},{root},{limit.Policy.ScopeId},{seal.ClaimId},{Basis(limit.ReservationLimit)},
                  {Number(limit.MaximumExposure)},{rangeBasis},{Number(receipt.ScopeFrom)},{Number(receipt.ScopeTo)})
                """, ct);
    }
}
