using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

internal sealed record ProductionEventV1(ProductionEvidenceV1 Evidence, ProductionExecutionReceiptV1 Receipt,
    ProductionPartV1[] Coverage, string ResourceCut, string[] Targets);

internal sealed class ProductionExecutionLedgerV1(CP6Context db)
{
    internal const string Contract = "Main.Mes.ProductionExecution.v1";
    private readonly MainOwnerOperationJournalV1 journal = new(db);
    private Guid Tenant => db.CurrentTenantId;

    internal Task Hold(string kind, Guid id, CancellationToken ct)
    {
        var address = $"cp6-mes-exec-v1/{Tenant:D}/{kind}/{id:D}";
        return OwnerAdmissionLocksV1.Hold(db, address, () => db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({address},0)) /* execution-admission */
            """, ct), ct);
    }

    // writer_xid 记录顶层事务。释放保存点也不能使其变成已提交事实。
    internal async Task<ProductionEventV1?> Head(Guid root, Guid occurrence, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_mes_exec_v1.events
            WHERE tenant_id={Tenant} AND root_id={root} AND occurrence_id={occurrence}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        return bytes == null ? null : Decode<ProductionEventV1>(bytes);
    }

    internal async Task<ProductionEventV1?> Original(Guid actor, Guid root, Guid operation, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_mes_exec_v1.events
            WHERE tenant_id={Tenant} AND root_id={root} AND operation_id={operation}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (bytes == null) return null;
        var row = await journal.ReadCommitted(Contract, operation, ct);
        if (row?.Actor != actor) throw Hidden();
        var result = Decode<ProductionEventV1>(bytes);
        var receipt = result.Receipt;
        if (row.State != "COMMITTED" || row.Contract != Contract || receipt.OperationId != operation ||
            receipt.Intent.RootId != root || !row.Objects.SequenceEqual([root, receipt.Intent.OccurrenceId]) ||
            !MainOwnerOperationJournalV1.Matches(row, Bytes(new ProductionExecutionCommandV1(operation, receipt.Intent))) ||
            !MainOwnerOperationJournalV1.Encode(receipt).AsSpan().SequenceEqual(row.Result) ||
            Digest(result.Evidence) != receipt.Intent.EvidenceDigest) throw Unavailable();
        return result;
    }

    // 对 WO 的事实引用按稳定执行代次和业务修订签发。现场来源、运输别名和产出候选各有自己的标识。
    internal static EngineeringSourceRefV1 WorkOrderRef(ProductionEventV1 value) =>
        new("MES-EXEC", value.Evidence.Generation, value.Receipt.Revision, Digest(value));

    internal async Task<ProductionEventV1?> ForWorkOrder(Guid actor, Guid root, Guid generation, long revision,
        CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_mes_exec_v1.events
            WHERE tenant_id={Tenant} AND root_id={root} AND generation={generation} AND revision={revision}
              AND 'WO'=ANY(targets) AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (bytes == null) return null;
        var value = Decode<ProductionEventV1>(bytes);
        var e = value.Evidence;
        var r = value.Receipt;
        if (!value.Targets.Contains("WO") || e.Generation != generation || e.Scope.RootId != root ||
            r.Revision != revision.ToString(CultureInfo.InvariantCulture) ||
            e.ExpectedRevision != (revision - 1).ToString(CultureInfo.InvariantCulture) ||
            e.Scope.Authority.TenantId != Tenant || e.Scope.Authority.ActorId != actor ||
            r.Intent.Source != e.Source || r.Intent.Generation != generation || r.Intent.IdentityDomain != e.IdentityDomain ||
            r.Intent.OccurrenceId != e.Scope.OccurrenceId || r.Intent.ExpectedRevision != e.ExpectedRevision ||
            r.Intent.Action != e.Action || !bytes.AsSpan().SequenceEqual(Bytes(value)) ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_mes_exec_v1.events WHERE tenant_id={Tenant} AND operation_id={r.OperationId}
                    AND root_id={root} AND generation={generation} AND revision={revision} AND digest={Hash(bytes)}
                    AND domain_id={e.IdentityDomain} AND actual_id={e.StableOccurrenceId} AND occurrence_id={e.Scope.OccurrenceId}
                    AND source_id={e.Source.Id} AND source_revision={e.Source.Version} AND action={e.Action}
                    AND good={Number(r.Good)} AND defect={Number(r.Defect)} AND targets={value.Targets}
                    AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(ct) ||
            await Original(actor, root, r.OperationId, ct) is not { } original || !Equal(value, original))
            throw Unavailable();
        return value;
    }

    internal async Task RequireUnused(ProductionEvidenceV1 e, CancellationToken ct)
    {
        // 开工占用物理发生与累计域。后续只对来源修订去重，发生和区间由准确前驱约束。
        var domains = RegistrationDomains(e);
        foreach (var domain in domains) await Hold("material-domain", domain, ct);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_mes_exec_v1.events WHERE tenant_id={Tenant}
              AND ((source_id={e.Source.Id} AND source_revision={e.Source.Version})
               OR ({e.Action}='START' AND action='START' AND (generation={e.Generation}
                   OR basis_domains && {domains}
                   OR (domain_id={e.IdentityDomain} AND (root_id<>{e.Scope.RootId}
                       OR occurrence_id={e.Scope.OccurrenceId} OR actual_id={e.StableOccurrenceId}))))))
            AS "Value"
            """).SingleAsync(ct)) throw Error("EXEC_DUPLICATE_OBSERVATION");
    }

    private static Guid[] RegistrationDomains(ProductionEvidenceV1 e) => e.Action == "START"
        ? e.Targets.Select(t => t.BasisDomainId).Distinct().Order().ToArray() : [];

    internal async Task Append(OperationsAccessV1 access, ProductionEventV1 value, CancellationToken ct)
    {
        var r = value.Receipt;
        var i = r.Intent;
        var evidence = value.Evidence;
        var body = Bytes(value);
        var revision = long.Parse(r.Revision, CultureInfo.InvariantCulture);
        var firstEntry = evidence.Meters.SingleOrDefault(m => m.Limit.Profile == "REL-UNIT-START-v1");
        var unitStart = firstEntry != null && i.Action == "START" ? Number(firstEntry.Value) : 0m;
        if (unitStart > 0 && await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_mes_exec_v1.events WHERE tenant_id={Tenant} AND domain_id={i.IdentityDomain}
                AND unit_start>0) AS "Value"
            """).SingleAsync(ct)) throw Error("EXEC_UNIT_ALREADY_STARTED");
        await journal.Store(Contract, Contract, r.OperationId, access.ActorId,
            Bytes(new ProductionExecutionCommandV1(r.OperationId, i)), r, [i.RootId, i.OccurrenceId],
            new { i.Action, i.Generation, i.Source, i.EvidenceDigest, access.ReadScopeVersion, value.Targets }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_exec_v1.events(tenant_id,operation_id,root_id,occurrence_id,generation,revision,
                domain_id,actual_id,source_id,source_revision,action,unit_start,good,defect,body,digest,targets,basis_domains)
            VALUES({Tenant},{r.OperationId},{i.RootId},{i.OccurrenceId},{i.Generation},{revision},
                {i.IdentityDomain},{evidence.StableOccurrenceId},{i.Source.Id},{i.Source.Version},{i.Action},
                {unitStart},{Number(r.Good)},{Number(r.Defect)},{body},{Hash(body)},{value.Targets},{RegistrationDomains(evidence)})
            """, ct);
        access.AtCommit(async last =>
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_mes_exec_v1.events e JOIN cp6_main_owner_v1.operations j
                    ON e.tenant_id=j.tenant_id AND j.operation_id=e.operation_id AND j.owner=e.owner
                    WHERE e.tenant_id={Tenant} AND e.operation_id={r.OperationId} AND e.digest={Hash(body)}
                      AND e.writer_xid=pg_current_xact_id_if_assigned() AND j.actor_id={access.ActorId}
                      AND j.result_bytes={MainOwnerOperationJournalV1.Encode(r)}) AS "Value"
                """).SingleAsync(last)) throw Unavailable();
        });
    }
}
