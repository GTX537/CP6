using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringBaselineValuesV1;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringBaselineOwnerV1
{
    private const string ReleaseJournal = "Main.Plm.EngineeringBaseline.release.v1";
    private const string ReleaseSchema = "Main.Plm.EngineeringReleaseDispatch/1";
    private sealed record ReleaseRow(Guid OperationId, Guid BaselineId, byte[] Payload, string Digest, byte[]? Link, string? LinkDigest);

    private IQueryable<ReleaseRow> ReleaseRows() => db.Database.SqlQuery<ReleaseRow>($"""
        SELECT i.operation_id AS "OperationId", i.baseline_id AS "BaselineId", i.payload AS "Payload", i.digest AS "Digest",
          l.payload AS "Link", l.digest AS "LinkDigest"
        FROM cp6_engineering_baseline_v1.release_intents i LEFT JOIN cp6_engineering_baseline_v1.release_links l
          USING(environment_id,tenant_id,operation_id)
        WHERE i.environment_id={scope.EnvironmentId} AND i.tenant_id={db.CurrentTenantId}
        """);

    private EngineeringReleaseDispatchV1 Dispatch(ReleaseRow row)
    {
        var dispatch = JsonSerializer.Deserialize<EngineeringReleaseDispatchV1>(row.Payload, EngineeringProductStoreV1.Json);
        if (dispatch == null || dispatch.Schema != ReleaseSchema || dispatch.EnvironmentId != scope.EnvironmentId
            || dispatch.TenantId != db.CurrentTenantId || dispatch.EvidenceMode != runtime.EvidenceMode
            || dispatch.Command.OperationId != row.OperationId || dispatch.Command.Baseline.Id != row.BaselineId
            || Hash(row.Payload) != row.Digest)
            throw Error("ENGINEERING_RELEASE_ORIGINAL_UNAVAILABLE", 503);
        return dispatch;
    }

    private async Task RequireReleaseRead(OperationsAccessV1 access, EngineeringBaselineStoreV1 store,
        EngineeringReleaseCommandV1 command, CancellationToken ct)
    {
        var query = await access.SourceAsync(OperationsOwnerV1.EngineeringBaseline, ct);
        var view = await View(query, store, command.Baseline.Id, ct, false);
        if (view.Reference != command.Baseline || view.Original.Manifest.Digest != command.TechnicalManifestDigest)
            throw Error("ENGINEERING_RELEASE_BASELINE_CHANGED", 412);
        (await access.SourceAsync(OperationsOwnerV1.PhysicalSite, ct)).RequirePhysicalSiteSourceAccess(db);
    }

    public Task<EngineeringReleaseReceiptV1> RequestReleaseAsync(EngineeringReleaseCommandV1 input, CancellationToken ct = default)
    {
        if (input == null || input.OperationId == Guid.Empty || input.Purpose is not ("ENGINEERING" or "TRIAL" or "PILOT" or "PRODUCTION")
            || !ValidDigest(input.TechnicalManifestDigest) || input.TargetRefs is not { Length: > 0 and <= 100 })
            throw Error("ENGINEERING_RELEASE_COMMAND_INVALID", 400);
        Ref(input.Baseline, EngineeringBaselineValuesV1.Owner);
        foreach (var site in input.TargetRefs) Ref(site, SiteOwner);
        if (input.TargetRefs.DistinctBy(site => site.Id).Count() != input.TargetRefs.Length)
            throw Error("ENGINEERING_RELEASE_TARGET_DUPLICATE", 400);
        var command = OperationsOwnerV1.Freeze(input);
        var bytes = MainOwnerOperationJournalV1.Encode(command);
        var journal = new MainOwnerOperationJournalV1(db);
        MainOwnerOperationJournalV1.Original? prior = null;
        return Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline, "release-request", true, async (a, t) =>
        {
            var store = await Store(a, true, t);
            store.RequireRelease();
            if (prior != null)
                return (await ReleaseOriginal(a, store, command.OperationId, prior, bytes, t)).Result
                    ?? throw Error("ORIGINAL_OPERATION_CLOSED", 409);
            await a.RequireEngineeringBaseline(scope.EnvironmentId, command.Baseline.Id, t);
            a.AtCommit(token => a.RequireEngineeringBaseline(scope.EnvironmentId, command.Baseline.Id, token));
            await RequireReleaseRead(a, store, command, t);
            var sites = await a.SourceAsync(OperationsOwnerV1.PhysicalSite, t);
            async Task CheckTargets(CancellationToken token)
            {
                foreach (var target in command.TargetRefs)
                {
                    var actual = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, sites, target.Id, token);
                    if (!actual.Enabled || actual.Reference != target) throw Error("ENGINEERING_RELEASE_TARGET_CHANGED", 412);
                }
            }
            await CheckTargets(t);
            a.AtCommit(CheckTargets);
            var dispatch = new EngineeringReleaseDispatchV1(ReleaseSchema, scope.EnvironmentId, db.CurrentTenantId, a.ActorId, runtime.EvidenceMode, command);
            var payload = Bytes(dispatch);
            var digest = Hash(payload);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_engineering_baseline_v1.release_intents(environment_id,tenant_id,operation_id,baseline_id,payload,digest)
                VALUES ({scope.EnvironmentId},{db.CurrentTenantId},{command.OperationId},{command.Baseline.Id},{payload},{digest})
                """, t);
            var receipt = new EngineeringReleaseReceiptV1(command.OperationId, command.Baseline, digest);
            await journal.Store(ReleaseJournal, ReleaseJournal, command.OperationId, a.ActorId, bytes, receipt, [command.Baseline.Id],
                new { command.Purpose, command.TargetRefs, dispatchDigest = digest }, t);
            return receipt;
        }, ct, actionAtFence: async t =>
        {
            prior = await journal.Read(ReleaseJournal, command.OperationId, t);
            return prior == null ? "release-request" : "query";
        });
    }

    private async Task<EngineeringReleaseOperationV1> ReleaseOriginal(OperationsAccessV1 a, EngineeringBaselineStoreV1 store,
        Guid id, MainOwnerOperationJournalV1.Original original, byte[]? input, CancellationToken ct)
    {
        if (original.Actor != a.ActorId || original.Contract != ReleaseJournal) throw Error("ORIGINAL_OPERATION_FORBIDDEN", 403);
        if (original.State == "CLOSED") return new(id, "CLOSED");
        var row = await ReleaseRows().SingleOrDefaultAsync(x => x.OperationId == id, ct) ?? throw Error("ORIGINAL_OPERATION_UNAVAILABLE", 503);
        var dispatch = Dispatch(row);
        await RequireReleaseRead(a, store, dispatch.Command, ct);
        if (input != null && !MainOwnerOperationJournalV1.Matches(original, input)) throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
        var receipt = new EngineeringReleaseReceiptV1(id, dispatch.Command.Baseline, row.Digest);
        if (dispatch.RequestedBy != original.Actor || !original.Objects.SequenceEqual(new[] { row.BaselineId })
            || JsonSerializer.Deserialize<EngineeringReleaseReceiptV1>(original.Result) != receipt) throw Error("ORIGINAL_OPERATION_UNAVAILABLE", 503);
        return new(id, "COMMITTED", receipt);
    }

    public Task<EngineeringReleaseOperationV1> ReleaseOperationAsync(Guid id, bool close, CancellationToken ct = default)
        => Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline, "query", close, async (a, t) =>
        {
            if (id == Guid.Empty) throw Error("ORIGINAL_OPERATION_REQUIRED", 400);
            var store = await Store(a, close, t);
            store.RequireRelease();
            var journal = new MainOwnerOperationJournalV1(db);
            var original = await journal.Read(ReleaseJournal, id, t);
            if (original != null) return await ReleaseOriginal(a, store, id, original, null, t);
            var result = new EngineeringReleaseOperationV1(id, close ? "CLOSED" : "UNKNOWN");
            if (close)
            {
                await a.ActionAsync(OperationsOwnerV1.EngineeringBaseline, "release-request", t);
                await journal.Store(ReleaseJournal, ReleaseJournal, id, a.ActorId, null, result, [], new { action = "close-uncommitted-release" }, t);
            }
            return result;
        }, ct);

    private async Task<EngineeringReleaseViewV1> ReleaseView(OperationsAccessV1 access, ReleaseRow row, bool reconcile, CancellationToken ct)
    {
        var dispatch = Dispatch(row);
        EngineeringReleaseDisclosureV1? verified = null;
        if (row.Link != null || reconcile)
        {
            if (releaseSource != null)
                verified = await releaseSource.ReadAuthorizedOriginalAsync(db, access.ActorId, dispatch, row.Digest, ct);
            if (verified != null)
            {
                var link = verified.Link;
                if (link.EnvironmentId != dispatch.EnvironmentId || link.TenantId != dispatch.TenantId || link.RequestKey != row.OperationId
                    || link.DispatchDigest != row.Digest || !ExactOwnerReference(link.Release) || !ExactOwnerReference(link.Receipt)
                    || link.Release.Owner != releaseSource!.ReleaseOwner || link.Receipt.Owner != releaseSource.ReceiptOwner
                    || verified.ReadActions.Length == 0 || verified.ReadActions.Any(string.IsNullOrWhiteSpace))
                    throw Error("ENGINEERING_RELEASE_RECEIPT_MISMATCH", 409);
                access.AtCommit(async token =>
                {
                    var final = await releaseSource!.ReadAuthorizedOriginalAsync(db, access.ActorId, dispatch, row.Digest, token);
                    if (final?.Link != link || !verified.ReadActions.ToHashSet(StringComparer.Ordinal).SetEquals(final.ReadActions))
                        throw Error("ENGINEERING_RELEASE_RECEIPT_CHANGED", 412);
                });
            }
            if (row.Link != null && (verified == null || Hash(row.Link) != row.LinkDigest || !row.Link.AsSpan().SequenceEqual(Bytes(verified.Link))))
                throw Error("ENGINEERING_RELEASE_RECEIPT_UNAVAILABLE", 503);
            if (row.Link == null && verified != null)
            {
                var payload = Bytes(verified.Link);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_engineering_baseline_v1.release_links(environment_id,tenant_id,operation_id,payload,digest)
                    VALUES ({scope.EnvironmentId},{db.CurrentTenantId},{row.OperationId},{payload},{Hash(payload)})
                    """, ct);
            }
        }
        return new(dispatch, row.Digest, verified?.Link, access.EngineeringQueryReadActions().Concat(verified?.ReadActions ?? []).Distinct().ToArray());
    }

    private static bool ExactOwnerReference(EngineeringSourceRefV1? value) =>
        value != null && value.Id != Guid.Empty && !string.IsNullOrWhiteSpace(value.Owner)
        && !string.IsNullOrWhiteSpace(value.Version) && ValidDigest(value.Digest);

    public Task<EngineeringReleaseViewV1[]> ReleaseIntentsAsync(Guid baseline, int page, CancellationToken ct = default)
        => Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline, "query", false, async (a, t) =>
        {
            if (page is < 1 or > 100000) throw Error("ENGINEERING_BASELINE_QUERY_INVALID", 400);
            var store = await Store(a, false, t);
            store.RequireRelease();
            await View(a, store, baseline, t, false);
            (await a.SourceAsync(OperationsOwnerV1.PhysicalSite, t)).RequirePhysicalSiteSourceAccess(db);
            var rows = await ReleaseRows().Where(x => x.BaselineId == baseline).OrderBy(x => x.OperationId).Skip((page - 1) * 20).Take(20).ToArrayAsync(t);
            var items = new List<EngineeringReleaseViewV1>();
            foreach (var row in rows) items.Add(await ReleaseView(a, row, false, t));
            return items.ToArray();
        }, ct);

    public Task<EngineeringReleaseViewV1> ReconcileReleaseAsync(Guid id, CancellationToken ct = default)
        => Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline, "release-request", true, async (a, t) =>
        {
            var store = await Store(a, true, t);
            store.RequireRelease();
            var row = await ReleaseRows().SingleOrDefaultAsync(x => x.OperationId == id, t) ?? throw Error("OBJECT_FORBIDDEN", 403);
            await a.RequireEngineeringBaseline(scope.EnvironmentId, row.BaselineId, t);
            a.AtCommit(token => a.RequireEngineeringBaseline(scope.EnvironmentId, row.BaselineId, token));
            await RequireReleaseRead(a, store, Dispatch(row).Command, t);
            return await ReleaseView(a, row, true, t);
        }, ct);
}
