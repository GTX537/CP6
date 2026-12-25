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
    private sealed record Link(Guid? Pool,Guid Root,Guid Origin,byte[] Dimensions,string? Digest,string? Lot,
        string? Site,string? Warehouse,string? Location,string Account,bool Valid,long? Sequence);
    private sealed record Member(Guid Pool,Guid Root,ReturnStockDimensionsV1 Dimensions,string? Warehouse,
        string? Location,long Sequence,bool Valid);
    private static Exception Conflict() => Error("STOCK_POOL_DIMENSION_CONFLICT",409);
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
        // 旧退货、处置按出生维度写池。数量过账按实际库位写池，冲销沿用被冲销腿的地点原件。
        // 逐执行展开一次签发的明细。缺行、重行、缺地点等都保留到校验，不用摘要反查站点。
        var candidates=await db.Database.SqlQuery<Link>($"""
            WITH physical AS MATERIALIZED (
                SELECT DISTINCT i.root_id,i.origin_site,i.dimensions,r.account_digest,l.terminal_owner,l.terminal_id,l.line_key,
                  l.ordinal,l.movement_id,l.delta,convert_from(l.body,'UTF8')::jsonb->'leg' AS leg,
                  e.write_kind,w.pool_id,w.dimension_digest,w.lot,w.product,w.owner,w.original_id,
                  s.pool_id AS recorded_pool
                FROM cp6_stock_posting_v1.root_identities i
                JOIN cp6_stock_posting_v1.root_legs r USING(tenant_id,root_id)
                JOIN cp6_stock_posting_v1.legs l ON (l.tenant_id,l.terminal_owner,l.terminal_id,l.line_key,l.ordinal)
                    =(r.tenant_id,r.terminal_owner,r.terminal_id,r.line_key,r.ordinal)
                JOIN cp6_stock_posting_v1.executions e ON (e.tenant_id,e.terminal_owner,e.terminal_id)
                    =(r.tenant_id,r.terminal_owner,r.terminal_id)
                LEFT JOIN cp6_stock_posting_v1.pool_writes w ON (w.tenant_id,w.movement_id)=(l.tenant_id,l.movement_id)
                LEFT JOIN cp6_stock_return_v1.movement_sequences s ON (s.tenant_id,s.movement_id)=(l.tenant_id,l.movement_id)
                WHERE i.tenant_id={tenant} AND l.kind='LOCATION'
                  AND (i.origin_site={domain.SiteId} OR (l.terminal_owner='WMS-STOCK-01'
                    AND (l.terminal_owner,l.terminal_id)<>(i.terminal_owner,i.terminal_id)))
                  AND (convert_from(i.dimensions,'UTF8')::jsonb - ARRAY['siteId','lot','serialRef','handlingUnitRef'])
                    =({domainJson}::jsonb - 'siteId')
                  AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            ), originals AS MATERIALIZED (
                SELECT p.terminal_id,convert_from(p.original_intent,'UTF8')::jsonb AS doc
                FROM (SELECT DISTINCT terminal_id FROM physical WHERE terminal_owner='WMS-STOCK-01') t
                JOIN cp6_stock_posting_v1.results p ON p.tenant_id={tenant} AND p.owner='WMS-STOCK-01'
                  AND p.terminal_id=t.terminal_id
            ), lines AS MATERIALIZED (
                SELECT terminal_id,f->>'lineKey' AS line_key,f AS facts,
                  count(*) OVER (PARTITION BY terminal_id,f->>'lineKey') AS copies
                FROM originals CROSS JOIN LATERAL jsonb_array_elements(
                  CASE WHEN jsonb_typeof(doc->'lines')='array' THEN doc->'lines' END) f
            ), members AS (
                SELECT DISTINCT coalesce(p.recorded_pool,p.pool_id) AS pool_id,p.root_id,p.origin_site,p.dimensions,
                  p.dimension_digest,p.lot,p.account_digest,
                  p.leg->>'warehouse' AS warehouse,p.leg->>'location' AS location,
                  CASE WHEN p.terminal_owner<>'WMS-STOCK-01' THEN p.origin_site::text
                    WHEN f.copies=1 AND f.facts->'dimensions'=convert_from(p.dimensions,'UTF8')::jsonb
                      AND f.facts->>'lotCode'=p.lot AND f.facts->>'productCode'=p.product AND place.matches=1
                    THEN place.site END AS site,
                  (p.original_id=p.terminal_id AND (p.owner=p.terminal_owner OR
                      (p.owner='WMS_DISPOSITION' AND p.terminal_owner<>'WMS-STOCK-01'))
                    AND p.pool_id=p.recorded_pool AND p.leg->>'kind'='LOCATION'
                    AND p.leg->'delta'=to_jsonb(p.delta)) IS TRUE AS valid
                FROM physical p
                LEFT JOIN originals c ON p.write_kind='CORRECTION_APPLY' AND c.terminal_id=p.terminal_id
                LEFT JOIN physical prior ON p.write_kind='CORRECTION_APPLY' AND prior.terminal_owner='WMS-STOCK-01' AND prior.write_kind='POSTING'
                  AND prior.terminal_id::text=c.doc->'claimCorrection'->>'originalOperation'
                  AND prior.movement_id::text=c.doc->'claimCorrection'->>'originalMovement'
                  AND prior.pool_id=p.pool_id AND prior.root_id=p.root_id AND prior.ordinal=0 AND p.ordinal=1
                LEFT JOIN lines f ON p.terminal_owner='WMS-STOCK-01' AND (f.terminal_id,f.line_key)=
                  (CASE WHEN p.write_kind='POSTING' THEN p.terminal_id ELSE prior.terminal_id END,
                   CASE WHEN p.write_kind='POSTING' THEN p.line_key ELSE prior.line_key END)
                LEFT JOIN LATERAL (
                    SELECT count(*) AS matches,min(a->>'site') FILTER (WHERE jsonb_typeof(a->'original')='object'
                      AND a->'original' ?& ARRAY['owner','id','version','digest']) AS site
                    FROM jsonb_array_elements(CASE WHEN jsonb_typeof(f.facts->'places')='array' THEN f.facts->'places' END) a
                    WHERE a->>'warehouse'=p.leg->>'warehouse' AND a->>'location'=p.leg->>'location'
                ) place ON true
            )
            SELECT m.pool_id AS "Pool",m.root_id AS "Root",m.origin_site AS "Origin",m.dimensions AS "Dimensions",
              m.dimension_digest AS "Digest",m.lot AS "Lot",m.site AS "Site",m.warehouse AS "Warehouse",
              m.location AS "Location",m.account_digest AS "Account",m.valid AS "Valid",
              (SELECT max(sequence) FROM cp6_stock_return_v1.movement_sequences
               WHERE tenant_id={tenant} AND pool_id=m.pool_id) AS "Sequence"
            FROM members m ORDER BY m.pool_id,m.root_id LIMIT {StockSourceFactsV1.Limit+1}
            """).ToArrayAsync(ct);
        if(candidates.Length>StockSourceFactsV1.Limit) throw Error("STOCK_SOURCE_LIMIT",409);
        var links=new List<Member>();
        foreach(var link in candidates)
        {
            var origin=JsonSerializer.Deserialize<ReturnStockDimensionsV1>(link.Dimensions,RmaFormalStoreV1.Json)!;
            var known=Guid.TryParse(link.Site,out var site) && site!=Guid.Empty;
            var d=origin with {SiteId=domain.SiteId};
            // 站点与摘要任一指向本池即须核对。不能让错站变成空集，也不把对站的正常行纳入读权。
            var matches=link.Digest==StockPostingPoolWriterV1.DimensionKey(d);
            if(known && site!=domain.SiteId && !matches &&
                (link.Origin!=domain.SiteId || link.Digest==StockPostingPoolWriterV1.DimensionKey(origin with {SiteId=site})))
                continue;
            var valid=known && site==domain.SiteId && matches && link.Valid && link.Origin==origin.SiteId &&
                link.Lot==(d.Lot.LotCode??"") && Guid.TryParse(link.Warehouse,out var warehouse) &&
                Guid.TryParse(link.Location,out var location) &&
                link.Account==StockPostingLegsV1.Account(new("LOCATION",warehouse,location,null,0));
            if(link.Pool is not {} pool || link.Sequence is not >0) throw Conflict();
            links.Add(new(pool,link.Root,d,link.Warehouse,link.Location,link.Sequence.Value,valid));
        }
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
            var d=group.First().Dimensions;
            var sequence=group.First().Sequence;
            if (row.RowVersion is not {Length:>0} || group.Any(x=>!x.Valid || x.Sequence!=sequence ||
                !Guid.TryParse(x.Warehouse,out var warehouse) || warehouse!=row.Warehouse ||
                !Guid.TryParse(x.Location,out var location) || location!=row.Location ||
                StockReservationDomainV1.From(x.Dimensions)!=domain || x.Dimensions.Lot!=d.Lot) ||
                row.UnitCd!=domain.BaseUomRef.Id || row.OwnerType!=domain.Owner.Kind ||
                row.LotNo!=(d.Lot.LotCode??"")) throw Conflict();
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
