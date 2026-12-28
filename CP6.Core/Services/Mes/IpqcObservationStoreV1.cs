using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

internal sealed partial class IpqcStoreV1
{
    private sealed record RevisionRow(long Revision, Guid Operation, Guid Actor, string Action, byte[] Body,
        byte[][] Measurements, byte[][] Checks, string[] Claims);

    // 读主命令和本域同一事务的实际写集。保存点内的 xmin 可以不同，顶层 writer_xid 才是本域提交边界。
    internal async Task<IpqcObservationResultV1[]> History(Guid root, Guid task, CancellationToken ct, bool staged = false)
    {
        var rows = await db.Database.SqlQuery<RevisionRow>($"""
            SELECT r.revision AS "Revision", r.operation_id AS "Operation", r.actor_id AS "Actor",
                r.action AS "Action", r.body AS "Body",
                ARRAY(SELECT o.body FROM cp6_ipqc_v1.observations o
                    WHERE (o.tenant_id,o.environment_id,o.mode,o.root_id,o.task_id,o.task_revision,o.writer_xid)=
                        (r.tenant_id,r.environment_id,r.mode,r.root_id,r.task_id,r.revision,r.writer_xid)
                    ORDER BY o.slot_id COLLATE "C") AS "Measurements",
                ARRAY(SELECT v.body FROM cp6_ipqc_v1.reviews v
                    WHERE (v.tenant_id,v.environment_id,v.mode,v.root_id,v.task_id,v.task_revision,v.writer_xid)=
                        (r.tenant_id,r.environment_id,r.mode,r.root_id,r.task_id,r.revision,r.writer_xid)
                    ORDER BY v.observation_id) AS "Checks",
                ARRAY(SELECT c.slot_id FROM cp6_ipqc_v1.initial_claims c
                    WHERE (c.tenant_id,c.environment_id,c.mode,c.root_id,c.task_id,c.writer_xid)=
                        (r.tenant_id,r.environment_id,r.mode,r.root_id,r.task_id,r.writer_xid)
                    ORDER BY c.slot_id COLLATE "C") AS "Claims"
            FROM cp6_ipqc_v1.task_revisions r
            JOIN cp6_main_owner_v1.operations j USING(tenant_id,owner,operation_id)
            WHERE r.tenant_id={Tenant} AND r.environment_id={environment} AND r.mode={mode}
              AND r.root_id={root} AND r.task_id={task} AND j.actor_id=r.actor_id AND j.state='COMMITTED'
              AND j.contract=r.owner AND j.result_bytes=r.body AND j.object_ids=ARRAY[r.root_id,r.task_id]
              AND ((r.writer_xid IS NOT DISTINCT FROM pg_current_xact_id_if_assigned())={staged})
            ORDER BY r.revision
            """).ToArrayAsync(ct);
        var history = rows.Select((row, index) =>
        {
            var result = JsonSerializer.Deserialize<IpqcObservationResultV1>(row.Body) ?? throw Unavailable();
            if (result.TaskId != task || result.Revision != row.Revision || !staged && row.Revision != index + 2L ||
                result.OperationId != row.Operation || result.ActorId != row.Actor || result.Action != row.Action ||
                !Equal(row.Measurements, result.Observations.OrderBy(o => o.Reading.SlotId, StringComparer.Ordinal)
                    .Select(o => Bytes(o)).ToArray()) ||
                !Equal(row.Checks, result.Reviews.OrderBy(v => v.Item.Observation.Id).Select(v => Bytes(v)).ToArray()) ||
                !row.Claims.SequenceEqual(result.Observations.Where(o => o.Previous == null)
                    .Select(o => o.Reading.SlotId).Order(StringComparer.Ordinal))) throw Unavailable();
            return result;
        }).ToArray();
        await CheckResults(root, task, history, ct);
        return history;
    }

    internal async Task<IpqcObservationResultV1?> ObservationOriginal(Guid root, Guid task, Guid operation, Guid actor,
        string action, CancellationToken ct)
    {
        var saved = (await History(root, task, ct)).SingleOrDefault(r => r.OperationId == operation);
        if (saved == null) return null;
        if (saved.ActorId != actor || saved.Action != action) throw Hidden();
        var row = await journal.ReadCommitted(Contract, operation, ct) ?? throw Hidden();
        if (row.Input == null || !MainOwnerOperationJournalV1.Matches(row, row.Input) ||
            !row.Result.AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(saved))) throw Unavailable();
        return saved;
    }

    internal async Task SaveObservation(OperationsAccessV1 access, IpqcTaskV1 task, byte[] input,
        IpqcObservationResultV1 result, CancellationToken ct)
    {
        var root = task.Source.Key.RootId;
        var operation = result.OperationId;
        var actor = access.ActorId;
        var body = MainOwnerOperationJournalV1.Encode(result);
        var revision = result.Revision;
        await journal.Store(Contract, Contract, operation, actor, input, result, [root, task.Id],
            new { result.Action, environment, mode, result.Source, result.Mapping, task.FamilyId, task.Digest,
                task.Resolution.Context.DirectoryDigest, result.PlanId, revision, access.ReadScopeVersion }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_ipqc_v1.task_revisions(tenant_id,environment_id,mode,root_id,task_id,revision,
                operation_id,actor_id,action,body,digest)
            VALUES({Tenant},{environment},{mode},{root},{task.Id},{revision},{operation},{actor},{result.Action},{body},{Hash(body)})
            """, ct);
        foreach (var observation in result.Observations)
        {
            var version = long.Parse(observation.Reference.Version, CultureInfo.InvariantCulture);
            var slot = observation.Reading.SlotId;
            var id = observation.Reference.Id;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_ipqc_v1.observations(tenant_id,environment_id,mode,root_id,task_id,task_revision,
                    slot_id,observation_id,version,body)
                VALUES({Tenant},{environment},{mode},{root},{task.Id},{revision},{slot},{id},{version},{Bytes(observation)})
                """, ct);
            if (observation.Previous == null)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_ipqc_v1.initial_claims(tenant_id,environment_id,mode,root_id,task_id,
                        slot_id,observation_id,recorded_at)
                    VALUES({Tenant},{environment},{mode},{root},{task.Id},{slot},{id},{result.RecordedAt})
                    """, ct);
        }
        foreach (var review in result.Reviews)
        {
            var reference = review.Item.Observation;
            var version = long.Parse(reference.Version, CultureInfo.InvariantCulture);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_ipqc_v1.reviews(tenant_id,environment_id,mode,root_id,task_id,task_revision,
                    observation_id,version,body)
                VALUES({Tenant},{environment},{mode},{root},{task.Id},{revision},{reference.Id},{version},{Bytes(review)})
                """, ct);
        }
        await AppendResult(root, result, ct);
        access.AtCommit(async last =>
        {
            var staged = await History(root, task.Id, last, staged: true);
            var row = await journal.Read(Contract, operation, last);
            if (staged is not [var actual] || !Equal(actual, result) || row == null ||
                !MainOwnerOperationJournalV1.Matches(row, input)) throw Unavailable();
        });
    }

    internal async Task RequireUnused(Guid operation, CancellationToken ct)
    {
        if (await journal.Read(Contract, operation, ct) != null) throw Hidden();
    }
}
