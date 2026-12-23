using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes.Scheduling;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;
using static CP6.Core.Services.Mes.ProductionExecutionDecisionV1;

namespace CP6.Core.Services.Mes;

internal sealed record SchedulingActualV1(string State, DateTimeOffset Start, DateTimeOffset? End,
    string? Good, string? Defect, Guid Generation, string Revision, Guid OperationId);

public sealed partial class ProductionExecutionOwnerV1
{
    // 与执行页共用 Load、Scope 和披露门。不调用现场 Hold，不创建开工意图。
    internal static async Task<Dictionary<Guid, SchedulingActualV1>> ReadSchedulingActualsAsync(
        CP6Context db, ProductionExecutionOwnerV1? execution, OperationsAccessV1 access,
        Guid root, SchedRefV1 snapshot, CancellationToken ct)
    {
        if (!access.OwnsContext(db) || db.Database.CurrentTransaction == null)
            throw Unavailable();
        var events = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT ON (occurrence_id, action) operation_id AS "Value"
            FROM cp6_mes_exec_v1.events
            WHERE tenant_id={db.CurrentTenantId} AND root_id={root}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY occurrence_id, action, revision DESC
            """).ToArrayAsync(ct);
        if (events.Length == 0) return [];
        if (execution == null || !ReferenceEquals(execution.db, db) ||
            !execution.owner.Owns(db) || !execution.fence.Owns(db)) throw Unavailable();
        return await execution.DiscloseSchedulingActuals(access, root, snapshot, events, ct);
    }

    private async Task<Dictionary<Guid, SchedulingActualV1>> DiscloseSchedulingActuals(
        OperationsAccessV1 access, Guid root, SchedRefV1 snapshot, Guid[] events, CancellationToken ct)
    {
        var result = new Dictionary<Guid, SchedulingActualV1>();
        var work = await Load(access, root, false, ct);
        if (snapshot != new SchedRefV1(WorkOrderService.SnapshotJournal, work.Snapshot.Id, "1", work.Receipt.SnapshotDigest))
            throw Hidden();

        // 开始、末次报工和完工分别取原件。数量是同一发生的累计值，不沿路线相加。
        var originals = new List<ProductionEventV1>();
        foreach (var id in events)
        {
            var item = await ledger.Original(access.ActorId, root, id, ct) ?? throw Hidden();
            await RequireDisclosure(access, work, item, ct);
            var evidence = item.Evidence;
            access.AtCommit(async last =>
            {
                if (site == null || !await site.CanDiscloseAsync(db, access.ActorId, OperationsOwnerV1.Freeze(evidence), last))
                    throw Hidden();
            });
            originals.Add(item);
        }
        foreach (var group in originals.GroupBy(e => e.Receipt.Intent.OccurrenceId))
        {
            var start = group.SingleOrDefault(e => e.Evidence.Action == "START") ?? throw Hidden();
            var report = group.SingleOrDefault(e => e.Evidence.Action == "REPORT");
            var end = group.SingleOrDefault(e => e.Evidence.Action == "COMPLETE");
            var head = end ?? report ?? start;
            var scope = Scope(work, group.Key);
            foreach (var item in group)
            {
                var intent = item.Receipt.Intent;
                if (intent.ProcessId != scope.ProcessId || intent.SnapshotId != snapshot.Id ||
                    intent.SnapshotDigest != snapshot.Digest || intent.Generation != start.Evidence.Generation ||
                    intent.Action != item.Evidence.Action || intent.OccurredAt != item.Evidence.Time.Value)
                    throw Hidden();
                RequireBinding(start.Evidence, item.Evidence);
            }
            if (await ledger.Head(root, group.Key, ct) is not { } latest || !Equal(head, latest) ||
                end != null && report != null && (end.Receipt.Good != report.Receipt.Good || end.Receipt.Defect != report.Receipt.Defect))
                throw Hidden();
            result.Add(group.Key, new(end == null ? "STARTED" : "COMPLETED", start.Evidence.Time.Instant(),
                end?.Evidence.Time.Instant(), report?.Receipt.Good, report?.Receipt.Defect, head.Evidence.Generation,
                head.Receipt.Revision, head.Receipt.OperationId));
        }
        return result;
    }
}
