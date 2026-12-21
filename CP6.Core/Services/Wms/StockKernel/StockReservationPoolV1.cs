using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed partial class StockProfileExecutorV1
{
    // 登记、准备可能在收集根锁前就收到 40001。仅标记本事务参加重试，不提前声明已取得任何锁。
    internal static void TrackReservation(CP6Context db)
    {
        var transaction=db.Database.CurrentTransaction??throw StockProfileRegistryV1.NativeRequired();
        PostingBatches.GetValue(transaction,_=>new PostingBatch());
    }
}

// 数量池不含批号、容器和位置。物理行仍使用原生行标识和独立的流水版本。
internal sealed record StockReservationDomainV1(Guid SiteId, FulfilmentRefV1 ProductRef,
    ReturnStockTechnicalV1 TechnicalIdentity, ReturnStockOwnerV1 Owner, ReturnStockCodeV1 OriginPurposeRef,
    ReturnStockCodeV1 BaseUomRef, ReturnStockCodeV1 PrecisionPolicyRef)
{
    internal static StockReservationDomainV1 From(ReturnStockDimensionsV1 d) =>
        new(d.SiteId,d.ProductRef,d.TechnicalIdentity,d.Owner,d.OriginPurposeRef,d.BaseUomRef,d.PrecisionPolicyRef);

    internal Guid PoolId(Guid tenant) => new(Convert.FromHexString(
        StockPlanContractV1.Digest("STK-RSV-POOL-1",new { tenant, dimensions=this })[..32]),bigEndian:true);
}

internal sealed record StockReservationRowV1(Guid RowId, Guid WarehouseId, Guid LocationId,
    string Revision, string RowVersion, bool Blocked, ReturnStockDimensionsV1 Dimensions, Guid[] Roots);

internal sealed record StockReservationPoolV1(Guid Tenant, StockReservationDomainV1 Domain,
    ReturnStockPoolVersionV1 Version, StockReservationRowV1[] Members)
{
    private sealed record Link(Guid Pool, Guid Root, byte[] Dimensions, string Digest, long Sequence);
    private static Exception Stale() => Error("STOCK_POOL_VERSION_CONFLICT",409);

    // 从已提交的原生根和位置腿枚举成员，不接受外部调用方指定一页候选作为全集。
    internal static async Task<StockReservationPoolV1> Capture(CP6Context db, OperationsAccessV1 reader,
        StockReservationDomainV1 domain, CancellationToken ct)
    {
        var tenant=db.CurrentTenantId;
        if (tenant==Guid.Empty || !reader.OwnsContext(db) || db.Database.CurrentTransaction is null ||
            domain.SiteId==Guid.Empty) throw Stale();
        var poolId=domain.PoolId(tenant);
        var domainJson=JsonSerializer.Serialize(domain,RmaFormalStoreV1.Json);
        var snapshot=(await StockCommittedCutV1.Capture(db,ct)).For(db);
        var links=await db.Database.SqlQuery<Link>($"""
            WITH members AS (
                SELECT DISTINCT w.pool_id, i.root_id, i.dimensions, w.dimension_digest
                FROM cp6_stock_posting_v1.root_identities i
                JOIN cp6_stock_posting_v1.root_legs r USING(tenant_id,root_id)
                JOIN cp6_stock_posting_v1.legs l ON (l.tenant_id,l.terminal_owner,l.terminal_id,l.line_key,l.ordinal)
                    =(r.tenant_id,r.terminal_owner,r.terminal_id,r.line_key,r.ordinal)
                JOIN cp6_stock_posting_v1.pool_writes w ON (w.tenant_id,w.movement_id)=(l.tenant_id,l.movement_id)
                JOIN cp6_stock_posting_v1.executions e ON (e.tenant_id,e.terminal_owner,e.terminal_id)
                    =(r.tenant_id,r.terminal_owner,r.terminal_id)
                WHERE i.tenant_id={tenant} AND i.origin_site={domain.SiteId}
                  AND (convert_from(i.dimensions,'UTF8')::jsonb - ARRAY['lot','serialRef','handlingUnitRef'])={domainJson}::jsonb
                  AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            )
            SELECT m.pool_id AS "Pool",m.root_id AS "Root",m.dimensions AS "Dimensions",m.dimension_digest AS "Digest",
              (SELECT max(sequence) FROM cp6_stock_return_v1.movement_sequences
               WHERE tenant_id={tenant} AND pool_id=m.pool_id) AS "Sequence"
            FROM members m ORDER BY m.pool_id,m.root_id LIMIT {StockSourceFactsV1.Limit+1}
            """).ToArrayAsync(ct);
        if(links.Length>StockSourceFactsV1.Limit) throw Error("STOCK_SOURCE_LIMIT",409);
        var ids=links.Select(l=>l.Pool).Distinct().ToArray();
        var rows=await (from s in reader.InventoryStocks() where ids.Contains(s.Id)
            join w in db.Warehouses.AsNoTracking() on s.WarehouseCd equals w.WarehouseCd
            join l in reader.TransferLocations() on new {s.WarehouseCd,s.LocationCd} equals new {l.WarehouseCd,l.LocationCd}
            where !w.IsDeleted && !l.IsDeleted
            select new {s.Id,s.LotNo,s.UnitCd,s.OwnerType,s.RowVersion,Warehouse=w.Id,Location=l.Id,
                Blocked=s.RecallFlag || l.IsBlocked}).ToArrayAsync(ct);
        if (rows.Length!=ids.Length || !rows.Select(r=>r.Id).ToHashSet().SetEquals(ids))
            throw StockBirthDisclosureV1.Hidden();
        var members=new List<StockReservationRowV1>();
        // 基线流水单调增长。没有物理流水的逻辑承诺、分配由真实动作原件推进版本。
        var revision=await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_stock_posting_v1.action_results a
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE a.tenant_id={tenant} AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
              AND convert_from(a.original_intent,'UTF8')::jsonb->'reservationPool'->'version'->>'poolId'={poolId.ToString("D")}
            """).SingleAsync(ct);
        foreach(var group in links.GroupBy(x=>x.Pool).OrderBy(g=>g.Key))
        {
            var row=rows.Single(r=>r.Id==group.Key);
            var dims=group.Select(x=>JsonSerializer.Deserialize<ReturnStockDimensionsV1>(x.Dimensions,RmaFormalStoreV1.Json)!).ToArray();
            var d=dims[0];
            var sequence=group.First().Sequence;
            if (row.RowVersion is not {Length:>0} || sequence<1 || group.Any(x=>x.Sequence!=sequence ||
                x.Digest!=StockPostingPoolWriterV1.DimensionKey(d)) ||
                dims.Any(x=>StockReservationDomainV1.From(x)!=domain || x.Lot!=d.Lot) ||
                row.UnitCd!=domain.BaseUomRef.Id || row.OwnerType!=domain.Owner.Kind ||
                row.LotNo!=(d.Lot.LotCode??"")) throw Error("STOCK_POOL_DIMENSION_CONFLICT",409);
            revision=checked(revision+sequence);
            members.Add(new(row.Id,row.Warehouse,row.Location,sequence.ToString(CultureInfo.InvariantCulture),
                Convert.ToHexStringLower(row.RowVersion),row.Blocked,d,group.Select(x=>x.Root).Distinct().Order().ToArray()));
        }
        return new(tenant,domain,new(poolId,revision.ToString(CultureInfo.InvariantCulture)),members.ToArray());
    }

    internal async Task<ReturnStockPoolVersionV1[]> Resolve(CP6Context db,OperationsAccessV1 reader,
        StockControlAdmissionV1 admitted,StockActionInputV1 request,ReturnStockPoolVersionV1[] expected,
        IReadOnlyDictionary<Guid,decimal> deltas,CancellationToken ct)
    {
        if (admitted.Source.Action.Locator.Producer!="WMS-RSV" ||
            request.WriteKind is not ("CLAIM_CREATE" or "CLAIM_BACKING" or "CLAIM_ALLOCATE" or "CLAIM_RELEASE") ||
            expected.Length!=1 || expected[0]!=Version || admitted.Unit!=Domain.BaseUomRef ||
            Tenant!=db.CurrentTenantId || !deltas.Keys.ToHashSet().SetEquals(admitted.Pools.Keys) ||
            Digest(this)!=Digest(await Capture(db,reader,Domain,ct))) throw Stale();
        var involved=Members.Where(x=>deltas.ContainsKey(x.RowId)).ToArray();
        // 撤掉本次占用不属于新增使用。冻结和召回保持原状，向量及位置仍须逐一相符。
        var release=request.WriteKind=="CLAIM_RELEASE";
        if (involved.Length!=deltas.Count || involved.Any(x=>x.Blocked && !release || admitted.Pools[x.RowId]!=x.Dimensions) ||
            release && deltas.Values.Any(x=>x>=0))
            throw Stale();
        var spans=request.Input.GetProperty(request.WriteKind=="CLAIM_CREATE"?"backing":"spans")
            .Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json)!;
        foreach(var span in spans)
        {
            var located=await StockControlRangesV1.Located(db,span,ct);
            if (located.Count!=1 || !involved.Any(x=>located.ContainsKey(x.RowId) && x.Roots.Contains(span.RootId)))
                throw Stale();
        }
        if(release)
        {
            var created=await db.Database.SqlQuery<Guid?>($"""
                SELECT (convert_from(a.original_intent,'UTF8')::jsonb->'reservationPool'->'version'->>'poolId')::uuid AS "Value"
                FROM cp6_stock_posting_v1.action_results a JOIN cp6_stock_posting_v1.executions e
                  USING(tenant_id,terminal_owner,terminal_id)
                WHERE a.tenant_id={Tenant} AND a.subject_id={admitted.Subject} AND e.write_kind='CLAIM_CREATE'
                  AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                """).SingleOrDefaultAsync(ct);
            if(created!=Version.PoolId)throw Stale();
        }
        return involved.Select(x=>new ReturnStockPoolVersionV1(x.RowId,x.Revision)).ToArray();
    }
}
