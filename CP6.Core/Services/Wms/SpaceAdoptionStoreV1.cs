using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;

namespace CP6.Core.Services.Wms;

internal sealed class SpaceAdoptionStoreV1(CP6Context db)
{
    internal const string DecisionOwner = "Main.Wms.SpaceAdoption.Decision.v1";
    private Guid Tenant => db.CurrentTenantId;

    private sealed record Row(Guid Id, byte[] Body, string Fingerprint);
    private static T? Read<T>(Row? row) where T : class
    {
        if (row == null) return null;
        if (Digest(row.Body) != row.Fingerprint) throw Unproven();
        return JsonSerializer.Deserialize<T>(row.Body) ?? throw Unproven();
    }
    private static SpaceAdoptionOriginalV1? Original(Row? row)
    {
        var result = Read<SpaceAdoptionOriginalV1>(row);
        if (result != null && row!.Id != result.Plan.CanonicalId) throw Unproven();
        return result;
    }

    // recorded_xact 记录顶层事务号。即使在已释放的保存点中追加，原键查询也看不到本事务的暂存原件。
    private IQueryable<Row> Inbox(Guid warehouse) => db.Database.SqlQuery<Row>($"""
        SELECT canonical_id AS "Id", body AS "Body", digest AS "Fingerprint", sequence
        FROM cp6_wms_adoption_v1.intakes WHERE tenant_id={Tenant} AND warehouse_id={warehouse}
          AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
        """);

    internal async Task<Guid[]> Page(Guid warehouse, int offset, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT canonical_id AS "Value" FROM cp6_wms_adoption_v1.intakes
            WHERE tenant_id={Tenant} AND warehouse_id={warehouse}
              AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY sequence DESC OFFSET {offset} LIMIT 50
            """).ToArrayAsync(ct);

    internal async Task<SpaceAdoptionOriginalV1> Load(Guid warehouse, Guid id, CancellationToken ct) =>
        Original(await Inbox(warehouse).SingleOrDefaultAsync(x => x.Id == id, ct)) ?? throw SpaceTargetDefinitionService.Hidden();

    internal async Task<SpaceAdoptionOriginalV1?> BySlot(string slot, CancellationToken ct) =>
        Original(await db.Database.SqlQuery<Row>($"""
            SELECT canonical_id AS "Id",body AS "Body",digest AS "Fingerprint" FROM cp6_wms_adoption_v1.intakes
            WHERE tenant_id={Tenant} AND slot={slot} AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct));

    internal sealed record DeliveryRow(Guid Id, Guid Check, string Alias, byte[] Raw);
    internal Task<DeliveryRow?> Delivery(Guid operation, CancellationToken ct) =>
        db.Database.SqlQuery<DeliveryRow>($"""
            SELECT canonical_id AS "Id",precheck_id AS "Check",alias AS "Alias",raw AS "Raw"
            FROM cp6_wms_adoption_v1.deliveries WHERE tenant_id={Tenant} AND operation_id={operation}
              AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);

    internal async Task Receive(SpaceAdoptionOriginalV1 item, CancellationToken ct)
    {
        var body = Encode(item);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_adoption_v1.intakes(tenant_id,warehouse_id,canonical_id,slot,body,digest)
            VALUES({Tenant},{item.Plan.WarehouseId},{item.Plan.CanonicalId},{Slot(item.Envelope.Publication)},{body},{Digest(body)})
            """, ct);
    }

    internal async Task RecordDelivery(OperationsAccessV1 access, SpaceAdoptionOriginalV1 item,
        SpaceDeliveryV1 delivery, byte[] raw, int[] sizes, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_adoption_v1.deliveries(tenant_id,operation_id,canonical_id,raw,digest,part_sizes,alias,precheck_id)
            VALUES({Tenant},{delivery.OperationId},{item.Plan.CanonicalId},{raw},{delivery.RawDigest},{sizes},
                {delivery.Alias},{delivery.PrecheckId})
            """, ct);
        await new MainOwnerOperationJournalV1(db).Store("Main.Wms.SpaceAdoption.Receive.v1", "SPACE-DELIVERY/1",
            delivery.OperationId, access.ActorId, raw, new { item.Plan.CanonicalId, item.Plan.SemanticDigest, state = "RECEIVED" },
            [item.Plan.CanonicalId], new { delivery.Alias, delivery.PrecheckId, delivery.RawDigest, sizes }, ct);
    }

    internal async Task<SpaceAdoptionDecisionV1?> Decision(Guid id, CancellationToken ct) =>
        Read<SpaceAdoptionDecisionV1>(await db.Database.SqlQuery<Row>($"""
            SELECT canonical_id AS "Id",body AS "Body",digest AS "Fingerprint" FROM cp6_wms_adoption_v1.decisions
            WHERE tenant_id={Tenant} AND canonical_id={id} AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct));

    internal sealed record Head(Guid CanonicalId, Guid ReceiptId);
    internal Task<Head?> Current(Guid target, CancellationToken ct) =>
        db.Database.SqlQuery<Head>($"""
            SELECT canonical_id AS "CanonicalId",receipt_id AS "ReceiptId" FROM cp6_wms_adoption_v1.decisions
            WHERE tenant_id={Tenant} AND target_id={target} AND state='APPLIED'
              AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY sequence DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    internal async Task RequirePredecessor(SpaceAdoptionOriginalV1 item, CancellationToken ct)
    {
        var p = item.Envelope.Publication;
        var head = await Current(p.Definition.Id, ct);
        if (head?.ReceiptId != p.BaseReceipt) throw Stale();
        if (head != null)
        {
            var prior = await Load(item.Plan.WarehouseId, head.CanonicalId, ct);
            if (prior.Plan.Layout != p.BaseLayout || prior.Plan.Site.Id != p.Site.Id
                || prior.Envelope.Publication.System != p.System || prior.Envelope.Publication.Namespace != p.Namespace)
                throw Stale();
        }
    }

    internal async Task CheckReservation(SpaceAdoptionOriginalV1 item, CancellationToken ct)
    {
        await RequirePredecessor(item, ct);
        var p = item.Plan;
        var source = item.Envelope.Publication;
        // 未决范围包含父节点和来源声明的运行依赖。同出版的分区还必须有同一份发布前批准。
        var conflicts = await db.Database.SqlQuery<Guid>($"""
            SELECT w.canonical_id AS "Value" FROM cp6_wms_adoption_v1.writers w
            LEFT JOIN cp6_wms_adoption_v1.decisions d USING(tenant_id,canonical_id)
            JOIN cp6_wms_adoption_v1.intakes i USING(tenant_id,canonical_id)
            WHERE w.tenant_id={Tenant} AND w.canonical_id<>{p.CanonicalId}
              AND ((d.state IS NULL AND (w.target_id={p.Definition.Id} OR w.dependencies && {item.Dependencies}))
                OR (convert_from(i.body,'UTF8')::jsonb#>>ARRAY['Plan','Site','Id']={p.Site.Id.ToString("D")}
                  AND convert_from(i.body,'UTF8')::jsonb#>>ARRAY['Plan','PublicationRef']={p.PublicationRef}
                  AND convert_from(i.body,'UTF8')::jsonb#>>ARRAY['Plan','PublicationVersion']={p.PublicationVersion}
                  AND convert_from(i.body,'UTF8')::jsonb#>>ARRAY['Envelope','Publication','System']={source.System}
                  AND convert_from(i.body,'UTF8')::jsonb#>>ARRAY['Envelope','Publication','Namespace']={source.Namespace}
                  AND (w.dependencies && {item.Dependencies} OR {source.Partition == null}
                    OR convert_from(i.body,'UTF8')::jsonb#>ARRAY['Envelope','Publication','Partition'] IS DISTINCT FROM
                      {JsonSerializer.Serialize(source.Partition)}::jsonb)))
            LIMIT 1
            """).ToArrayAsync(ct);
        if (conflicts.Length != 0) throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("SPACE_ADOPTION_OVERLAP", 409);
    }

    internal async Task Reserve(SpaceAdoptionOriginalV1 item, EngineeringSourceRefV1 binding, CancellationToken ct)
    {
        await CheckReservation(item, ct);
        var p = item.Plan;
        var ids = p.Members.Select(x => x.SourceId).ToArray();
        var codes = p.Members.Select(x => x.Code).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_adoption_v1.writers(tenant_id,canonical_id,execution_id,target_id,warehouse_id,
              warehouse,dependencies,bin_ids,codes,binding,epoch)
            VALUES({Tenant},{p.CanonicalId},{item.ExecutionId},{p.Definition.Id},{p.WarehouseId},
              {item.WarehouseCode},{item.Dependencies},{ids},{codes},{JsonSerializer.Serialize(binding)}::jsonb,1)
            """, ct);
    }

    internal async Task RequireCoverage(CancellationToken ct)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT cp6_location_draft_v1.ready() AND (SELECT count(*)=3 FROM pg_trigger g
              WHERE g.tgenabled IN ('O','A') AND g.tgqual IS NULL AND g.tgnargs=0 AND g.tgattr=''::int2vector
              AND (g.tgrelid,g.tgname,g.tgfoid,g.tgtype,g.tgdeferrable,g.tginitdeferred) IN
                (('public."T_WmsBin"'::regclass,'adoption_reserved','cp6_wms_adoption_v1.protect()'::regprocedure,31,false,false),
                 ('cp6_space_bin_v1.batches'::regclass,'adoption_batch','cp6_wms_adoption_v1.check_batch()'::regprocedure,5,true,true),
                 ('cp6_wms_adoption_v1.decisions'::regclass,'adoption_decision','cp6_wms_adoption_v1.check_decision()'::regprocedure,5,true,true)))
              AS "Value"
            """).SingleAsync(ct)) throw Unproven();
    }

    internal async Task RequireWriter(SpaceAdoptionOriginalV1 item, EngineeringSourceRefV1 binding, CancellationToken ct)
    {
        await RequireCoverage(ct);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_wms_adoption_v1.writers w WHERE w.tenant_id={Tenant}
              AND w.canonical_id={item.Plan.CanonicalId} AND w.execution_id={item.ExecutionId}
              AND w.binding={JsonSerializer.Serialize(binding)}::jsonb AND w.epoch=1
              AND w.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned())
              AND NOT EXISTS(SELECT FROM cp6_space_bin_v1.protections g WHERE g.tenant_id={Tenant}
                AND g.warehouse_id={item.Plan.WarehouseId} AND (g.epoch<>1 OR g.binding<>{JsonSerializer.Serialize(binding)}::jsonb))
              AS "Value"
            """).SingleAsync(ct)) throw Unproven();
        await RequirePredecessor(item, ct);
    }

    internal async Task<SpaceAdoptionWriteV1[]> Map(SpaceAdoptionOriginalV1 item, CancellationToken ct)
    {
        var rows = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_adoption_v1.mappings(tenant_id,canonical_id,ordinal,bin_id,location_id,operation_id,
              source_revision,mapping,baseline)
            SELECT m.tenant_id,{item.Plan.CanonicalId},m.ordinal,m.bin_id,(m.result->>'LocationId')::uuid,
              m.operation_id,(m.actual->>'Version')::bigint,m.result->'Decision',m.actual
            FROM cp6_space_bin_v1.members m JOIN cp6_space_bin_v1.batches b USING(tenant_id,execution_id)
            WHERE m.tenant_id={Tenant} AND m.execution_id={item.ExecutionId} AND b.writer_xid=pg_current_xact_id()
            """, ct);
        if (rows != item.Plan.Members.Length) throw Unproven();
        return await ReadWrites(item, ct);
    }

    // 应用与查回取同一原生有序写集。只读当时的实际行和原生快照，不取现在的目录值。
    internal Task<SpaceAdoptionWriteV1[]> ReadWrites(SpaceAdoptionOriginalV1 item, CancellationToken ct) =>
        db.Database.SqlQuery<SpaceAdoptionWriteV1>($"""
            SELECT bin_id AS "SourceId",(result->>'LocationId')::uuid AS "LocationId",operation_id AS "OperationId",
              action AS "Action",result->>'Effect' AS "Effect",result->>'Etag' AS "LocationEtag",
              encode(sha256(convert_to(actual::text,'UTF8')),'hex') AS "BinDigest",
              encode(sha256(convert_to(native::text,'UTF8')),'hex') AS "NativeDigest"
            FROM cp6_space_bin_v1.members WHERE tenant_id={Tenant} AND execution_id={item.ExecutionId} ORDER BY ordinal
            """).ToArrayAsync(ct);

    internal async Task Decide(OperationsAccessV1 access, SpaceAdoptionOriginalV1 item, SpaceAdoptionDecisionV1 decision,
        string eiDecision, CancellationToken ct)
    {
        var p = item.Plan;
        var state = decision.Receipt == null ? "SEALED_NO_EFFECT" : "APPLIED";
        var id = (decision.Receipt?.Reference ?? decision.Closure!).Id;
        var bytes = Encode(decision);
        await new MainOwnerOperationJournalV1(db).Store(DecisionOwner, "SPACE-DECISION/1", p.CanonicalId,
            access.ActorId, Encode(new { item.ExecutionId, p.SemanticDigest, eiDecision }), decision, [p.Definition.Id],
            new { p.ConsumerOperationId, p.CanonicalId, p.SemanticDigest, state, id }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_adoption_v1.decisions(tenant_id,canonical_id,execution_id,target_id,receipt_id,predecessor,state,body,digest)
            VALUES({Tenant},{p.CanonicalId},{item.ExecutionId},{p.Definition.Id},{id},{p.BaseReceipt},{state},{bytes},{Digest(bytes)})
            """, ct);
        access.AtCommit(async t =>
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_wms_adoption_v1.decisions
                  WHERE tenant_id={Tenant} AND canonical_id={p.CanonicalId} AND recorded_xact=pg_current_xact_id()
                    AND body={bytes} AND state={state}) AS "Value"
                """).SingleAsync(t)) throw Unproven();
        });
    }
}
