using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.Replenish;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Wms.StockKernel.StockDirectMoveValuesV1;
using static CP6.Core.Services.Wms.StockKernel.StockProfileRegistryV1;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockProfileTerminals(Guid Snapshot,Guid TransferEvent,Guid StockReceipt,Guid Cut)
{
    internal static StockProfileTerminals Allocate()=>new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
}
internal sealed record StockProfileIntent(Guid Tenant, Guid Environment, Guid Actor, Guid Order, string Command,
    RepScopeV1 Scope, StockMoveInputV1 Input, StockLocationV1[] Locations, StockRootCurrentV1[] Roots,
    StockClaimBindingV1[] Claims, string ParentDigest,Guid CurrentSnapshot,Guid RegistrationId,string? Device,
    string? Occurrence,StockProfileTerminals Terminals);
internal sealed record StockTableStamp(string Name, long Members, string Digest);
internal sealed record StockProfileHead(string Id,long Revision);
internal sealed record StockTableBinding(string Name, long Oid, string Triggers, bool Expected);
internal sealed record StockWriterGrant(string Relation,string Column,long Holder,long Owner,string Privilege);
internal sealed record StockServer(string DatabaseName, long DatabaseOid, string Principal, string Login, string Endpoint, int Backend);
internal sealed record StockProfileCut(CP6Context Context, StockProfileIntent Intent, StockServer Server, StockRelation[] Tables,
    StockTableBinding[] Bindings, StockTableStamp[] Stamps, StockProfileHead[] CapacityHeads, string SourceDigest, string WriterDigest);

internal static partial class StockProfileSourceV1
{
    // 固定本地 SQL 条件，精确到原命令、原范围和两种唯一键。仅库存刷新会使用该环境完整根 / 份额集。
    internal static string Predicate(string relation)=>relation switch
    {
        "cp6_stock_move_v1.decisions"=>"(canonical=@canonical OR operation_id=@operation)",
        "cp6_stock_move_v1.events"=>"canonical=@canonical",
        "cp6_transfer_root_v1.requests" or "cp6_transfer_root_v1.source_ranges" or "cp6_transfer_root_v1.heads"=>"canonical=@canonical",
        "cp6_transfer_root_v1.events"=>"(canonical=@canonical OR id=@event)",
        "cp6_transfer_root_v1.devices"=>"device=@device AND performer_id=@actor",
        "cp6_transfer_root_v1.occurrences"=>"(canonical=@canonical OR (device=@device AND occurrence_key=@occurrence))",
        "cp6_replenish_v1.prepare_registrations" or "cp6_replenish_v1.order_heads"=>"order_id=@order",
        "cp6_replenish_v1.order_versions"=>"(order_id=@order OR snapshot_id=@snapshot)",
        "cp6_replenish_v1.observations" or "cp6_replenish_v1.current_observations"=>"scope_key=@scope",
        "cp6_replenish_v1.commands"=>"actor_id=@actor AND command_key=@command",
        "cp6_replenish_v1.documents"=>"id=ANY(@documents)",
        "cp6_replenish_v1.events"=>"id=@snapshot",
        _=>"true"
    };
    internal static object[] Parameters(StockProfileIntent i)=>
    [
        new NpgsqlParameter("tenant",i.Tenant),new NpgsqlParameter("environment",i.Environment),
        new NpgsqlParameter("canonical",i.Input.CanonicalKey),new NpgsqlParameter("operation",i.Input.OperationId),
        new NpgsqlParameter("event",i.Terminals.TransferEvent),new NpgsqlParameter("actor",i.Actor),
        new NpgsqlParameter("device",i.Device??""),new NpgsqlParameter("occurrence",i.Occurrence??""),
        new NpgsqlParameter("order",i.Order),new NpgsqlParameter("snapshot",i.Terminals.Snapshot),
        new NpgsqlParameter("scope",ReplenishPlanningValuesV1.Hash(i.Scope)),new NpgsqlParameter("command",i.Command),
        new NpgsqlParameter("documents",new[]{i.Order,i.CurrentSnapshot,i.RegistrationId,i.Terminals.Snapshot})
    ];
    internal static object TerminalIdentity(string relation,StockProfileIntent i)=>relation switch
    {
        "cp6_stock_move_v1.events"=>new {i.Input.CanonicalKey},
        "cp6_transfer_root_v1.events"=>new {i.Input.CanonicalKey,id=i.Terminals.TransferEvent},
        "cp6_replenish_v1.events"=>new {id=i.Terminals.Snapshot},
        "cp6_replenish_v1.commands"=>new {i.Actor,i.Command},
        "cp6_replenish_v1.order_versions"=>new {i.Order,i.Terminals.Snapshot},
        "cp6_replenish_v1.documents"=>new {ids=new[]{i.Order,i.CurrentSnapshot,i.RegistrationId,i.Terminals.Snapshot}.Distinct().Order().ToArray()},
        _=>throw Unproven()
    };
    internal static async Task VerifyLockedBindings(CP6Context db,StockProfileCut cut,CancellationToken ct)
    {
        // 关系门已封住目录变更。先拒绝未登记的触发器，再进入会更新认证门原行的取得阶段。
        var current=await ReadBindings(db,cut.Tables,ct);
        if(!current.SequenceEqual(cut.Bindings))throw Changed();
    }

    private static async Task<StockTableBinding[]> ReadBindings(CP6Context db,StockRelation[] tables,CancellationToken ct)
    {
        var names=tables.Select(t=>t.Name).ToArray();
        var immutable=tables.Where(t=>t.Immutable).Select(t=>t.Name).ToArray();
        var governed=tables.Where(t=>t.EnvironmentRows).Select(t=>t.Name).ToArray();
        var readOnly=tables.Where(t=>t.Mode==StockResourceMode.Shared).Select(t=>t.Name).ToArray();
        var fences=tables.Where(t=>t.Mode==StockResourceMode.Exclusive && !t.EnvironmentRows && t.Name!="public.\"T_Stock\"")
            .Select(t=>(t.Name,Definition:FenceTriggers(t.Name)??throw Unproven())).ToArray();
        var fenceNames=fences.Select(t=>t.Name).ToArray();
        var fenceDefinitions=fences.Select(t=>t.Definition).ToArray();
        // 原库存 V2 安装后会增加 AFTER INSERT 记账触发器。登记坐标先受原 BEFORE 写门保护。
        var bindings=await db.Database.SqlQuery<StockTableBinding>($"""
            WITH triggers AS (
              SELECT t.*, p.prosecdef, p.proconfig, p.proowner,
                encode(sha256(convert_to(regexp_replace(btrim(p.prosrc,E' \r\n\t'),'[[:space:]]+',' ','g'),'UTF8')),'hex') AS implementation,
                (t.tgenabled='A' OR t.tgenabled='O' AND current_setting('session_replication_role') IN ('origin','local'))
                  AND t.tgattr=''::int2vector AND t.tgqual IS NULL AND
                  (CASE WHEN t.tgname='warehouse_draft_use' THEN t.tgnargs=1 AND t.tgargs=convert_to('WarehouseCd','UTF8')||decode('00','hex')
                    ELSE t.tgnargs=0 AND t.tgargs=''::bytea END) AS effective
              FROM pg_trigger t JOIN pg_proc p ON p.oid=t.tgfoid WHERE NOT t.tgisinternal
            ), signatures AS (
              SELECT t.*,t.tgname::text || ':' || t.tgenabled::text || ':' || pg_get_triggerdef(t.oid) || ':' || t.implementation AS signature
              FROM triggers t
            )
            SELECT n AS "Name", to_regclass(n)::oid::bigint AS "Oid",
              coalesce(string_agg(t.signature,',' ORDER BY t.tgname::text COLLATE "C"),'') AS "Triggers",
              CASE WHEN n=ANY({governed}) THEN
                count(t.oid)=CASE WHEN n=ANY({immutable}) THEN 1 ELSE 0 END AND
                coalesce(bool_and(t.effective AND t.tgname='immutable' AND t.tgfoid=to_regprocedure('cp6_rma_formal_v1.immutable()')
                  AND t.tgtype=58 AND t.implementation='6201da9a9bb2695ceb4b481c7958d449b3558a5fa5e26ee899d59f2748a07927'),true)
              WHEN to_regclass(n)='public."T_Stock"'::regclass THEN
                count(t.oid) FILTER (WHERE t.tgname NOT IN ('stock_posting_quantity','stock_posting_truncate','cp6_stock_creation_note_insert_v2'))=4 AND
                count(t.oid) FILTER (WHERE t.tgname IN ('stock_posting_quantity','stock_posting_truncate'))=
                  CASE WHEN to_regnamespace('cp6_stock_posting_v1') IS NULL THEN 0 ELSE 2 END AND
                count(t.oid) FILTER (WHERE t.tgname='cp6_stock_creation_note_insert_v2')=
                  CASE WHEN to_regnamespace('cp6_stock_creation_writer_v2') IS NULL THEN 0 ELSE 1 END AND
                bool_and((t.effective AND (t.tgname<>'cp6_stock_creation_note_insert_v2' OR
                  (t.prosecdef AND t.proconfig IS NOT DISTINCT FROM ARRAY['search_path=pg_catalog, pg_temp']::text[]
                    AND pg_get_userbyid(t.proowner)='cp6_stock_creation_executor_v2' AND NOT t.tgdeferrable AND t.tgconstraint=0)) AND
                (t.tgname NOT IN ('stock_posting_quantity','stock_posting_truncate') OR
                   (t.prosecdef AND t.proconfig IS NOT DISTINCT FROM ARRAY['search_path=pg_catalog, pg_temp']::text[]
                    AND t.proowner=(SELECT nspowner FROM pg_namespace WHERE nspname='cp6_stock_posting_v1')
                    AND ((t.tgname='stock_posting_quantity' AND t.tgdeferrable AND t.tginitdeferred AND t.tgconstraint<>0) OR
                      (t.tgname='stock_posting_truncate' AND NOT t.tgdeferrable AND t.tgconstraint=0)))) AND
                (t.tgname::text,t.tgfoid,t.tgtype,t.implementation) IN (
                 ('stock_posting_quantity',to_regprocedure('cp6_stock_posting_v1.check_pool_write()'),29,'31a41790a88522829254e980a2d86925701141c3a19fec949b2176978f93b479'),
                 ('stock_posting_truncate',to_regprocedure('cp6_stock_posting_v1.check_pool_write()'),34,'31a41790a88522829254e980a2d86925701141c3a19fec949b2176978f93b479'),
                 ('cp6_stock_creation_note_insert_v2',to_regprocedure('cp6_stock_creation_writer_v2.note_insert()'),5,'1dae646add88895577bcb68d55c36eb3a47ea6f914798c6bae1798c72664c8db'),
                 ('stock_root_writer',to_regprocedure('cp6_stock_move_v1.reject_legacy_writer()'),31,'4955ec054b69ac5aa6463df0dfdbb49a4cdaef637a3702e0aaaa76dce3b2a77b'),
                 ('stock_ordinary_authority_v1',to_regprocedure('cp6_stock_ordinary_authority_v1.before_write()'),22,'cd3064b1454b57456fd0242ea439bb55a14314b3370ce950baaf100d5fbab8d8'),
                 ('cp6_rowversion_v1',to_regprocedure('cp6_storage_core.set_rowversion_v1()'),23,'c6ba0e8a90a8804307da82bc71a81518ace35cf33148d6be6fc8a88843f4bd36'),
                 ('warehouse_draft_use',to_regprocedure('cp6_warehouse_draft_v1.use_guard()'),23,'18aacd2c6a9bbd1f64df78e1d4b4fd40c81e1487915dcedd011d0236ecf9fe6f'))) IS TRUE)
              WHEN n=ANY({readOnly}) THEN true
              ELSE (coalesce(string_agg(t.signature,',' ORDER BY t.tgname::text COLLATE "C"),'') COLLATE "C" =
                (SELECT signature FROM unnest({fenceNames},{fenceDefinitions}) AS registered(name,signature) WHERE name=n)) IS TRUE
              END AS "Expected"
            FROM unnest({names}) n LEFT JOIN signatures t ON t.tgrelid=to_regclass(n)
            GROUP BY n ORDER BY n COLLATE "C"
            """).ToArrayAsync(ct);
        if (bindings.Length!=tables.Length || bindings.Any(b=>!b.Expected) || bindings.Select(b=>b.Oid).Distinct().Count()!=bindings.Length)
            throw Unproven();
        return bindings;
    }

    internal static async Task<StockProfileCut> Capture(CP6Context db, StockProfileIntent intent, CancellationToken ct)
    {
        if (intent.Tenant == Guid.Empty || intent.Tenant != db.CurrentTenantId || intent.Environment == Guid.Empty)
            throw NativeRequired();
        RequireAdapter(intent.Input, intent.Roots.Select(x => x.Root));
        var server = await db.Database.SqlQueryRaw<StockServer>("""
            SELECT current_database()::text AS "DatabaseName", d.oid::bigint AS "DatabaseOid",
              current_user::text AS "Principal", session_user::text AS "Login",
              coalesce(inet_server_addr()::text,'local') || '/' || coalesce(inet_server_port()::text,'socket') AS "Endpoint",
              pg_backend_pid() AS "Backend"
            FROM pg_database d WHERE datname=current_database()
            """).SingleAsync(ct);
        var (business, masters) = OperationsOwnerV1.GraphTableNames(db, OperationsOwnerV1.Replenish, true);
        // 外层沿用同一个 Owner 的旧写门，保留该门对原生和裸 SQL 库存写者的覆盖。
        var tables = business.Select((s,i) => new StockRelation(s, StockResourceStage.Catalogue, -1000+i, StockResourceMode.Exclusive, false))
            .Concat(masters.Select((s,i) => new StockRelation(s, StockResourceStage.Catalogue, -500+i, StockResourceMode.Shared, false)))
            .Prepend(new StockRelation(StockProfileExecutorV1.Auth,StockResourceStage.Catalogue,-10000,StockResourceMode.Exclusive,false))
            .Concat(Relations).ToArray();
        var governed=Relations.Where(t=>t.EnvironmentRows).Select(t=>t.Name).ToArray();
        var bindings=await ReadBindings(db,tables,ct);
        var schema=await db.Database.SqlQueryRaw<string>(StockProfileRegistryV1.StorageDefinitions,
            new NpgsqlParameter("governed",governed)).SingleAsync(ct);
        if(schema!=StockProfileRegistryV1.ExpectedStorage)throw Unproven();
        var grants=await db.Database.SqlQuery<StockWriterGrant>($"""
            SELECT name AS "Relation",g.col AS "Column",a.grantee::bigint AS "Holder",c.relowner::bigint AS "Owner",
              a.privilege_type AS "Privilege" FROM unnest({governed}) name JOIN pg_class c ON c.oid=to_regclass(name)
              CROSS JOIN LATERAL (
                SELECT ''::text AS col,coalesce(c.relacl,acldefault('r',c.relowner)) AS acl
                UNION ALL SELECT attname::text,attacl FROM pg_attribute WHERE attrelid=c.oid AND attnum>0 AND NOT attisdropped AND attacl IS NOT NULL
              ) g CROSS JOIN LATERAL aclexplode(g.acl) a
            WHERE a.privilege_type IN ('INSERT','UPDATE','DELETE','TRUNCATE','TRIGGER','MAINTAIN')
            ORDER BY name COLLATE "C",g.col COLLATE "C",a.grantee,a.privilege_type COLLATE "C"
            """).ToArrayAsync(ct);
        if(grants.Any(g=>g.Holder!=g.Owner))throw Unproven();
        var capacities=intent.Locations.SelectMany(l=>l.CapacityDomainRefs).Select(Key).Distinct().ToArray();
        var heads=await db.Database.SqlQuery<StockProfileHead>($"""
            SELECT id AS "Id",revision AS "Revision" FROM cp6_stock_move_v1.capacities WHERE tenant_id={intent.Tenant}
              AND environment_id={intent.Environment} AND id=ANY({capacities}) ORDER BY id COLLATE "C"
            """).ToArrayAsync(ct);
        if(heads.Length!=capacities.Length)throw Unproven();
        // RefreshStock 使用本环境完整库存快照，故其根、份额和观察目录的空集也在保护范围。
        // 只用固定注册表拼接标识符；业务值全走参数，每个数据行在 PG 中先摘要再聚合。
        var queries = Relations.Where(t=>t.EnvironmentRows).Select(t=>
            $"""
            SELECT '{t.Name}'::text AS "Name", count(*)::bigint AS "Members",
              encode(sha256(convert_to(coalesce(string_agg(h,'' ORDER BY h COLLATE "C"),''),'UTF8')),'hex') AS "Digest"
            FROM (SELECT encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex') h
              FROM {t.Name} r WHERE r.tenant_id=@tenant AND r.environment_id=@environment AND {Predicate(t.Name)}) rows
            """);
        var stamps = await db.Database.SqlQueryRaw<StockTableStamp>(string.Join(" UNION ALL ", queries),
            Parameters(intent)).ToArrayAsync(ct);
        var ids=intent.Locations.Select(l=>l.NativeLocationId).Distinct().ToArray();
        var warehouses=intent.Locations.Select(l=>l.WarehouseCode).Distinct().ToArray();
        var nativeLocations=await db.Locations.AsNoTracking().Where(l=>ids.Contains(l.Id)).OrderBy(l=>l.Id)
            .Select(l=>new{l.Id,l.WarehouseCd,l.LocationCd,l.AreaCd,l.IsDeleted,l.IsBlocked,l.IsInitializationQuarantined,l.RowVersion}).ToArrayAsync(ct);
        var nativeWarehouses=await db.Warehouses.AsNoTracking().Where(w=>warehouses.Contains(w.WarehouseCd)).OrderBy(w=>w.Id)
            .Select(w=>new{w.Id,w.WarehouseCd,w.IsDeleted,w.RowVersion}).ToArrayAsync(ct);
        var scope=await db.Database.SqlQuery<string>($"""
            SELECT coalesce((SELECT to_jsonb(f)::text FROM cp6_scope_authorization_v1.fences f
              WHERE tenant_id={intent.Tenant} AND environment_id={intent.Environment} AND logical_domain='WF_AUTH'),'null')
              || '/' || coalesce((SELECT environment_id::text FROM cp6_scope_authorization_v1.environment WHERE singleton),'null') AS "Value"
            """).SingleAsync(ct);
        var writer = StockPlanContractV1.Digest("STOCK-WRITER-REGISTRY/1", new { StockProfileRegistryV1.Version, schema, grants, bindings, tables, Writers, Unmanaged });
        var source = StockPlanContractV1.Digest("STOCK-SOURCE-CLOSURE/1", new
        {
            intent,heads,nativeLocations,nativeWarehouses,scope,stamps=stamps.OrderBy(s=>s.Name,StringComparer.Ordinal).ToArray()
        });
        return new(db,intent,server,tables,bindings,stamps,heads,source,writer);
    }
}
