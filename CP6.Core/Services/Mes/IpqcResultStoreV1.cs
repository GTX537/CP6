using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

internal sealed partial class IpqcStoreV1
{
    private async Task AppendResult(Guid root, IpqcObservationResultV1 result, CancellationToken ct)
    {
        var task = result.TaskId;
        var version = result.Revision;
        var operation = result.OperationId;
        if (result.Packet is { } p)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_ipqc_v1.retest_packets(tenant_id,environment_id,mode,root_id,task_id,task_revision,
                    packet_id,packet_version,packet_digest,proposer,submission_id,body)
                VALUES({Tenant},{environment},{mode},{root},{task},{version},{operation},{p.Reference.Version},
                    {p.Reference.Digest},{result.ActorId},{p.SubmissionId},{Bytes(p)})
                """, ct);
        }
        if (result.Episode is { } episode)
        {
            var a = episode.Approval;
            var bytes = Bytes(a);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_ipqc_v1.approval_evidence(tenant_id,environment_id,mode,root_id,task_id,task_revision,
                    approval_owner,approval_id,approval_version,approval_digest,approver,stream_id,decision_id,decision_version,
                    packet_id,packet_version,packet_digest,proposer,authority_owner,authority_id,authority_version,authority_digest,body)
                VALUES({Tenant},{environment},{mode},{root},{task},{version},{Contract},{operation},'1',{Hash(bytes)},
                    {a.Approver},{a.StreamId},{a.Decision.Id},{a.Decision.Version},{a.Packet.Id},{a.Packet.Version},
                    {a.Packet.Digest},{episode.Packet.Data.Proposer},{a.Authority.Owner},{a.Authority.Id},{a.Authority.Version},
                    {a.Authority.Digest},{bytes});
                INSERT INTO cp6_ipqc_v1.retest_episodes(tenant_id,environment_id,mode,root_id,task_id,task_revision,
                    approval_owner,episode_id,approval_version,approval_digest,approver,stream_id,decision_id,decision_version,
                    packet_id,packet_version,packet_digest,authority_owner,authority_id,authority_version,authority_digest,body)
                SELECT tenant_id,environment_id,mode,root_id,task_id,task_revision,approval_owner,approval_id,approval_version,
                    approval_digest,approver,stream_id,decision_id,decision_version,packet_id,packet_version,packet_digest,
                    authority_owner,authority_id,authority_version,authority_digest,{Bytes(episode)}
                FROM cp6_ipqc_v1.approval_evidence WHERE tenant_id={Tenant} AND environment_id={environment} AND mode={mode}
                    AND root_id={root} AND task_id={task} AND approval_id={operation} AND writer_xid=pg_current_xact_id()
                """, ct);
            await AppendSlots(root, task, episode.Slots, ct);
        }
        if (result.Ruling is { } ruling)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_ipqc_v1.rulings(tenant_id,environment_id,mode,root_id,task_id,task_revision,
                    ruling_id,episode_id,approver,approval_digest,body)
                VALUES({Tenant},{environment},{mode},{root},{task},{version},{operation},{ruling.Episode.Id},
                    {result.ActorId},{Digest(ruling.Approval)},{Bytes(ruling)})
                """, ct);
        }
        if (result.ResultSet is { } set)
        {
            var slots = set.Slots.Select(s => Convert.ToBase64String(Bytes(s))).ToArray();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_ipqc_v1.result_sets(tenant_id,environment_id,mode,root_id,task_id,task_revision,
                    result_id,reviewer,result_digest,body)
                VALUES({Tenant},{environment},{mode},{root},{task},{version},{operation},{result.ActorId},
                    {set.Reference.Digest},{Bytes(set)});
                INSERT INTO cp6_ipqc_v1.result_slots(tenant_id,environment_id,mode,root_id,task_id,result_id,result_digest,
                    slot_id,observation_id,version,review_revision,outcome,body)
                SELECT {Tenant},{environment},{mode},{root},{task},{operation},{set.Reference.Digest},
                    item->'slot'->>'id',(item->'current'->'reference'->>'id')::uuid,
                    (item->'current'->'reference'->>'version')::bigint,(item->'review'->>'taskRevision')::bigint+1,
                    item->>'outcome',raw
                FROM (SELECT decode(v,'base64') AS raw FROM unnest({slots}) v) b
                CROSS JOIN LATERAL (SELECT convert_from(raw,'UTF8')::jsonb AS item) p
                """, ct);
        }
    }

    private sealed record ResultRow(long Revision, byte[]? Packet, byte[]? Approval, byte[]? Episode,
        byte[]? Ruling, byte[]? Result, byte[][] Slots, byte[][] Outcomes);

    // 按写入事务和精确版本复读全部物化原件。与主命令一并核对，既适用于提交回调，也适用于历史恢复。
    private async Task CheckResults(Guid root, Guid task, IpqcObservationResultV1[] history, CancellationToken ct)
    {
        var required = history.Where(x => x.Action is "I12" or "I13" or "I14" or "I15").ToDictionary(x => x.Revision);
        if (required.Count == 0) return;
        var versions = required.Keys.ToArray();
        var rows = await db.Database.SqlQuery<ResultRow>($"""
            SELECT r.task_revision AS "Revision", p.body AS "Packet", a.body AS "Approval", e.body AS "Episode",
                u.body AS "Ruling", f.body AS "Result",
                ARRAY(SELECT s.body FROM cp6_ipqc_v1.slots s
                    WHERE (s.tenant_id,s.environment_id,s.mode,s.root_id,s.task_id,s.writer_xid)=
                        (r.tenant_id,r.environment_id,r.mode,r.root_id,r.task_id,r.writer_xid)
                    ORDER BY s.slot_id COLLATE "C") AS "Slots",
                ARRAY(SELECT x.body FROM cp6_ipqc_v1.result_slots x
                    WHERE (x.tenant_id,x.environment_id,x.mode,x.root_id,x.task_id,x.result_id,x.writer_xid)=
                        (r.tenant_id,r.environment_id,r.mode,r.root_id,r.task_id,f.result_id,r.writer_xid)
                    ORDER BY x.slot_id COLLATE "C") AS "Outcomes"
            FROM (SELECT tenant_id,environment_id,mode,root_id,task_id,revision AS task_revision,writer_xid
                FROM cp6_ipqc_v1.task_revisions WHERE tenant_id={Tenant} AND environment_id={environment}
                AND mode={mode} AND root_id={root} AND task_id={task} AND revision=ANY({versions})) r
            LEFT JOIN cp6_ipqc_v1.retest_packets p USING(tenant_id,environment_id,mode,root_id,task_id,task_revision,writer_xid)
            LEFT JOIN cp6_ipqc_v1.approval_evidence a USING(tenant_id,environment_id,mode,root_id,task_id,task_revision,writer_xid)
            LEFT JOIN cp6_ipqc_v1.retest_episodes e USING(tenant_id,environment_id,mode,root_id,task_id,task_revision,writer_xid)
            LEFT JOIN cp6_ipqc_v1.rulings u USING(tenant_id,environment_id,mode,root_id,task_id,task_revision,writer_xid)
            LEFT JOIN cp6_ipqc_v1.result_sets f USING(tenant_id,environment_id,mode,root_id,task_id,task_revision,writer_xid)
            """).ToArrayAsync(ct);
        static bool MatchBody(byte[]? body, object? expected) =>
            expected == null ? body == null : body != null && body.AsSpan().SequenceEqual(Bytes(expected));
        foreach (var row in rows)
        {
            if (!required.Remove(row.Revision, out var value) ||
                (value.Action == "I12") != (value.Packet != null) || (value.Action == "I13") != (value.Episode != null) ||
                (value.Action == "I14") != (value.Ruling != null) || (value.Action == "I15") != (value.ResultSet != null) ||
                !MatchBody(row.Packet, value.Packet) || !MatchBody(row.Approval, value.Episode?.Approval) ||
                !MatchBody(row.Episode, value.Episode) || !MatchBody(row.Ruling, value.Ruling) ||
                !MatchBody(row.Result, value.ResultSet) ||
                !Equal(row.Slots, (value.Episode?.Slots ?? []).OrderBy(x => x.Id, StringComparer.Ordinal).Select(x => Bytes(x)).ToArray()) ||
                !Equal(row.Outcomes, (value.ResultSet?.Slots ?? []).OrderBy(x => x.Slot.Id, StringComparer.Ordinal).Select(x => Bytes(x)).ToArray()))
                throw Unavailable();
        }
        if (required.Count != 0) throw Unavailable();
    }
}
