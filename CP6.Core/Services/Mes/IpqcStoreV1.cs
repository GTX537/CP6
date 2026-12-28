using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

internal sealed partial class IpqcStoreV1(CP6Context db, Guid environment, string mode)
{
    private const string Contract = "Main.Mes.Ipqc.v1";
    private Guid Tenant => db.CurrentTenantId;
    private readonly MainOwnerOperationJournalV1 journal = new(db);

    internal Task Hold(string kind, string id, CancellationToken ct)
    {
        var address = $"cp6-ipqc-v1/{Tenant:D}/{kind}/{id}";
        return OwnerAdmissionLocksV1.Hold(db, address, () => db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended({address},0)) /* ipqc-admission */
            """, ct), ct);
    }

    internal async Task<bool> Registered(IpqcAdmissionV1 a, CancellationToken ct)
    {
        var s = a.Source;
        var row = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_ipqc_v1.sources
            WHERE tenant_id={Tenant} AND environment_id={environment} AND mode={mode}
              AND root_id={s.Key.RootId} AND source_id={s.Head.Id} AND source_revision={s.Head.Version}
              AND stage={a.Mapping.Stage} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (row == null) return false;
        if (!row.AsSpan().SequenceEqual(Bytes(s))) throw Error("SOURCE_ORIGINAL_MISMATCH");
        return true;
    }

    // 当前工序链已逐版核过现场读权。历史引用还必须属于同一根、代次和目录的已提交登记。
    private sealed record Registration(byte[] SourceBody, string SourceDigest, byte[] CutBody, string CutDigest);

    internal async Task<bool> EarlierEvidence(IpqcAdmissionV1 a, EngineeringSourceRefV1 reference, CancellationToken ct)
    {
        var s = a.Source;
        if (s.Execution == null || !Version(reference.Version) || Number(reference.Version) >= Number(s.Head.Version) ||
            reference.Id != s.Head.Id && reference.Id != a.Cut.Population.MemberSet.Id) return false;
        var row = await db.Database.SqlQuery<Registration>($"""
            SELECT s.body AS "SourceBody",s.digest AS "SourceDigest",c.body AS "CutBody",c.digest AS "CutDigest"
            FROM cp6_ipqc_v1.sources s JOIN cp6_quality_policy_v1.family_cuts c
              USING(tenant_id,environment_id,mode,domain_owner,domain_id,stage)
            WHERE s.tenant_id={Tenant} AND s.environment_id={environment} AND s.mode={mode}
              AND s.root_id={s.Key.RootId} AND s.source_id={s.Head.Id} AND s.source_revision={reference.Version}
              AND s.stage={a.Family.Stage} AND s.domain_owner={a.Family.Domain.Owner} AND s.domain_id={a.Family.Domain.Id}
              AND s.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND c.revision=s.directory_revision AND c.digest=s.directory_digest AND c.signer={IpqcParticipantV1.TaskOwner}
            """).SingleOrDefaultAsync(ct);
        if (row == null) return false;
        var prior = Decode<IpqcSourceV1>(row.SourceBody);
        var cut = QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(row.CutBody, row.CutDigest);
        if (Hash(row.SourceBody) != row.SourceDigest || prior.Key != (s.Key with { Revision = reference.Version }) ||
            prior.Mapping != s.Mapping || cut.Key != a.Family || cut.Unit != a.Mapping.CanonicalUnit) throw Unavailable();
        return reference == prior.Head || reference == cut.MembershipProof;
    }

    internal async Task<QualityFamilyCutV1?> Predecessor(IpqcAdmissionV1 a, CancellationToken ct)
    {
        if (a.Source.Execution == null) return null;
        await ResourceGateStoreV1.RequireNoLocalWrites(db, ["cp6_ipqc_v1.sources", "cp6_quality_policy_v1.family_cuts"], ct);
        var row = await new QualityCurrentStoreV1(db, environment, mode).Directory(a.Family, null, ct);
        if (row == null) return null;
        var cut = QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(row.Body, row.Digest);
        if (cut.Key != a.Family || cut.Unit != a.Mapping.CanonicalUnit ||
            !await EarlierEvidence(a, cut.MembershipProof, ct)) throw Error("FAMILY_PROOF_INCOMPLETE");
        return cut;
    }

    internal async Task Register(OperationsAccessV1 access, IpqcAdmissionV1 a, QualityFamilyCutV1 cut, CancellationToken ct)
    {
        var s = a.Source;
        var body = Bytes(s);
        var hash = Hash(body);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_ipqc_v1.sources(tenant_id,environment_id,mode,root_id,source_id,source_revision,stage,
                domain_owner,domain_id,directory_revision,directory_digest,body,digest)
            VALUES({Tenant},{environment},{mode},{s.Key.RootId},{s.Head.Id},{s.Head.Version},{cut.Key.Stage},
                {cut.Key.Domain.Owner},{cut.Key.Domain.Id},{cut.Revision},{QualityPolicyRules.Digest(cut)},{body},{hash})
            """, ct);
        access.AtCommit(async last =>
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_ipqc_v1.sources WHERE tenant_id={Tenant} AND environment_id={environment}
                    AND mode={mode} AND root_id={s.Key.RootId} AND source_id={s.Head.Id} AND stage={cut.Key.Stage}
                    AND source_revision={s.Head.Version} AND body={body} AND writer_xid=pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(last)) throw Unavailable();
        });
    }

    internal async Task<T?> Original<T>(Guid root, Guid operation, Guid actor, string action, CancellationToken ct) where T : class
    {
        var row = await journal.ReadCommitted(Contract, operation, ct);
        if (row == null) return null;
        if (row.Actor != actor || row.Objects.FirstOrDefault() != root || row.Contract != Contract ||
            row.State != "COMMITTED" || row.Input == null || !MainOwnerOperationJournalV1.Matches(row, row.Input) ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_ipqc_v1.commands WHERE tenant_id={Tenant} AND environment_id={environment}
                    AND mode={mode} AND root_id={root} AND actor_id={actor} AND operation_id={operation} AND action={action}
                    AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(ct)) throw Hidden();
        return JsonSerializer.Deserialize<T>(row.Result) ?? throw Unavailable();
    }

    internal async Task Match(Guid operation, byte[] input, CancellationToken ct)
    {
        var row = await journal.ReadCommitted(Contract, operation, ct) ?? throw Hidden();
        if (!MainOwnerOperationJournalV1.Matches(row, input)) throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT");
    }

    internal async Task Save(OperationsAccessV1 access, Guid operation, byte[] input,
        IpqcResolutionV1 resolution, IpqcTaskV1? task, CancellationToken ct)
    {
        var root = resolution.Source.Key.RootId;
        var actor = access.ActorId;
        var action = task == null ? "I03" : "I05";
        var result = (object?)task ?? resolution;
        var bytes = MainOwnerOperationJournalV1.Encode(result);
        var id = task?.Id;
        var revision = task == null ? (long?)null : 1L;
        await journal.Store(Contract, Contract, operation, actor, input, result, [root, id ?? resolution.Source.Head.Id],
            new { action, environment, mode, resolution.Source.Head, resolution.Source.Mapping, resolution.OriginalDigest,
                resolution.Context.DirectoryDigest, task = id, access.ReadScopeVersion }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_ipqc_v1.commands(tenant_id,environment_id,mode,root_id,operation_id,actor_id,action,
                context_digest,task_id,revision)
            VALUES({Tenant},{environment},{mode},{root},{operation},{actor},{action},{resolution.OriginalDigest},{id},{revision})
            """, ct);
        access.AtCommit(async t =>
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_ipqc_v1.commands c JOIN cp6_main_owner_v1.operations j
                    USING(tenant_id,owner,operation_id) WHERE c.tenant_id={Tenant} AND c.environment_id={environment}
                    AND c.mode={mode} AND c.operation_id={operation} AND c.root_id={root} AND c.actor_id={actor}
                    AND c.writer_xid=pg_current_xact_id_if_assigned() AND j.actor_id={actor}
                    AND j.input_bytes={input} AND j.result_bytes={bytes} AND c.context_digest={resolution.OriginalDigest}) AS "Value"
                """).SingleAsync(t)) throw Unavailable();
        });
    }

    internal async Task<IpqcTaskV1?> Existing(IpqcAdmissionV1 a, CancellationToken ct)
    {
        var id = await db.Database.SqlQuery<Guid>($"""
            SELECT task_id AS "Value" FROM cp6_ipqc_v1.tasks WHERE tenant_id={Tenant} AND environment_id={environment}
                AND mode={mode} AND root_id={a.Source.Key.RootId} AND source_id={a.Source.Head.Id}
                AND stage={a.Mapping.Stage} AND cycle=1 AND policy_digest={a.Policy.Digest}
                AND population_digest={a.Cut.Population.MemberSet.Digest}
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        return id == Guid.Empty ? null : await Read(a.Source.Key.RootId, id, false, ct);
    }

    internal async Task<IpqcTaskV1> Read(Guid root, Guid id, bool staged, CancellationToken ct)
    {
        var body = await db.Database.SqlQuery<byte[]>($"""
            SELECT t.body AS "Value" FROM cp6_ipqc_v1.tasks t
            JOIN cp6_ipqc_v1.commands c USING(tenant_id,environment_id,mode,root_id,operation_id,task_id,revision)
            JOIN cp6_main_owner_v1.operations j ON j.tenant_id=c.tenant_id AND j.owner=c.owner AND j.operation_id=c.operation_id
            WHERE t.tenant_id={Tenant} AND t.environment_id={environment} AND t.mode={mode}
                AND t.root_id={root} AND t.task_id={id} AND t.revision=1 AND c.writer_xid=t.writer_xid
                AND c.actor_id=t.actor_id AND c.context_digest=t.context_digest AND j.state='COMMITTED' AND j.actor_id=t.actor_id
                AND ((t.writer_xid IS NOT DISTINCT FROM pg_current_xact_id_if_assigned())={staged})
                AND j.result_bytes=t.body
            """).SingleOrDefaultAsync(ct) ?? throw Hidden();
        var result = JsonSerializer.Deserialize<IpqcTaskV1>(body) ?? throw Unavailable();
        if (result.Id != id || result.Revision != "1" || result.Source.Key.RootId != root ||
            result.Digest != Digest(result with { Digest = "" })) throw Unavailable();
        var slots = await db.Database.SqlQuery<byte[]>($"""
            SELECT s.body AS "Value" FROM cp6_ipqc_v1.slots s
            JOIN cp6_ipqc_v1.tasks t USING(tenant_id,environment_id,mode,root_id,task_id,revision,writer_xid)
            WHERE s.tenant_id={Tenant} AND s.environment_id={environment} AND s.mode={mode} AND s.root_id={root}
                AND s.task_id={id} AND s.revision=1 ORDER BY s.slot_id COLLATE "C"
            """).ToArrayAsync(ct);
        if (slots.Length != result.Slots.Length || !slots.Zip(result.Slots.OrderBy(s => s.Id, StringComparer.Ordinal))
                .All(p => p.First.AsSpan().SequenceEqual(Bytes(p.Second)))) throw Unavailable();
        return result;
    }

    internal async Task Append(OperationsAccessV1 access, Guid operation, IpqcTaskV1 task, CancellationToken ct)
    {
        var root = task.Source.Key.RootId;
        var body = MainOwnerOperationJournalV1.Encode(task);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_ipqc_v1.tasks(tenant_id,environment_id,mode,root_id,task_id,revision,cycle,stage,
                source_id,source_revision,policy_digest,population_digest,context_digest,actor_id,operation_id,body,digest)
            VALUES({Tenant},{environment},{mode},{root},{task.Id},1,1,{task.Resolution.Context.Mapping.Stage},
                {task.Source.Head.Id},{task.Source.Head.Version},{task.Plan.PolicyRef.Digest},{task.Population.MemberSet.Digest},
                {task.Resolution.OriginalDigest},{access.ActorId},{operation},{body},{Hash(body)})
            """, ct);
        await AppendSlots(root, task.Id, task.Slots, ct);
        access.AtCommit(async t =>
        {
            if (!Equal(task, await Read(root, task.Id, true, t))) throw Unavailable();
        });
    }

    private async Task AppendSlots(Guid root, Guid task, IpqcSlotV1[] positions, CancellationToken ct)
    {
        var slots = positions.Select(s => Convert.ToBase64String(Bytes(s))).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_ipqc_v1.slots(tenant_id,environment_id,mode,root_id,task_id,revision,slot_id,
                requirement,member,point,episode,body)
            SELECT {Tenant},{environment},{mode},{root},{task},1,s->>'id',s->>'requirementId',s->>'memberId',
                s->>'pointId',s->>'episode',raw FROM (SELECT decode(v,'base64') AS raw FROM unnest({slots}) v) b
                CROSS JOIN LATERAL (SELECT convert_from(raw,'UTF8')::jsonb AS s) p
            """, ct);
    }
}
