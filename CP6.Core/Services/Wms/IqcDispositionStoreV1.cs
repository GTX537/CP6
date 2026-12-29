using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

internal sealed class IqcDispositionStoreV1(CP6Context db, Guid environment)
{
    private static OrderPriceCorrectionException Unknown() => new("IQC_ORIGINAL_UNPROVEN", 503);

    internal async Task<IqcDispositionHistoryV1> Read(Guid task, CancellationToken ct, long max = long.MaxValue)
    {
        var originals = await db.Database.SqlQuery<IqcInspectionStoreV1.Original>($"""
            SELECT body AS "Body",digest AS "Digest" FROM cp6_wms_iqc_v1.dispositions
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND task_id={task} AND revision<={max}
              AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
            ORDER BY revision
            """).ToArrayAsync(ct);
        var items = originals.Select(IqcInspectionStoreV1.Decode<IqcDispositionEventV1>).ToArray();
        if (items.Where((e, i) => e.Revision != i + 1L || e.TaskId != task).Any()) throw Unknown();
        var decisions = items.Select(e => e.Decision).OfType<IqcDecisionV1>().ToArray();
        IqcDecisionV1? previous = null;
        if (decisions.Length > 0 && (decisions[0].Sequence != 1 || decisions[0].Previous != null))
        {
            var row = await new IqcInspectionStoreV1(db, environment).TaskAsync(task, ct) ?? throw Unknown();
            previous = IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>(row).Cycle?.Previous ?? throw Unknown();
        }
        foreach (var decision in decisions)
        {
            if (decision.Sequence != (previous?.Sequence ?? 0) + 1 || decision.Previous != previous?.Reference ||
                previous != null && (decision.Stream != previous.Stream || decision.Epoch != previous.Epoch))
                throw Unknown();
            previous = decision;
        }
        return new(items);
    }

    internal Task Append(IqcDispositionEventV1 item, CancellationToken ct)
    {
        var bytes = IqcEvidenceV1.Encode(item);
        var id = item.Decision?.Reference.Id;
        var sequence = item.Decision?.Sequence;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_iqc_v1.dispositions
              (tenant_id,environment_id,task_id,revision,id,actor_id,state,decision_id,sequence,body,digest)
            VALUES ({db.CurrentTenantId},{environment},{item.TaskId},{item.Revision},{item.Id},{item.Actor},{item.State},
              {id},{sequence},{bytes},{MainOwnerOperationJournalV1.Digest(bytes)})
            """, ct);
    }

    internal Task Enqueue(Guid task, Guid decision, string leg, Guid key, byte[] body, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_iqc_v1.deliveries(tenant_id,environment_id,task_id,decision_id,leg,message_id,body,digest)
            VALUES ({db.CurrentTenantId},{environment},{task},{decision},{leg},{key},{body},{MainOwnerOperationJournalV1.Digest(body)})
            """, ct);

    internal async Task<IqcDeliveryV1?> Delivery(Guid task, Guid key, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<IqcDeliveryV1>($"""
            SELECT task_id AS "TaskId",decision_id AS "DecisionId",message_id AS "Key",leg AS "Leg",body AS "Body",digest AS "Digest"
            FROM cp6_wms_iqc_v1.deliveries
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND task_id={task} AND message_id={key}
              AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (row != null && row.Digest != MainOwnerOperationJournalV1.Digest(row.Body)) throw Unknown();
        return row;
    }

    internal Task<Guid?> DecisionTask(Guid decision, CancellationToken ct) => db.Database.SqlQuery<Guid?>($"""
        SELECT task_id AS "Value" FROM cp6_wms_iqc_v1.dispositions WHERE tenant_id={db.CurrentTenantId}
          AND environment_id={environment} AND decision_id={decision}
          AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
        """).SingleOrDefaultAsync(ct);

    // 保存点回滚可撤掉任意一条写入。终检要求本事务确实留下该版决定和两份准确原包。
    internal Task<bool> WrittenPair(IqcDispositionEventV1 item, IqcQualityNoticeV1.Pair pair, CancellationToken ct)
    {
        var decision = pair.Decision;
        var digest = IqcEvidenceV1.Digest(item);
        return db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_wms_iqc_v1.dispositions d
                JOIN cp6_wms_iqc_v1.deliveries g USING(tenant_id,environment_id,task_id,decision_id)
                JOIN cp6_wms_iqc_v1.deliveries s USING(tenant_id,environment_id,task_id,decision_id)
                WHERE d.tenant_id={db.CurrentTenantId} AND d.environment_id={environment} AND d.task_id={item.TaskId}
                  AND d.id={item.Id} AND d.decision_id={decision.Reference.Id} AND d.digest={digest}
                  AND d.writer_xid=pg_current_xact_id_if_assigned() AND g.writer_xid=d.writer_xid AND s.writer_xid=d.writer_xid
                  AND g.leg='GR' AND g.message_id={decision.GrKey} AND g.body={pair.Gr}
                  AND s.leg='STOCK' AND s.message_id={decision.StockKey} AND s.body={pair.Stock}) AS "Value"
            """).SingleAsync(ct);
    }

    internal async Task<IqcEffectUseV1[]> Uses(Guid task, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<IqcInspectionStoreV1.Original>($"""
            SELECT body AS "Body",digest AS "Digest" FROM cp6_wms_iqc_v1.effect_uses
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND task_id={task}
              AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
            ORDER BY use_key COLLATE "C"
            """).ToArrayAsync(ct);
        return rows.Select(IqcInspectionStoreV1.Decode<IqcEffectUseV1>).ToArray();
    }

    // 普通 Uses 只读已提交历史。IF04 写后复验只接受当前顶层事务仍持有的这一份原件。
    internal Task<bool> MatchesWrittenUse(Guid task, IqcEffectUseV1 use, CancellationToken ct)
    {
        var body = IqcEvidenceV1.Encode(use);
        return db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM cp6_wms_iqc_v1.effect_uses
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND task_id={task}
              AND decision_id={use.Decision.Id} AND use_key={use.UseKey}
              AND writer_xid=pg_catalog.pg_current_xact_id_if_assigned()
              AND digest={MainOwnerOperationJournalV1.Digest(body)} AND body={body}
            """).AnyAsync(ct);
    }

    internal Task Record(Guid task, IqcEffectUseV1 use, CancellationToken ct)
    {
        var bytes = IqcEvidenceV1.Encode(use);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_iqc_v1.effect_uses(tenant_id,environment_id,task_id,decision_id,use_key,body,digest)
            VALUES ({db.CurrentTenantId},{environment},{task},{use.Decision.Id},{use.UseKey},{bytes},
              {MainOwnerOperationJournalV1.Digest(bytes)})
            """, ct);
    }

    internal Task Wake(IqcImpactV1 impact, CancellationToken ct)
    {
        var bytes = IqcEvidenceV1.Encode(impact);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_iqc_v1.impacts(tenant_id,environment_id,task_id,revision,wake_id,body,digest)
            VALUES ({db.CurrentTenantId},{environment},{impact.TaskId},{impact.Revision},{impact.WakeId},{bytes},
              {MainOwnerOperationJournalV1.Digest(bytes)})
            """, ct);
    }

    internal Task<int> Impacts(Guid task, CancellationToken ct) => db.Database.SqlQuery<int>($"""
        SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.impacts
        WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND task_id={task}
          AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
        """).SingleAsync(ct);
}
