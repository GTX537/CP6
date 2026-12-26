using System.Globalization;
using System.Text;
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
        string? Product,string? Warehouse,string? Location,string Account,bool Valid,
        string Owner,Guid Terminal,string Line,int Ordinal,decimal Start,string? SourceLine,byte[]? Intent);
    private sealed record Member(Guid Pool,Guid Root,ReturnStockDimensionsV1 Dimensions,Guid Warehouse,
        Guid Location,bool Valid);
    private sealed record PoolSequence(Guid Pool,long Sequence);
    private sealed record OtherRow(Guid? Pool,string? Digest,string? Lot,Guid Root,Guid Movement,decimal Start,bool Consistent);
    private sealed record Selection(Guid[] Full,Guid[] Roots,Guid[] Movements,decimal[] Starts);
    private static Exception Conflict() => Error("STOCK_POOL_DIMENSION_CONFLICT",409);
    private static Exception Stale() => Error("STOCK_POOL_VERSION_CONFLICT",409);

    // 一页内每次执行只取一次原件。重复行键保留歧义标记，不允许后行覆盖前行。
    private sealed class Original : IDisposable
    {
        private readonly Dictionary<string,JsonElement> lines=new(StringComparer.Ordinal);
        private readonly HashSet<(string Actual,string Expected)> codes=[];
        private readonly HashSet<(string Actual,string Expected)> documents=[];
        private JsonDocument? document;

        internal void Load(byte[]? intent)
        {
            document?.Dispose();
            lines.Clear();
            if(intent==null)return;
            document=JsonDocument.Parse(intent);
            if(document.RootElement.ValueKind!=JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("lines",out var items) || items.ValueKind!=JsonValueKind.Array)
                return;
            foreach(var line in items.EnumerateArray())
                if(Text(line,"lineKey") is {} key && !lines.TryAdd(key,line))lines[key]=default;
        }

        private static string? Text(JsonElement value,string key) =>
            value.ValueKind==JsonValueKind.Object && value.TryGetProperty(key,out var property) &&
            property.ValueKind==JsonValueKind.String ? property.GetString() : null;

        internal Guid? Site(Link link,string dimensions)
        {
            if(link.SourceLine==null || !lines.TryGetValue(link.SourceLine,out var line) ||
                line.ValueKind!=JsonValueKind.Object || !line.TryGetProperty("dimensions",out var d) ||
                Text(line,"lotCode") is not {} lot || link.Lot==null ||
                Text(line,"productCode") is not {} product || link.Product==null ||
                link.Warehouse==null || link.Location==null || !line.TryGetProperty("places",out var places) ||
                places.ValueKind!=JsonValueKind.Array)return null;
            // 逐字相同必然等值。拼写或编码不同，留到本页读完后由原列排序规则和 jsonb 判等。
            if(product!=link.Product)codes.Add((product,link.Product));
            if(lot!=link.Lot)codes.Add((lot,link.Lot));
            var json=d.GetRawText();
            if(json!=dimensions)documents.Add((json,dimensions));
            Guid? site=null;
            foreach(var place in places.EnumerateArray())
            {
                if(Text(place,"warehouse")!=link.Warehouse || Text(place,"location")!=link.Location)continue;
                if(site!=null || !Guid.TryParse(Text(place,"site"),out var id) || id==Guid.Empty ||
                    !place.TryGetProperty("original",out var proof) || proof.ValueKind!=JsonValueKind.Object ||
                    !proof.TryGetProperty("owner",out _) || !proof.TryGetProperty("id",out _) ||
                    !proof.TryGetProperty("version",out _) || !proof.TryGetProperty("digest",out _))return null;
                site=id;
            }
            return site;
        }

        internal async Task<bool> CheckPage(CP6Context db,CancellationToken ct)
        {
            if(codes.Count==0 && documents.Count==0)return true;
            var valid=await db.Database.SqlQuery<bool>($"""
                SELECT NOT EXISTS (
                    SELECT FROM unnest({codes.Select(x=>x.Actual).ToArray()},{codes.Select(x=>x.Expected).ToArray()}) c(a,b)
                    WHERE a COLLATE public.cp6_ci_as_provider_v1 <> b
                ) AND NOT EXISTS (
                    SELECT FROM unnest({documents.Select(x=>x.Actual).ToArray()},{documents.Select(x=>x.Expected).ToArray()}) d(a,b)
                    WHERE a::jsonb <> b::jsonb
                ) AS "Value"
                """).SingleAsync(ct);
            codes.Clear();
            documents.Clear();
            return valid;
        }

        public void Dispose()=>document?.Dispose();
    }

    // 别站根排除出生腿后按实物行归并。根、流水和段首一起选，只读一段，避免同腿多段跨页重复取原件。
    private const int OtherPageSize=4096;
    private static Task<OtherRow[]> OtherRows(CP6Context db,Guid tenant,Guid site,string domainJson,string snapshot,
        Guid? after,CancellationToken ct) =>
        db.Database.SqlQuery<OtherRow>($"""
            WITH grouped AS (
                SELECT w.pool_id,min(w.dimension_digest) AS digest,max(w.dimension_digest) AS last_digest,
                    min(ARRAY[i.root_id::text,l.movement_id::text,r.range_from::text] COLLATE "C") AS sample,
                    min(i.lot) AS lot,max(i.lot) AS last_lot
                FROM (
                    SELECT i.root_id,i.terminal_owner,i.terminal_id,(f.d->'lot')::text AS lot
                    FROM cp6_stock_posting_v1.root_identities i
                    CROSS JOIN LATERAL (SELECT convert_from(i.dimensions,'UTF8')::jsonb AS d OFFSET 0) f
                    WHERE i.tenant_id={tenant} AND i.origin_site<>{site}
                      AND f.d - ARRAY['siteId','lot','serialRef','handlingUnitRef']=({domainJson}::jsonb - 'siteId')
                ) i
                JOIN cp6_stock_posting_v1.root_legs r ON r.tenant_id={tenant} AND r.root_id=i.root_id
                  AND r.terminal_owner='WMS-STOCK-01' AND (r.terminal_owner,r.terminal_id)<>(i.terminal_owner,i.terminal_id)
                CROSS JOIN LATERAL (
                    SELECT l.movement_id FROM cp6_stock_posting_v1.legs l
                    WHERE (l.tenant_id,l.terminal_owner,l.terminal_id,l.line_key,l.ordinal)
                        =(r.tenant_id,r.terminal_owner,r.terminal_id,r.line_key,r.ordinal)
                      AND l.kind='LOCATION' OFFSET 0
                ) l
                JOIN cp6_stock_posting_v1.executions e ON (e.tenant_id,e.terminal_owner,e.terminal_id)
                    =(r.tenant_id,r.terminal_owner,r.terminal_id)
                LEFT JOIN cp6_stock_posting_v1.pool_writes w ON (w.tenant_id,w.movement_id)=({tenant},l.movement_id)
                WHERE e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
                  AND ({after==null} OR w.pool_id>{after.GetValueOrDefault()})
                GROUP BY w.pool_id ORDER BY w.pool_id NULLS FIRST LIMIT {OtherPageSize}
            )
            SELECT pool_id AS "Pool",digest AS "Digest",lot AS "Lot",
                sample[1]::uuid AS "Root",sample[2]::uuid AS "Movement",sample[3]::numeric AS "Start",
                (digest=last_digest AND lot=last_lot) IS TRUE AS "Consistent"
            FROM grouped ORDER BY pool_id NULLS FIRST
            """).ToArrayAsync(ct);

    // 沿根腿主键在同一提交切点续读。页边界可切开同一执行，下一页首腿会重新带上原件。
    private const int PageSize=8192;
    private static IAsyncEnumerable<Link> Page(CP6Context db,Guid tenant,Guid site,string domainJson,string snapshot,
        Selection? other,Link? after)
    {
        var full=other?.Full??[];
        var roots=other?.Roots??[];
        var movements=other?.Movements??[];
        var starts=other?.Starts??[];
        // 只有数量冲销匹配原发出腿。同一腿可有多段，按根验证存在性，不把段数当作腿数。
        return db.Database.SqlQuery<Link>($"""
            WITH physical AS MATERIALIZED (
                SELECT i.root_id,i.origin_site,i.dimensions,r.account_digest,r.terminal_owner,r.terminal_id,r.line_key,
                  r.ordinal,r.range_from,l.delta,convert_from(l.body,'UTF8')::jsonb->'leg' AS leg,
                  e.write_kind,w.pool_id,w.dimension_digest,w.lot,w.product,w.owner,w.original_id,
                  s.pool_id AS recorded_pool
                FROM cp6_stock_posting_v1.root_identities i
                JOIN cp6_stock_posting_v1.root_legs r USING(tenant_id,root_id)
                CROSS JOIN LATERAL (
                    SELECT l.tenant_id,l.movement_id,l.delta,l.body FROM cp6_stock_posting_v1.legs l
                    WHERE (l.tenant_id,l.terminal_owner,l.terminal_id,l.line_key,l.ordinal)
                        =(r.tenant_id,r.terminal_owner,r.terminal_id,r.line_key,r.ordinal)
                      AND l.kind='LOCATION' OFFSET 0
                ) l
                JOIN cp6_stock_posting_v1.executions e ON (e.tenant_id,e.terminal_owner,e.terminal_id)
                    =(r.tenant_id,r.terminal_owner,r.terminal_id)
                LEFT JOIN cp6_stock_posting_v1.pool_writes w ON (w.tenant_id,w.movement_id)=(l.tenant_id,l.movement_id)
                LEFT JOIN cp6_stock_return_v1.movement_sequences s ON (s.tenant_id,s.movement_id)=(l.tenant_id,l.movement_id)
                WHERE i.tenant_id={tenant}
                  AND (({other==null} AND i.origin_site={site}) OR
                    ({other!=null} AND i.origin_site<>{site} AND r.terminal_owner='WMS-STOCK-01'
                    AND (r.terminal_owner,r.terminal_id)<>(i.terminal_owner,i.terminal_id)
                    AND ({full.Length>0} OR i.root_id=ANY({roots}))
                    AND (w.pool_id=ANY({full}) OR (i.root_id,l.movement_id,r.range_from) IN
                        (SELECT * FROM unnest({roots},{movements},{starts})))))
                  AND (convert_from(i.dimensions,'UTF8')::jsonb - ARRAY['siteId','lot','serialRef','handlingUnitRef'])
                    =({domainJson}::jsonb - 'siteId')
                  AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
                  AND (r.terminal_owner,r.terminal_id,r.line_key,r.ordinal,r.root_id,r.range_from)>
                      ({after?.Owner??""},{after?.Terminal??Guid.Empty},{after?.Line??""},{after?.Ordinal??-1},
                       {after?.Root??Guid.Empty},{after?.Start??-1m})
                ORDER BY r.terminal_owner,r.terminal_id,r.line_key,r.ordinal,r.root_id,r.range_from
                LIMIT {PageSize}
            ), sources AS (
                SELECT p.*,p.terminal_id AS source_id,
                    CASE WHEN p.write_kind='POSTING' THEN p.line_key END AS source_line
                FROM physical p WHERE p.terminal_owner<>'WMS-STOCK-01' OR p.write_kind<>'CORRECTION_APPLY'
                UNION ALL
                SELECT p.*,prior.terminal_id,prior.line_key
                FROM physical p
                LEFT JOIN LATERAL (
                    SELECT (array_agg(l.terminal_id))[1] AS terminal_id,min(l.line_key) AS line_key
                    FROM cp6_stock_posting_v1.results c
                    CROSS JOIN LATERAL (
                        SELECT convert_from(c.original_intent,'UTF8')::jsonb->'claimCorrection' AS claim
                    ) f
                    JOIN cp6_stock_posting_v1.legs l ON l.tenant_id=c.tenant_id AND l.terminal_owner=c.owner
                      AND l.terminal_id=CASE WHEN pg_input_is_valid(f.claim->>'originalOperation','uuid')
                          THEN (f.claim->>'originalOperation')::uuid END
                      AND l.movement_id=CASE WHEN pg_input_is_valid(f.claim->>'originalMovement','uuid')
                          THEN (f.claim->>'originalMovement')::uuid END
                    JOIN cp6_stock_posting_v1.executions e ON (e.tenant_id,e.terminal_owner,e.terminal_id)
                        =(l.tenant_id,l.terminal_owner,l.terminal_id)
                    JOIN cp6_stock_posting_v1.pool_writes w ON (w.tenant_id,w.movement_id)=(l.tenant_id,l.movement_id)
                    WHERE c.tenant_id={tenant} AND c.owner=p.terminal_owner AND c.terminal_id=p.terminal_id
                      AND p.ordinal=1 AND l.ordinal=0 AND l.kind='LOCATION' AND w.pool_id=p.pool_id
                      AND e.write_kind='POSTING' AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                      AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
                      AND EXISTS (SELECT FROM cp6_stock_posting_v1.root_legs r
                          WHERE (r.tenant_id,r.terminal_owner,r.terminal_id,r.line_key,r.ordinal,r.root_id)
                              =(l.tenant_id,l.terminal_owner,l.terminal_id,l.line_key,l.ordinal,p.root_id))
                    HAVING count(*)=1
                ) prior ON true
                WHERE p.terminal_owner='WMS-STOCK-01' AND p.write_kind='CORRECTION_APPLY'
            )
            SELECT coalesce(p.recorded_pool,p.pool_id) AS "Pool",p.root_id AS "Root",p.origin_site AS "Origin",
              p.dimensions AS "Dimensions",p.dimension_digest AS "Digest",p.lot AS "Lot",p.product AS "Product",
              p.leg->>'warehouse' AS "Warehouse",p.leg->>'location' AS "Location",p.account_digest AS "Account",
              (p.original_id=p.terminal_id AND (p.owner=p.terminal_owner OR
                (p.owner='WMS_DISPOSITION' AND p.terminal_owner<>'WMS-STOCK-01'))
                AND p.pool_id=p.recorded_pool AND p.leg->>'kind'='LOCATION'
                AND p.leg->'delta'=to_jsonb(p.delta)) IS TRUE AS "Valid",
              p.terminal_owner AS "Owner",p.terminal_id AS "Terminal",p.line_key AS "Line",
              p.ordinal AS "Ordinal",p.range_from AS "Start",p.source_line AS "SourceLine",
              CASE WHEN p.terminal_owner='WMS-STOCK-01' AND row_number() OVER (
                PARTITION BY p.terminal_owner,p.terminal_id ORDER BY p.line_key,p.ordinal,p.root_id,p.range_from)=1
                THEN (SELECT original_intent FROM cp6_stock_posting_v1.results
                      WHERE tenant_id={tenant} AND owner=p.terminal_owner AND terminal_id=p.source_id) END AS "Intent"
            FROM sources p ORDER BY p.terminal_owner,p.terminal_id,p.line_key,p.ordinal,p.root_id,p.range_from
            """).AsAsyncEnumerable();
    }

    private static async Task<bool> ReadLinks(CP6Context db,StockReservationDomainV1 domain,string domainJson,string snapshot,
        Selection? selection,HashSet<Guid> pending,Dictionary<(Guid Pool,Guid Root),Member> membersByRoot,
        Dictionary<(Guid Warehouse,Guid Location),string> accounts,CancellationToken ct)
    {
        var validOriginals=true;
        using var original=new Original();
        Link? after=null;
        byte[]? lastDimensions=null;
        string encoded="";
        ReturnStockDimensionsV1 dimensions=null!;
        Guid origin=default;
        string digest="";
        while(true)
        {
            var count=0;
            Guid? terminal=null;
            await foreach(var link in Page(db,db.CurrentTenantId,domain.SiteId,domainJson,snapshot,selection,after).WithCancellation(ct))
            {
                count++;
                after=link;
                if(lastDimensions==null || !lastDimensions.AsSpan().SequenceEqual(link.Dimensions))
                {
                    lastDimensions=link.Dimensions;
                    encoded=Encoding.UTF8.GetString(link.Dimensions);
                    var birth=JsonSerializer.Deserialize<ReturnStockDimensionsV1>(link.Dimensions,RmaFormalStoreV1.Json)!;
                    origin=birth.SiteId;
                    dimensions=birth with {SiteId=domain.SiteId};
                    digest=StockPostingPoolWriterV1.DimensionKey(dimensions);
                }
                Guid? site=link.Origin;
                if(link.Owner=="WMS-STOCK-01")
                {
                    if(terminal!=link.Terminal || link.Intent!=null)original.Load(link.Intent);
                    terminal=link.Terminal;
                    site=original.Site(link,encoded);
                }
                var matches=link.Digest==digest;
                if(link.Pool is not {} pool)throw Conflict();
                pending.Remove(pool);
                if(!matches && site is {} other && other!=domain.SiteId &&
                    link.Digest==StockPostingPoolWriterV1.DimensionKey(dimensions with {SiteId=other}))continue;
                if(selection!=null && !matches)throw Conflict();
                var warehouseKnown=Guid.TryParse(link.Warehouse,out var warehouse);
                var locationKnown=Guid.TryParse(link.Location,out var location);
                if(!accounts.TryGetValue((warehouse,location),out var account))
                    accounts[(warehouse,location)]=account=StockPostingLegsV1.Account(new("LOCATION",warehouse,location,null,0));
                var valid=site==domain.SiteId && matches && link.Valid &&
                    link.Origin==origin && link.Lot==(dimensions.Lot.LotCode??"") &&
                    warehouseKnown && locationKnown && link.Account==account;
                var member=new Member(pool,link.Root,dimensions,warehouse,location,valid);
                var key=(pool,link.Root);
                if(membersByRoot.TryGetValue(key,out var prior) && prior!=member)
                    member=member with {Valid=false};
                membersByRoot[key]=member;
                if(membersByRoot.Count>StockSourceFactsV1.Limit)throw Error("STOCK_SOURCE_LIMIT",409);
            }
            validOriginals &= await original.CheckPage(db,ct);
            if(count<PageSize)break;
        }
        if(pending.Count!=0)throw Conflict();
        return validOriginals;
    }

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
        var membersByRoot=new Dictionary<(Guid Pool,Guid Root),Member>();
        var accounts=new Dictionary<(Guid Warehouse,Guid Location),string>();
        var validOriginals=await ReadLinks(db,domain,domainJson,snapshot,null,[],membersByRoot,accounts,ct);
        var local=membersByRoot.Keys.Select(k=>k.Pool).ToHashSet();
        // 先读本站出生的全部腿。别站按实物行续读，摘要指向本站则仍逐腿读，否则只核一份地点原件。
        Guid? after=null;
        while(true)
        {
            var batch=await OtherRows(db,tenant,domain.SiteId,domainJson,snapshot,after,ct);
            if(batch.Length==0)break;
            var pending=new HashSet<Guid>();
            var full=new List<Guid>();
            var samples=new List<OtherRow>();
            foreach(var item in batch)
            {
                if(!item.Consistent || item.Pool is not {} pool || item.Lot==null || !pending.Add(pool))throw Conflict();
                var lot=JsonSerializer.Deserialize<ReturnStockLotV1>(item.Lot,RmaFormalStoreV1.Json)??throw Conflict();
                var target=new ReturnStockDimensionsV1(domain.SiteId,domain.ProductRef,domain.TechnicalIdentity,
                    domain.Owner,domain.OriginPurposeRef,domain.BaseUomRef,domain.PrecisionPolicyRef,lot,null,null);
                if(item.Digest==StockPostingPoolWriterV1.DimensionKey(target))full.Add(pool);
                else if(local.Contains(pool))throw Conflict();
                else samples.Add(item);
            }
            var selection=new Selection(full.ToArray(),samples.Select(x=>x.Root).ToArray(),
                samples.Select(x=>x.Movement).ToArray(),samples.Select(x=>x.Start).ToArray());
            validOriginals &= await ReadLinks(db,domain,domainJson,snapshot,selection,pending,membersByRoot,accounts,ct);
            if(batch.Length<OtherPageSize)break;
            after=batch[^1].Pool;
        }
        var links=membersByRoot.Values;
        var ids=links.Select(l=>l.Pool).Distinct().ToArray();
        // 只对本池的实物行一次归并版本。历史重复经过同一行，不应按每条腿重查最大流水。
        var sequences=await db.Database.SqlQuery<PoolSequence>($"""
            SELECT pool_id AS "Pool",max(sequence) AS "Sequence"
            FROM cp6_stock_return_v1.movement_sequences
            WHERE tenant_id={tenant} AND pool_id=ANY({ids}) GROUP BY pool_id
            """).ToDictionaryAsync(x=>x.Pool,x=>x.Sequence,ct);
        if(sequences.Count!=ids.Length || sequences.Values.Any(x=>x<1))throw Conflict();
        var rows=await (from s in reader.InventoryStocks() where ids.Contains(s.Id)
            join w in db.Warehouses.AsNoTracking() on s.WarehouseCd equals w.WarehouseCd
            join l in reader.TransferLocations() on new {s.WarehouseCd,s.LocationCd} equals new {l.WarehouseCd,l.LocationCd}
            where !w.IsDeleted && !l.IsDeleted
            select new {s.Id,s.LotNo,s.UnitCd,s.OwnerType,s.RowVersion,Warehouse=w.Id,Location=l.Id,
                Blocked=s.RecallFlag || l.IsBlocked}).ToArrayAsync(ct);
        if (rows.Length!=ids.Length || !rows.Select(r=>r.Id).ToHashSet().SetEquals(ids))
            throw StockBirthDisclosureV1.Hidden();
        if(!validOriginals)throw Conflict();
        var byId=rows.ToDictionary(r=>r.Id);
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
            var row=byId[group.Key];
            var d=group.First().Dimensions;
            var sequence=sequences[group.Key];
            if (row.RowVersion is not {Length:>0} || group.Any(x=>!x.Valid ||
                x.Warehouse!=row.Warehouse ||
                x.Location!=row.Location ||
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
