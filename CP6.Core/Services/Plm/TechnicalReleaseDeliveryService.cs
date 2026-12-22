using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Mes.WorkOrderTechnicalNoticeV1;

namespace CP6.Core.Services.Plm;

public sealed record TechnicalReleaseBasisV1(Guid DispatchId, ReleaseUseRef Authorization, string ReviewDigest,
    Guid PolicyOperation, Guid SignOperation, ReleaseConditionBasis[] Basis);
public sealed record TechnicalReleaseRevisionV1(Guid OperationId, Guid ReleaseId, int Revision, Guid? PreviousOperation,
    string Reason, Guid Issuer, DateTimeOffset IssuedAt, TechnicalReleaseBasisV1[] Bindings,
    WorkOrderTechnicalNoticeV1[] Targets, WorkOrderTechnicalNoticeV1[] Outstanding);
public sealed record TechnicalTargetViewV1(WorkOrderTechnicalNoticeV1 Notice, string PayloadDigest,
    TechnicalDeliveryAttemptV1[] Attempts, WorkOrderTechnicalOriginalV1? Original, string Adoption);
public sealed record TechnicalReleaseViewV1(TechnicalReleaseRevisionV1 Release, int Required, TechnicalTargetViewV1[] Targets);
public sealed record TechnicalDeliveryOutcomeV1(TechnicalDeliveryAttemptV1 Attempt, WorkOrderTechnicalReceiptV1? Receipt);

public sealed partial class TechnicalReleaseDeliveryService(CP6Context db, ReleaseUseAuthorizationService permits,
    WorkOrderTechnicalInboxV1 inbox, ScopeAuthorizationFenceV1 fence, TimeProvider? time = null)
{
    internal const string AttemptOwner = "Main.Plm.TechnicalDeliveryAttempt.v1";
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private MainOwnerOperationJournalV1 Journal => new(db);
    private static OrderPriceCorrectionException Fail(string code, int status = 409) => new(code, status);
    private static OrderPriceCorrectionException Missing() => Fail("RESOURCE_NOT_FOUND", 404);
    private static OrderPriceCorrectionException Unknown() => Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);

    private Task Lock(string kind, Guid id, CancellationToken ct)
    {
        var identity = $"{SenderOwner}/{db.CurrentTenantId:D}/{kind}/{id:D}";
        return OwnerAdmissionLocksV1.Hold(db, identity, () => db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({identity},0))
            """, ct), ct);
    }

    private static bool Reference(ReleaseUseRef? value) => value is { Id: var id } && id != Guid.Empty &&
        ReleaseUsePolicy.Text(value.Owner) && ReleaseUsePolicy.Text(value.Version) && EngineeringProductValuesV1.ValidDigest(value.Digest);

    internal static TechnicalReleaseCommandV1 Normalize(TechnicalReleaseCommandV1 c)
    {
        if (c == null || c.OperationId == Guid.Empty || c.ReleaseId == Guid.Empty || c.ExpectedRevision < 0 ||
            !Reference(c.Baseline) || !EngineeringProductValuesV1.ValidDigest(c.ManifestDigest) ||
            c.Purpose is not ("ENGINEERING" or "TRIAL" or "PILOT" or "PRODUCTION") || !ReleaseUsePolicy.Text(c.Reason) ||
            c.Targets is not { Length: > 0 and <= 100 } || c.Targets.Any(t => t == null || t.RootId == Guid.Empty ||
                t.SnapshotId == Guid.Empty || !EngineeringProductValuesV1.ValidDigest(t.SnapshotDigest) || t.DispatchId == Guid.Empty ||
                !Reference(t.Authorization) || !Reference(t.Site) || t.From >= t.Until ||
                t.Requirements is not ("ROUTING_DOCUMENTS" or "ROUTING_DOCUMENTS_MATERIALS")) ||
            c.Targets.DistinctBy(t => t.RootId).Count() != c.Targets.Length)
            throw Fail("TECHNICAL_RELEASE_INVALID", 400);
        return c with { Targets = c.Targets.OrderBy(t => t.RootId).ToArray() };
    }

    private sealed record Pointer(Guid OperationId, string ResultDigest);
    private Task<Pointer?> Find(Guid release, int? revision, Guid? operation, CancellationToken ct) =>
        db.Database.SqlQuery<Pointer>($"""
            SELECT operation_id AS "OperationId",result_digest AS "ResultDigest" FROM cp6_main_owner_v1.technical_releases
            WHERE environment_id={fence.EnvironmentId} AND tenant_id={db.CurrentTenantId} AND release_id={release}
              AND (CAST({revision} AS integer) IS NULL OR revision={revision})
              AND (CAST({operation} AS uuid) IS NULL OR operation_id={operation})
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    private async Task<TechnicalReleaseRevisionV1> Load(OperationsAccessV1 access, Guid release, Pointer? pointer, CancellationToken ct)
    {
        if (pointer == null) throw Missing();
        var row = await Journal.ReadCommitted(SenderOwner, pointer.OperationId, ct) ?? throw Unknown();
        if (row.Actor != access.ActorId) throw Missing();
        if (row.State != "COMMITTED" || row.Contract != SenderOwner || row.Input == null || !Matches(row, row.Input) ||
            Digest(row.Result) != pointer.ResultDigest || JsonSerializer.Deserialize<TechnicalReleaseRevisionV1>(row.Result) is not { } r ||
            r.OperationId != pointer.OperationId || r.ReleaseId != release || r.Issuer != row.Actor || r.Targets.Length == 0 ||
            !row.Objects.SequenceEqual(r.Targets.Select(t => t.Scope.RootId)) ||
            r.Targets.Any(n => n.ReleaseId != release || n.Revision != r.Revision || n.Scope.EnvironmentId != fence.EnvironmentId ||
                n.Scope.TenantId != db.CurrentTenantId || n.Contract != H45 || n.Sender != SenderOwner || n.Adoption != Definition))
            throw Unknown();
        return r;
    }

    private async Task Authorize(OperationsAccessV1 mes, WorkOrderTechnicalNoticeV1 n, CancellationToken ct)
    {
        var actual = await inbox.ReadScope(mes, n.Scope.RootId, n.Scope.Snapshot.Id, ct);
        if (WorkOrderTechnicalScopeV1.FromIntake(actual.Receipt, actual.Snapshot) != n.Scope) throw Missing();
    }

    private async Task Disclose(OperationsAccessV1 mes, TechnicalReleaseRevisionV1 r, CancellationToken ct)
    {
        foreach (var n in r.Targets.Concat(r.Outstanding)) await Authorize(mes, n, ct);
    }

    internal static void MatchTarget(TechnicalReleaseCommandV1 c, TechnicalReleaseTargetV1 t, WorkOrderTechnicalScopeV1 scope)
    {
        if (scope.RootId != t.RootId || scope.Snapshot.Id != t.SnapshotId || scope.Snapshot.Digest != t.SnapshotDigest ||
            scope.DispatchId != t.DispatchId || scope.Site != t.Site || scope.Authorization != t.Authorization ||
            scope.Baseline != c.Baseline || scope.ManifestDigest != c.ManifestDigest || scope.Purpose != c.Purpose)
            throw Fail("TECHNICAL_TARGET_MISMATCH");
    }

    public Task<TechnicalReleaseRevisionV1> IssueAsync(TechnicalReleaseCommandV1 input, CancellationToken ct)
    {
        var c = Normalize(input);
        var body = Encode(c);
        return permits.DeliveryTransaction(db, true, async (access, t) =>
        {
            var mes = await access.SourceAsync(OperationsOwnerV1.Mes, t);
            foreach (var target in c.Targets) await mes.RequireWorkOrderIdentity(target.RootId, t);
            await Lock("operation", c.OperationId, t);
            var prior = await Journal.ReadCommitted(SenderOwner, c.OperationId, t);
            if (prior != null)
            {
                var saved = await Load(access, c.ReleaseId, await Find(c.ReleaseId, null, c.OperationId, t), t);
                await Disclose(mes, saved, t);
                if (!Matches(prior, body)) throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT");
                return saved;
            }
            await Lock("release", c.ReleaseId, t);
            var head = await Find(c.ReleaseId, null, null, t);
            var previous = head == null ? null : await Load(access, c.ReleaseId, head, t);
            if (previous != null) await Disclose(mes, previous, t);
            if ((previous?.Revision ?? 0) != c.ExpectedRevision)
                throw c.ExpectedRevision > (previous?.Revision ?? 0) ? Missing() : Fail("TECHNICAL_REVISION_CHANGED", 412);

            var scopes = new Dictionary<Guid, WorkOrderTechnicalScopeV1>();
            foreach (var target in c.Targets)
            {
                var actual = await inbox.ReadScope(mes, target.RootId, target.SnapshotId, t);
                var scope = WorkOrderTechnicalScopeV1.FromIntake(actual.Receipt, actual.Snapshot);
                MatchTarget(c, target, scope);
                scopes.Add(target.RootId, scope);
            }
            var bindings = new List<TechnicalReleaseBasisV1>();
            foreach (var group in c.Targets.GroupBy(x => x.DispatchId).OrderBy(x => x.Key))
            {
                var first = scopes[group.First().RootId];
                if (group.Any(x => x.Authorization != first.Authorization || x.Site != first.Site ||
                    scopes[x.RootId].Configuration != first.Configuration || scopes[x.RootId].Technical != first.Technical))
                    throw Fail("TECHNICAL_TARGET_MISMATCH");
                var signed = await permits.TechnicalSource(access, first, group.Min(x => x.From), group.Max(x => x.Until),
                    "technical.issue", t);
                if (group.Any(x => x.Until <= clock.GetUtcNow())) throw Fail("TECHNICAL_WINDOW_CLOSED");
                bindings.Add(new(group.Key, first.Authorization, signed.ReviewDigest, signed.PolicyOperation!.Value,
                    signed.OperationId, signed.Basis));
            }
            var revision = Successor(c, scopes, previous, access.ActorId, clock.GetUtcNow(), bindings.ToArray());
            access.AtCommit(_ => revision.Targets.All(n => clock.GetUtcNow() < n.Until)
                ? Task.CompletedTask : throw Fail("TECHNICAL_WINDOW_CLOSED"));
            await Journal.Store(SenderOwner, SenderOwner, c.OperationId, access.ActorId, body, revision,
                c.Targets.Select(x => x.RootId).ToArray(), new { action = "technical.issue", c.Reason,
                    c.ExpectedRevision, access.ReadScopeVersion, contract = H45 }, t);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.technical_releases(environment_id,tenant_id,release_id,revision,operation_id,result_digest)
                VALUES({fence.EnvironmentId},{db.CurrentTenantId},{c.ReleaseId},{revision.Revision},{c.OperationId},{Digest(Encode(revision))})
                """, t);
            foreach (var binding in bindings)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_main_owner_v1.technical_dispatch_links(environment_id,tenant_id,dispatch_id,release_id,revision)
                    VALUES({fence.EnvironmentId},{db.CurrentTenantId},{binding.DispatchId},{c.ReleaseId},{revision.Revision})
                    ON CONFLICT (environment_id,tenant_id,dispatch_id) DO NOTHING
                    """, t);
            await TechnicalReleaseOutboxV1.Enqueue(db, revision, t);
            return revision;
        }, ct);
    }

    internal static TechnicalReleaseRevisionV1 Successor(TechnicalReleaseCommandV1 c,
        IReadOnlyDictionary<Guid, WorkOrderTechnicalScopeV1> scopes, TechnicalReleaseRevisionV1? previous,
        Guid actor, DateTimeOffset now, TechnicalReleaseBasisV1[] bindings)
    {
        var prior = previous?.Targets.Concat(previous.Outstanding).ToDictionary(n => n.Scope.RootId) ?? [];
        var revision = checked(c.ExpectedRevision + 1);
        var changed = previous == null || previous.Targets.Length != c.Targets.Length;
        var targets = new List<WorkOrderTechnicalNoticeV1>();
        foreach (var target in c.Targets)
        {
            var scope = scopes[target.RootId];
            prior.Remove(target.RootId, out var old);
            var different = old == null || old.Scope != scope || old.From != target.From || old.Until != target.Until ||
                old.Requirements != target.Requirements || old.Revision != c.ExpectedRevision;
            changed |= different;
            targets.Add(Create(c.ReleaseId, revision, old?.TargetId ?? Guid.NewGuid(),
                checked((old?.ScopeVersion ?? 0) + (different ? 1 : 0)), Guid.NewGuid(),
                scope, target.From, target.Until, target.Requirements, c.Reason));
        }
        if (!changed) throw Fail("TECHNICAL_USE_REDELIVERY");
        // 后继未列入的原义务持续待处置。没有目标 Owner 的真实凭证，不宣称取消、停用或完成。
        return new(c.OperationId, c.ReleaseId, revision, previous?.OperationId, c.Reason, actor,
            now, bindings, targets.ToArray(), prior.Values.ToArray());
    }

    public Task<TechnicalReleaseRevisionV1> OriginalAsync(Guid release, Guid operation, CancellationToken ct) =>
        permits.DeliveryTransaction(db, false, async (access, t) =>
        {
            var mes = await access.SourceAsync(OperationsOwnerV1.Mes, t);
            var original = await Load(access, release, await Find(release, null, operation, t), t);
            await Disclose(mes, original, t);
            return original;
        }, ct);
}
