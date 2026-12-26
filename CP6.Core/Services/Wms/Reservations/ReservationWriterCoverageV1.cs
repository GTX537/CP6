using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

internal sealed record RsvAdditionalWriter(string Channel,string Producer,string Entry);
internal sealed record RsvWriterDirectory(Guid? Sandbox,RsvAdditionalWriter[] Extra);
internal sealed record RsvWriterProof(Guid ScopeId,Guid Root,Guid Tenant,Guid Environment,string Mode,Guid? Sandbox,
    ReturnStockScopeV1 Scope,Guid Domain,Guid[] Rows,FulfilmentRefV1 Control,FulfilmentRefV1 WriterFence,
    RsvAdditionalWriter[] Writers,string GateDigest);

internal static class ReservationWriterCoverageV1
{
    internal static string Action(string producer)=>producer switch
    {
        "IN"=>"rsv-channel-in","OUT"=>"rsv-channel-out","TRANSFER"=>"rsv-channel-transfer",
        "MAT"=>"rsv-channel-mat",Owner=>"rsv-roster-issue",_=>throw Error("ROSTER_INCOMPLETE",409)
    };
    private static readonly RsvAdditionalWriter[] Routes=[
        new("IN","IN","RECEIPT"),new("IN","IN","MOVE"),new("OUT","OUT","PICK"),new("OUT","OUT","SHIP"),
        new("TRANSFER","TRANSFER","MOVE"),new("TRANSFER","TRANSFER","TRANSIT_DISPATCH"),
        new("TRANSFER","TRANSFER","TRANSIT_RECEIVE"),new("MAT","MAT","CONSUME")];
    internal static RsvAdditionalWriter[] Writers(RsvWriterDirectory? directory)
    {
        if(directory?.Extra==null || directory.Extra.Any(x=>x==null || !Named(x.Channel,64) || x.Channel=="ROSTER" ||
            Routes.Any(r=>r.Channel==x.Channel) || !Routes.Any(r=>r.Producer==x.Producer && r.Entry==x.Entry)) ||
            directory.Extra.DistinctBy(x=>x.Channel).Count()!=directory.Extra.Length)
            throw Error("ROSTER_INCOMPLETE",409);
        return [..Routes.Concat(directory.Extra).OrderBy(x=>x.Channel,StringComparer.Ordinal).ThenBy(x=>x.Entry,StringComparer.Ordinal)];
    }

    // 运营图已封住出库头、明细及库存行。与旧入口完全相同的库位、批号和仓库回退，比较交给库存列原排序规则。
    private static IQueryable<Guid> Picks(CP6Context db,string? number,Guid[]? rows)=>
        from h in db.OutboundOrders.AsNoTracking()
        join d in db.OutboundOrderDetails.AsNoTracking() on h.OutboundNo equals d.OutboundNo
        join s in db.Stocks.AsNoTracking() on new {Warehouse=d.WarehouseCd??h.WarehouseCd,Location=d.LocationCd??"",
            d.ProductCd,Lot=d.LotNo??""} equals new {Warehouse=s.WarehouseCd,Location=s.LocationCd,s.ProductCd,Lot=s.LotNo}
        where !h.IsDeleted && !d.IsDeleted && !s.IsDeleted && (number==null || h.OutboundNo==number) &&
            (rows==null || rows.Contains(s.Id)) && (h.Status==OutboundOrderStatus.Allocated || h.Status==OutboundOrderStatus.Picking)
        select s.Id;

    internal static async Task RequireLegacyPicking(CP6Context db,OperationsAccessV1 actor,string number,CancellationToken ct)
    {
        var store=new ReservationRosterStoreV1(db);
        var rows=await Picks(db,number,null).Distinct().ToArrayAsync(ct);
        if(rows.Length==0)return;
        foreach(var scope in await store.IssuedScopes(rows,ct))
        {
            var heads=await store.Heads(scope,ct);
            if(heads.GetValueOrDefault("ROSTER") is not {Change.Revoke:false} signed ||
                !signed.Proof.Rows.Intersect(rows).Any())continue;
            if(await ReservationRosterV1.Active(actor,heads,signed,await store.Now(ct),ct))
                throw Error("该库存已由预留名册接管，请从新流程开始拣货。",409);
        }
    }

    private static async Task Hold(CP6Context db,CancellationToken ct)
    {
        // 与签发、保护和最终复核共享物理锁。保存点回滚后不相信内存锁标志。
        string[] names=["cp6_stock_move_v1.writer_bindings","cp6_wms_ctrl_v3.gates","cp6_scope_authorization_v1.environment"];
        if(!await db.Database.SqlQuery<bool>($"""
            SELECT NOT EXISTS(SELECT FROM unnest({names}) n WHERE NOT EXISTS(
              SELECT FROM pg_locks WHERE pid=pg_backend_pid() AND granted AND locktype='relation'
              AND relation=to_regclass(n) AND mode IN ('ShareLock','ShareRowExclusiveLock','ExclusiveLock','AccessExclusiveLock'))) AS "Value"
            """).SingleAsync(ct))
            await db.Database.ExecuteSqlRawAsync("""
                LOCK TABLE cp6_stock_move_v1.writer_bindings,cp6_wms_ctrl_v3.gates,cp6_scope_authorization_v1.environment IN SHARE MODE
                """,ct);
    }

    // 原生写门必须实际安装、完整启用并覆盖全部已提交位置。直接移动的独立库存账不能与此处重叠。
    private static async Task<string> Gates(CP6Context db,Guid environment,Guid[] rows,CancellationToken ct)
    {
        await Hold(db,ct);
        if(!await new FeatureGate(db,environment).Installed(ct) ||
            !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.environment WHERE singleton AND environment_id={environment})
             AND NOT EXISTS(SELECT FROM (VALUES
               ('stock_posting_quantity',29,'cp6_stock_posting_v1.check_pool_write()'),
               ('stock_posting_truncate',34,'cp6_stock_posting_v1.check_pool_write()'),
               ('stock_root_writer',31,'cp6_stock_move_v1.reject_legacy_writer()')) w(name,kind,fn)
               WHERE NOT EXISTS(SELECT FROM pg_trigger t WHERE t.tgrelid='public."T_Stock"'::regclass
                AND t.tgname=w.name AND t.tgtype=w.kind AND t.tgfoid=to_regprocedure(w.fn)
                AND t.tgenabled IN ('O','A') AND t.tgqual IS NULL AND t.tgnargs=0 AND t.tgattr=''::int2vector))
             AND NOT EXISTS(SELECT FROM public."T_Stock" s JOIN cp6_stock_move_v1.writer_bindings b
               ON b.tenant_id=s."TenantId" AND b.warehouse_code COLLATE public.cp6_ci_as_provider_v1=s."WarehouseCd"
               AND b.location_code COLLATE public.cp6_ci_as_provider_v1=s."LocationCd"
               AND b.product_code COLLATE public.cp6_ci_as_provider_v1=s."ProductCd"
               WHERE s."TenantId"={db.CurrentTenantId} AND s."Id"=ANY({rows}))
             AND NOT EXISTS(SELECT FROM unnest({rows}) r WHERE NOT EXISTS(
               SELECT FROM cp6_stock_posting_v1.pool_writes w JOIN cp6_stock_posting_v1.executions e
                 ON (e.tenant_id,e.terminal_owner,e.terminal_id)=(w.tenant_id,w.owner,w.original_id)
               WHERE w.tenant_id={db.CurrentTenantId} AND w.pool_id=r AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()))
             AS "Value"
            """).SingleAsync(ct))throw Error("ROSTER_WRITERS_UNPROVEN",409);
        var writers=await db.Database.SqlQueryRaw<string>("""
            SELECT concat(t.tgname,'/',t.tgenabled,'/',pg_get_triggerdef(t.oid),'/',p.xmin::text) AS "Value"
            FROM pg_trigger t JOIN pg_proc p ON p.oid=t.tgfoid
            WHERE t.tgrelid='public."T_Stock"'::regclass AND NOT t.tgisinternal ORDER BY t.tgname
            """).ToArrayAsync(ct);
        var heads=await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT ON (g.warehouse) g.head AS "Value" FROM cp6_wms_ctrl_v3.gates g
            JOIN public."T_Stock" s ON s."TenantId"=g.tenant_id AND s."WarehouseCd"=g.warehouse COLLATE public.cp6_ci_as_provider_v1
            WHERE g.tenant_id={db.CurrentTenantId} AND s."Id"=ANY({rows}) ORDER BY g.warehouse,g.sequence DESC
            """).ToArrayAsync(ct);
        return Hash("RSV-WRITERS-1",new {stockTriggers=writers,heads,mobileTables=FeatureGate.Writers,
            paths=new[]{"RSV","UNRSV","OUT","MOVE","ADJ","ALLOCATE","CANCEL","START_PICKING","BACKFLUSH",
                "RU01","RU02","PROTECT","POST","REPLAY","RECOVER","ALIAS","CLOSE","RELEASE"}});
    }

    private sealed record Birth(Guid Root,Guid Environment,string Mode,Guid? Sandbox);
    internal static async Task<RsvWriterProof> Capture(CP6Context db,OperationsAccessV1 actor,RsvRequest request,
        RsvEvidence source,bool issue,CancellationToken ct,StockCommittedCutV1? committed=null)
    {
        var directory=source.Directory;
        if(directory==null || (request.Mode=="DEMO"?directory.Sandbox.GetValueOrDefault()==Guid.Empty:
            request.Mode!="REAL" || directory.Sandbox!=null))throw Error("ROSTER_WRITERS_UNPROVEN",409);
        var writers=Writers(directory);
        var pool=await StockReservationPoolV1.Capture(db,actor,request.Source.Dimensions,ct,committed);
        var rows=pool.Members.Select(x=>x.RowId).Order().ToArray();
        if(rows.Length==0 || pool.Members.Any(m=>!request.Source.WarehouseIds.Contains(m.WarehouseId)))throw Hidden();
        var roots=pool.Members.SelectMany(m=>m.Roots).Distinct().ToArray();
        var births=await db.Database.SqlQuery<Birth>($"""
            SELECT i.root_id AS "Root",(o.body->>'environment')::uuid AS "Environment",o.body->>'mode' AS "Mode",
              (o.body->>'sandbox')::uuid AS "Sandbox" FROM cp6_stock_posting_v1.root_identities i
            JOIN cp6_stock_posting_v1.results p ON (p.tenant_id,p.owner,p.terminal_id)=(i.tenant_id,i.terminal_owner,i.terminal_id)
            CROSS JOIN LATERAL (SELECT convert_from(p.original_intent,'UTF8')::jsonb AS body) o
            WHERE i.tenant_id={db.CurrentTenantId} AND i.root_id=ANY({roots})
            """).ToArrayAsync(ct);
        if(roots.Length!=births.Length || births.Any(b=>b.Sandbox!=directory.Sandbox ||
            b.Environment!=request.Environment || b.Mode!=request.Mode))throw Error("ROSTER_WRITERS_UNPROVEN",409);
        var gates=await Gates(db,request.Environment,rows,ct);
        if(issue && await Picks(db,null,rows).AnyAsync(ct))throw Error("ROSTER_LEGACY_PICKING_OPEN",409);
        return new(ReservationRosterStoreV1.ScopeId(db.CurrentTenantId,request,directory.Sandbox),
            ReservationRosterStoreV1.Root(db.CurrentTenantId,request),db.CurrentTenantId,request.Environment,
            request.Mode,directory.Sandbox,request.Scope,pool.Version.PoolId,rows,source.Current,source.WriterFence,writers,gates);
    }
}
