using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.ResourceFactRulesV1;

namespace CP6.Core.Services.Mes;

internal sealed partial class ResourceFactStoreV1(CP6Context db)
{
    internal sealed record Intent(Guid CommandId, Guid IntentId, Guid ActorId, Guid MachineId, Guid EvidenceId,
        string Operation, byte[] Body, string Digest, byte[] Actor, DateTimeOffset ReceivedAt, string Basis);

    internal async Task<Intent?> FindAsync(Guid key, bool byIntent, string cut, CancellationToken ct)
        => await db.Database.SqlQuery<Intent>($"""
            SELECT i.command_id AS "CommandId",i.intent_id AS "IntentId",i.actor_id AS "ActorId",
              i.machine_id AS "MachineId",i.evidence_id AS "EvidenceId",i.operation_kind AS "Operation",
              e.body_cipher AS "Body",e.request_digest AS "Digest",i.actor_cipher AS "Actor",
              e.received_at AS "ReceivedAt",i.resource_basis::text AS "Basis"
            FROM cp6_resource_fact_v1.intents i
            JOIN cp6_resource_fact_v1.evidence e ON e.tenant_id=i.tenant_id AND e.id=i.evidence_id
            WHERE i.tenant_id={db.CurrentTenantId}
              AND (CASE WHEN {byIntent} THEN i.intent_id ELSE i.command_id END)={key}
              AND i.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(i.writer_xid,CAST({cut} AS pg_snapshot))
            """).SingleOrDefaultAsync(ct);

    internal Task<string> CutAsync(CancellationToken ct)
        => db.Database.SqlQueryRaw<string>("SELECT pg_current_snapshot()::text AS \"Value\"").SingleAsync(ct);

    internal async Task InsertIntentAsync(Intent intent, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_fact_v1.evidence(tenant_id,id,body_cipher,request_digest,received_at)
            VALUES({db.CurrentTenantId},{intent.EvidenceId},{intent.Body},{intent.Digest},{intent.ReceivedAt})
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_fact_v1.intents
                (tenant_id,command_id,intent_id,actor_id,machine_id,evidence_id,operation_kind,actor_cipher,resource_basis,received_at)
            VALUES({db.CurrentTenantId},{intent.CommandId},{intent.IntentId},{intent.ActorId},{intent.MachineId},
                {intent.EvidenceId},{intent.Operation},{intent.Actor},CAST({intent.Basis} AS jsonb),{intent.ReceivedAt})
            """, ct);
    }

    internal async Task<ResourceFactReceiptV1?> ReceiptAsync(Guid command, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT result_bytes AS "Value" FROM cp6_resource_fact_v1.decisions
            WHERE tenant_id={db.CurrentTenantId} AND command_id={command}
            """).SingleOrDefaultAsync(ct);
        return bytes is null ? null : Decode<ResourceFactReceiptV1>(bytes);
    }

    internal Task AddReceiptAsync(ResourceFactReceiptV1 receipt, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_fact_v1.decisions(tenant_id,command_id,outcome,result_bytes)
            VALUES({db.CurrentTenantId},{receipt.CommandId},{receipt.DecisionOutcome},{Encode(receipt)})
            """, ct);

    internal async Task<Guid?> LocateAsync(Guid id, bool conflict, string cut, CancellationToken ct)
    {
        if (conflict)
            return await db.Database.SqlQuery<Guid?>($"""
                SELECT c.machine_id AS "Value" FROM cp6_resource_fact_v1.conflicts c
                JOIN cp6_resource_fact_v1.timelines t USING(tenant_id,machine_id)
                WHERE c.tenant_id={db.CurrentTenantId} AND c.conflict_id={id} AND t.revision=c.timeline_revision
                  AND t.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(t.writer_xid,CAST({cut} AS pg_snapshot))
                ORDER BY t.revision DESC LIMIT 1
                """).SingleOrDefaultAsync(ct);
        return await db.Database.SqlQuery<Guid?>($"""
            SELECT e.machine_id AS "Value" FROM cp6_resource_fact_v1.events e
            JOIN cp6_resource_fact_v1.timelines t USING(tenant_id,machine_id)
            WHERE e.tenant_id={db.CurrentTenantId} AND e.fact_id={id} AND t.revision=e.timeline_revision
              AND t.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(t.writer_xid,CAST({cut} AS pg_snapshot))
            ORDER BY t.revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
    }

    internal async Task<ResourceFactTimelineV1> TimelineAsync(Guid machine, string cut, CancellationToken ct)
    {
        var current = await db.Database.SqlQuery<long>($"""
            SELECT coalesce(max(revision),0) AS "Value" FROM cp6_resource_fact_v1.timelines
            WHERE tenant_id={db.CurrentTenantId} AND machine_id={machine}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(writer_xid,CAST({cut} AS pg_snapshot))
            """).SingleAsync(ct);
        var timeline = Version(current);
        if (current == 0) return new(machine, timeline, [], []);

        var facts = await db.Database.SqlQuery<byte[]>($"""
            SELECT DISTINCT ON (e.fact_id) e.body_bytes AS "Value"
            FROM cp6_resource_fact_v1.events e
            JOIN cp6_resource_fact_v1.timelines t USING(tenant_id,machine_id)
            WHERE e.tenant_id={db.CurrentTenantId} AND e.machine_id={machine} AND t.revision=e.timeline_revision
              AND t.revision<={current} AND t.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(t.writer_xid,CAST({cut} AS pg_snapshot))
            ORDER BY e.fact_id,e.timeline_revision DESC
            """).ToArrayAsync(ct);
        var conflicts = await db.Database.SqlQuery<byte[]>($"""
            SELECT DISTINCT ON (c.conflict_id) c.body_bytes AS "Value"
            FROM cp6_resource_fact_v1.conflicts c
            JOIN cp6_resource_fact_v1.timelines t USING(tenant_id,machine_id)
            WHERE c.tenant_id={db.CurrentTenantId} AND c.machine_id={machine} AND t.revision=c.timeline_revision
              AND t.revision<={current} AND t.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(t.writer_xid,CAST({cut} AS pg_snapshot))
            ORDER BY c.conflict_id,c.timeline_revision DESC
            """).ToArrayAsync(ct);
        return new(machine, timeline, facts.Select(Decode<ResourceFactV1>)
            .Select(fact => fact with { TimelineVersion = timeline }).ToArray(),
            conflicts.Select(Decode<ResourceFactConflictV1>)
                .Select(conflict => conflict with { TimelineVersion = timeline }).ToArray());
    }

    internal async Task AppendAsync(Intent intent, ResourceFactResourceV1 resource, string cut,
        long revision, ResourceFactV1[] facts, ResourceFactConflictV1[] conflicts, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_fact_v1.timelines(tenant_id,machine_id,revision,command_id,resource_basis,committed_cut)
            VALUES({db.CurrentTenantId},{intent.MachineId},{revision},{intent.CommandId},
                CAST({JsonSerializer.Serialize(resource, SerializerOptions)} AS jsonb),CAST({cut} AS pg_snapshot))
            """, ct);
        foreach (var fact in facts)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_resource_fact_v1.events(tenant_id,machine_id,fact_id,timeline_revision,decision_revision,body_bytes)
                VALUES({db.CurrentTenantId},{intent.MachineId},{fact.FactId},{revision},{Revision(fact.DecisionRevision)},{Encode(fact)})
                """, ct);
        foreach (var conflict in conflicts)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_resource_fact_v1.conflicts(tenant_id,machine_id,conflict_id,timeline_revision,body_bytes)
                VALUES({db.CurrentTenantId},{intent.MachineId},{conflict.ConflictId},{revision},{Encode(conflict)})
                """, ct);
        var affected = facts.Select(fact => fact.FactId).Concat(conflicts.SelectMany(conflict => conflict.Members)).Distinct().Order().ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_fact_v1.invalidations(tenant_id,machine_id,timeline_revision,fact_ids)
            VALUES({db.CurrentTenantId},{intent.MachineId},{revision},{affected})
            """, ct);
    }

    internal Task<Guid[]> PendingAsync(DateTimeOffset now, CancellationToken ct)
        => db.Database.SqlQuery<Guid>($"""
            SELECT i.command_id AS "Value" FROM cp6_resource_fact_v1.intents i
            WHERE i.tenant_id={db.CurrentTenantId}
              AND NOT EXISTS(SELECT FROM cp6_resource_fact_v1.decisions d
                WHERE d.tenant_id=i.tenant_id AND d.command_id=i.command_id)
              AND NOT EXISTS(SELECT FROM cp6_resource_fact_v1.attempts a
                WHERE a.tenant_id=i.tenant_id AND a.command_id=i.command_id AND (a.next_at>{now} OR a.attempt=10))
            ORDER BY i.received_at,i.command_id LIMIT 20
            """).ToArrayAsync(ct);

    internal Task RecordAttemptAsync(Guid command, DateTimeOffset now, string error, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH previous AS (
                SELECT coalesce(max(attempt),0) AS number FROM cp6_resource_fact_v1.attempts
                WHERE tenant_id={db.CurrentTenantId} AND command_id={command}
            )
            INSERT INTO cp6_resource_fact_v1.attempts(tenant_id,command_id,attempt,next_at,error_code)
            SELECT i.tenant_id,i.command_id,p.number+1,
                {now}+make_interval(secs=>CASE p.number WHEN 0 THEN 1 WHEN 1 THEN 5 WHEN 2 THEN 30 ELSE 120 END),
                {error}
            FROM cp6_resource_fact_v1.intents i CROSS JOIN previous p
            WHERE i.tenant_id={db.CurrentTenantId} AND i.command_id={command} AND p.number<10
              AND NOT EXISTS(SELECT FROM cp6_resource_fact_v1.decisions d WHERE d.tenant_id=i.tenant_id AND d.command_id=i.command_id)
            ON CONFLICT DO NOTHING
            """, ct);

    internal static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, SerializerOptions);
    internal static T Decode<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(bytes, SerializerOptions)
        ?? throw new OrderPriceCorrectionException("RESOURCE_FACT_ORIGINAL_UNAVAILABLE", 503);
}
