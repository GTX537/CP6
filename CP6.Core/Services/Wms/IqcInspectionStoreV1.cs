using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

internal sealed class IqcInspectionStoreV1(CP6Context db, Guid environment)
{
    internal sealed record Original(byte[] Body, string Digest);
    private sealed record ObservationRow(long Revision, byte[] Body, string Digest);

    internal Task<Original?> TaskAsync(Guid task, CancellationToken ct) => db.Database.SqlQuery<Original>($"""
        SELECT body AS "Body",digest AS "Digest" FROM cp6_wms_iqc_v1.tasks
        WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND id={task}
          AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
        """).SingleOrDefaultAsync(ct);

    internal Task<Original?> LeafAsync(Guid receipt, Guid part, CancellationToken ct) => db.Database.SqlQuery<Original>($"""
        SELECT body AS "Body",digest AS "Digest" FROM cp6_wms_iqc_v1.tasks
        WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND receipt_id={receipt} AND part_id={part}
          AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
        ORDER BY cycle DESC LIMIT 1
        """).SingleOrDefaultAsync(ct);

    internal Task<Original?> WrittenTaskAsync(Guid task, CancellationToken ct) => db.Database.SqlQuery<Original>($"""
        SELECT body AS "Body",digest AS "Digest" FROM cp6_wms_iqc_v1.tasks
        WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND id={task}
          AND writer_xid=pg_catalog.pg_current_xact_id_if_assigned()
        """).SingleOrDefaultAsync(ct);

    internal Task HoldTask(Guid part, CancellationToken ct)
    {
        var address = $"cp6-iqc/{db.CurrentTenantId:D}/{environment:D}/{part:D}";
        return OwnerAdmissionLocksV1.Hold(db, address, () => db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({address},0))", ct), ct);
    }

    internal Task AppendTask(IqcFrozenTaskV1 task, CancellationToken ct)
    {
        var bytes = IqcEvidenceV1.Encode(task);
        var digest = MainOwnerOperationJournalV1.Digest(bytes);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_iqc_v1.tasks(tenant_id,environment_id,id,receipt_id,part_id,cycle,actor_id,body,digest)
            VALUES ({db.CurrentTenantId},{environment},{task.Id},{task.Receipt},{task.Part},{task.Cycle?.Number ?? 1L},{task.Actor},{bytes},{digest})
            """, ct);
    }

    internal async Task<IqcObservationStateV1> Read(IqcFrozenTaskV1 task, CancellationToken ct, long maxRevision = long.MaxValue)
    {
        var rows = await db.Database.SqlQuery<ObservationRow>($"""
            SELECT revision AS "Revision",body AS "Body",digest AS "Digest" FROM cp6_wms_iqc_v1.observation_events
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND task_id={task.Id} AND revision<={maxRevision}
              AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
            ORDER BY revision
            """).ToArrayAsync(ct);
        if (rows.Where((r, i) => r.Revision != i + 2L).Any())
            throw new OrderPriceCorrectionException("IQC_OBSERVATION_HISTORY_UNPROVEN", 503);
        return new(task, rows.Select(r => Decode<IqcObservationEventV1>(new(r.Body, r.Digest))).ToArray());
    }

    internal Task Append(Guid task, Guid actor, Guid operation, string kind, long revision, IqcObservationEventV1 item,
        CancellationToken ct)
    {
        var bytes = IqcEvidenceV1.Encode(item);
        var digest = MainOwnerOperationJournalV1.Digest(bytes);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_iqc_v1.observation_events(tenant_id,environment_id,task_id,actor_id,operation_id,kind,revision,body,digest)
            VALUES ({db.CurrentTenantId},{environment},{task},{actor},{operation},{kind},{revision},{bytes},{digest})
            """, ct);
    }

    internal static T Decode<T>(Original row)
    {
        if (MainOwnerOperationJournalV1.Digest(row.Body) != row.Digest)
            throw new OrderPriceCorrectionException("IQC_ORIGINAL_UNPROVEN", 503);
        try { return JsonSerializer.Deserialize<T>(row.Body, IqcEvidenceV1.Json) ?? throw new JsonException(); }
        catch (JsonException error) { throw new OrderPriceCorrectionException("IQC_ORIGINAL_UNPROVEN", 503, error); }
    }
}
