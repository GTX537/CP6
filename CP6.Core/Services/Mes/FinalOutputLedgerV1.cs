using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

internal sealed class FinalOutputLedgerV1(CP6Context db)
{
    private const string Contract = "Main.Mes.FinalOutput.v1";
    private readonly MainOwnerOperationJournalV1 journal = new(db);
    private Guid Tenant => db.CurrentTenantId;

    internal Task Hold(string kind, Guid id, CancellationToken ct)
    {
        var address = $"cp6-mes-output-v1/{Tenant:D}/{kind}/{id:D}";
        return OwnerAdmissionLocksV1.Hold(db, address, () => db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({address},0)) /* output-admission */
            """, ct), ct);
    }

    // 日志与本域事实必须共同可见。顶层事务号也覆盖已经释放的保存点。
    internal async Task<T?> Original<T>(OperationsAccessV1 access, Guid root, Guid operation, string kind,
        byte[]? input, CancellationToken ct) where T : class
    {
        var row = await journal.ReadCommitted(Contract, operation, ct);
        if (row == null) return null;
        var linked = await db.Database.SqlQuery<string>($"""
            SELECT kind AS "Value" FROM cp6_mes_output_v1.commands
            WHERE tenant_id={Tenant} AND root_id={root} AND operation_id={operation} AND actor_id={access.ActorId}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (row.Actor != access.ActorId || linked == null) throw Hidden();
        if (row.State != "COMMITTED" || row.Contract != Contract || row.Input == null ||
            !MainOwnerOperationJournalV1.Matches(row, row.Input) || row.Objects.Length != 2 || row.Objects[0] != root)
            throw Unavailable();
        if (kind != linked) throw Hidden();
        if (input != null && !MainOwnerOperationJournalV1.Matches(row, input))
            throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT");
        return JsonSerializer.Deserialize<T>(row.Result) ?? throw Unavailable();
    }

    // 关闭编号与入库申请键不同。只从已提交的关闭原件取申请，不能用本次正文代替。
    internal async Task<OutputGrantCommandV1?> ClosedRequest(OperationsAccessV1 access, Guid root, Guid operation,
        CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT j.input_bytes AS "Value" FROM cp6_mes_output_v1.closures x
              JOIN cp6_mes_output_v1.commands c USING(tenant_id,environment_id,root_id,execution_id,operation_id)
              JOIN cp6_main_owner_v1.operations j ON j.tenant_id=c.tenant_id AND j.owner=c.owner
                AND j.operation_id=c.operation_id AND j.actor_id=c.actor_id
            WHERE x.tenant_id={Tenant} AND x.root_id={root} AND x.operation_id={operation}
              AND c.actor_id={access.ActorId} AND c.kind='CLOSE' AND c.writer_xid=x.writer_xid
              AND x.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (bytes == null) return null;
        var command = Decode<OutputCloseCommandV1>(bytes);
        if (command.OperationId != operation || command.Original.RootId != root) throw Unavailable();
        return command.Original;
    }

    internal async Task Append<T>(OperationsAccessV1 access, WorkOrderExecutionReceiptV1 fact, Guid operation,
        string kind, byte[] input, T result, CancellationToken ct, bool atFinalDecision = false) where T : class
    {
        var root = fact.Scope.RootId;
        var environment = fact.Scope.Authority.EnvironmentId;
        if (!access.OwnsContext(db) || !access.HoldsWriteFence || fact.Scope.Authority.TenantId != Tenant ||
            fact.Scope.Authority.ActorId != access.ActorId) throw Unavailable();
        await journal.Store(Contract, Contract, operation, access.ActorId, input, result, [root, fact.ExecutionId],
            new { kind, fact.Fact, fact.IdentityDomain, fact.ActualId, fact.EvidenceVersion, access.ReadScopeVersion }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_output_v1.commands(tenant_id,environment_id,operation_id,actor_id,root_id,execution_id,kind)
            VALUES({Tenant},{environment},{operation},{access.ActorId},{root},{fact.ExecutionId},{kind})
            """, ct);
        var expected = MainOwnerOperationJournalV1.Encode(result);
        // 已在末次复核回调内签发的计划当场校验，不能再向正在遍历的回调集合追加。
        if (atFinalDecision) await Verify(ct);
        else access.AtCommit(Verify);

        async Task Verify(CancellationToken last)
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_mes_output_v1.commands c
                    JOIN cp6_main_owner_v1.operations j USING(tenant_id,owner,operation_id)
                    WHERE c.tenant_id={Tenant} AND c.operation_id={operation} AND c.root_id={root}
                      AND c.writer_xid=pg_current_xact_id_if_assigned() AND c.kind={kind}
                      AND j.actor_id={access.ActorId} AND j.input_bytes={input} AND j.result_bytes={expected})
                    AS "Value"
                """).SingleAsync(last)) throw Unavailable();
        }
    }

    internal Task<bool> Claimed(WorkOrderExecutionReceiptV1 fact, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_mes_output_v1.outputs WHERE tenant_id={Tenant}
                AND environment_id={fact.Scope.Authority.EnvironmentId}
                AND ((domain_id={fact.IdentityDomain} AND actual_id={fact.ActualId})
                  OR generation={fact.Fact.Id} OR execution_id={fact.ExecutionId})) AS "Value"
            """).SingleAsync(ct);

    internal async Task Publish(OperationsAccessV1 access, OutputDeclarationReceiptV1 result, CancellationToken ct)
    {
        var output = result.Output;
        var r = output.Fact;
        var s = r.Scope;
        var body = Bytes(output);
        var revision = long.Parse(r.Fact.Version, CultureInfo.InvariantCulture);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_output_v1.outputs(tenant_id,environment_id,output_id,root_id,operation_id,execution_id,
                adoption_id,domain_id,actual_id,occurrence_id,generation,revision,technical_id,quantity,allowance_id,body,digest)
            VALUES({Tenant},{s.Authority.EnvironmentId},{output.Id},{s.RootId},{result.OperationId},{r.ExecutionId},
                {r.OperationId},{r.IdentityDomain},{r.ActualId},{s.OccurrenceId},{r.Fact.Id},{revision},
                {output.Candidate.OutputId},{Number(output.Quantity)},{output.Allowance.Id},{body},{Hash(body)})
            """, ct);
        var supply = Supply(output);
        await Deliver("SUP", Bytes(supply));
        await Deliver("QA", QualityPayload(output));
        await Deliver("WO", body);
        access.AtCommit(async last =>
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT count(*)=3 AS "Value" FROM cp6_mes_output_v1.outputs o
                    JOIN cp6_mes_output_v1.deliveries d USING(tenant_id,output_id)
                    WHERE o.tenant_id={Tenant} AND o.output_id={output.Id} AND o.body={body}
                      AND o.writer_xid=pg_current_xact_id_if_assigned() AND d.writer_xid=o.writer_xid
                """).SingleAsync(last)) throw Unavailable();
        });

        Task Deliver(string target, byte[] payload) => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_output_v1.deliveries(tenant_id,output_id,target,body,digest)
            VALUES({Tenant},{output.Id},{target},{payload},{Hash(payload)})
            """, ct);
    }

    internal static OutputQualitySourceV1? Inspection(FinalOutputV1 output)
    {
        var q = output.Quality;
        if (q.Policy == null) return null;
        var binding = q.Binding;
        var unit = binding.Unit;
        var outputRef = new MatRef("MES-OUTPUT", output.Reference.Id, output.Reference.Version);
        return new("OUT-QA-SOURCE-1", q.SourceKey, q.Revision, null, new(outputRef, output.Reference.Digest),
            [binding.Range], new(unit.Owner, unit.Id.ToString("D"), unit.Version), Ref(binding.Baseline),
            new("MES-OUTPUT", binding.Purpose, output.Reference.Version),
            new(q.Policy.Policy.Owner, q.Policy.Policy.Id.ToString("D"), q.Policy.Policy.Version, q.Policy.Policy.Digest),
            binding.Stage, q.ReceiptMappings, null, new(outputRef with { Id = $"COVERAGE/{output.Id:D}" }, binding.CoverageDigest));
    }

    internal static byte[] QualityPayload(FinalOutputV1 output) => Inspection(output) is { } ready
        ? Bytes(ready) : Bytes(new { state = "QUALITY_POLICY_UNKNOWN", population = output.Quality });

    internal static OutputSupplyV1 Supply(FinalOutputV1 output)
    {
        var f = output.Fact;
        var s = f.Scope;
        var residual = Number(s.To) - Number(s.From) - Number(output.Quantity) - Number(f.Defect);
        return new(s.RootId, s.ReleaseId, s.SnapshotId, s.SnapshotDigest, f.IdentityDomain, f.ActualId,
            output.Candidate.OutputId, f.Fact, output.Reference, output.Unit, s.Purpose, f.OccurredAt,
            new(s.From, s.To), output.Coordinates, output.Quantity, InboundReceiptContractV1.Fixed(residual),
            InboundReceiptContractV1.Fixed(Number(f.Defect)), output.Quality.SourceKey, output.Quality.ReceiptMappings);
    }

    internal async Task<FinalOutputV1> Read(Guid root, Guid id, Guid actor, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT o.body AS "Value" FROM cp6_mes_output_v1.outputs o
              JOIN cp6_mes_output_v1.commands c USING(tenant_id,environment_id,root_id,operation_id,execution_id)
              JOIN cp6_mes_output_v1.deliveries d USING(tenant_id,output_id)
            WHERE o.tenant_id={Tenant} AND o.root_id={root} AND o.output_id={id} AND c.actor_id={actor}
              AND c.kind='DECLARE' AND o.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND c.writer_xid=o.writer_xid AND d.writer_xid=o.writer_xid AND d.target='WO' AND d.body=o.body
            """).SingleOrDefaultAsync(ct) ?? throw Hidden();
        var output = Decode<FinalOutputV1>(bytes);
        if (output.Id != id || output.Fact.Scope.RootId != root || output.Fact.Scope.Authority.TenantId != Tenant ||
            output.Fact.Scope.Authority.ActorId != actor || !bytes.AsSpan().SequenceEqual(Bytes(output))) throw Unavailable();
        return output;
    }

    internal async Task RequireDelivery(Guid id, string target, byte[] expected, CancellationToken ct)
    {
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_mes_output_v1.deliveries WHERE tenant_id={Tenant} AND output_id={id}
                AND target={target} AND body={expected} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct)) throw Unavailable();
    }
}
