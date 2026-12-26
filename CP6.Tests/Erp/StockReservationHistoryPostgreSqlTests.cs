using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 只重定向读池语句。扩量和异常原件均留在当前测试连接的临时关系。
    private sealed class HistoryProbe : DbCommandInterceptor
    {
        internal static readonly string[] Tables=["root_identities","root_legs","legs","pool_writes","executions","results","movement_sequences"];
        internal static string Table(string name)=>(name=="movement_sequences"?"cp6_stock_return_v1.":"cp6_stock_posting_v1.")+name;
        internal bool Scale;
        internal Action<JsonElement>? Plan;
        internal int OriginalReads;
        internal long RootLegReads;
        internal long ExecutionLoops;
        internal long ExecutionReads;
        internal long JoinDiscards;
        internal int RootPlans;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand cmd,
            CommandEventData data,InterceptionResult<DbDataReader> result,CancellationToken ct=default)
        {
            if(!Tables.Any(name=>cmd.CommandText.Contains(Table(name))))return result;
            if(Scale)
                foreach(var name in Tables)cmd.CommandText=cmd.CommandText.Replace(Table(name),"pg_temp.vc_"+name);
            if(Plan==null)return result;
            await using var explain=new NpgsqlCommand("EXPLAIN (ANALYZE,BUFFERS,FORMAT JSON,TIMING OFF) "+cmd.CommandText,
                (NpgsqlConnection)cmd.Connection!,(NpgsqlTransaction?)cmd.Transaction);
            foreach(NpgsqlParameter p in cmd.Parameters)
                explain.Parameters.Add(new NpgsqlParameter(p.ParameterName,p.NpgsqlDbType){Value=p.Value});
            using var doc=JsonDocument.Parse((string)(await explain.ExecuteScalarAsync(ct))!);
            CountReads(doc.RootElement[0].GetProperty("Plan"));
            Plan(doc.RootElement[0]);
            return result;
        }

        // 一次 Capture 可能发出多条语句，累计所有页、分支和空尾页的实际工作量。
        private void CountReads(JsonElement node)
        {
            var loops=node.GetProperty("Actual Loops").GetInt64();
            long Total(string name)=>node.TryGetProperty(name,out var n)?(long)Math.Round(n.GetDouble()*loops):0;
            var rows=Total("Actual Rows");
            JoinDiscards+=Total("Rows Removed by Join Filter");
            if(node.TryGetProperty("Relation Name",out var table))
                switch(table.GetString())
                {
                    case "vc_results": OriginalReads+=(int)rows; break;
                    case "vc_root_identities": RootPlans++; break;
                    case "vc_root_legs": RootLegReads+=rows+Total("Rows Removed by Filter"); break;
                    case "vc_executions":
                        ExecutionLoops+=loops;
                        ExecutionReads+=rows+Total("Rows Removed by Filter");
                        break;
                }
            if(node.TryGetProperty("Plans",out var plans))
                foreach(var child in plans.EnumerateArray())CountReads(child);
        }

        internal static void CheckScans(JsonElement plan,int legs,int executions)
        {
            void Walk(JsonElement node)
            {
                double Value(string key)=>node.TryGetProperty(key,out var n)?n.GetDouble():0;
                var loops=Value("Actual Loops");
                var type=node.GetProperty("Node Type").GetString();
                if(type is "CTE Scan" or "Materialize" or "Seq Scan" && loops>1)
                    Assert.True(loops*(Value("Actual Rows")+Value("Rows Removed by Filter"))<=legs*8,
                        $"{type} 重复扫描，循环 {loops} 次，地点腿 {legs} 条");
                // 统计原件和物化历史的实际读取，不把其他基础表之间的连接过滤算成原件重读。
                if(node.TryGetProperty("Relation Name",out var relation) && relation.GetString() is "results" or "vc_results")
                    Assert.True(loops*Value("Actual Rows")<=executions+1,
                        $"原件读取超过执行数，循环 {loops} 次，执行 {executions} 份");
                if(node.TryGetProperty("Plans",out var children))
                    foreach(var child in children.EnumerateArray())Walk(child);
            }
            Walk(plan.GetProperty("Plan"));
        }
    }

    private static async Task ScaleHistory(CP6Context db,SiteMove move,ReturnStockResponseV1 movement,int size,
        bool analyze=true,bool distinctLots=false)
    {
        var h=move.Fixture.H;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            CREATE TEMP TABLE vc_map AS SELECT n,gen_random_uuid() AS rid,gen_random_uuid() AS birth,gen_random_uuid() AS op,
                gen_random_uuid() AS plus,gen_random_uuid() AS minus,gen_random_uuid() AS recv
                FROM generate_series(1,{size}) n
            """);
        var moved=movement.OperationId;
        if(distinctLots)
        {
            var lots=Enumerable.Range(1,size).Select(i=>FormattableString.Invariant($"R2-{i:D6}")).ToArray();
            var hashes=lots.Select(code=>StockPostingPoolWriterV1.DimensionKey(move.Birth with {
                Lot=move.Birth.Lot with {LotId=code,LotCode=code}})).ToArray();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                CREATE TEMP TABLE vc_lots AS SELECT m.*,u.code,u.digest
                FROM vc_map m JOIN unnest({lots},{hashes}) WITH ORDINALITY u(code,digest,idx) ON u.idx=m.n
                """);
        }
        var born=await db.Database.SqlQuery<Guid>($"""
            SELECT terminal_id AS "Value" FROM cp6_stock_posting_v1.root_identities
            WHERE tenant_id={h.Tenant} AND root_id={move.Root}
            """).SingleAsync();
        foreach(var name in HistoryProbe.Tables){
            var source=HistoryProbe.Table(name);
            // 表名和来源只从上方固定清单取，不接受请求字段。
            var create="CREATE TEMP TABLE vc_"+name+" (LIKE "+source+" INCLUDING INDEXES)";
            await db.Database.ExecuteSqlRawAsync(create);
        }
        foreach(var name in HistoryProbe.Tables){
            var source=HistoryProbe.Table(name);
            var columns=await db.Database.SqlQuery<string>($"""
                SELECT attname::text AS "Value" FROM pg_attribute WHERE attrelid={source}::regclass
                AND attnum>0 AND NOT attisdropped ORDER BY attnum
                """).ToArrayAsync();
            var expr=columns.Select(col=>col switch{
                "dimensions" or "original_intent" when distinctLots=>
                    $"convert_to(replace(convert_from(z.{col},'UTF8'),'SIM-LOT',q.code),'UTF8')",
                "lot" when distinctLots=>"q.code",
                "dimension_digest" when distinctLots=>"q.digest",
                // 每批一根两行，收货与移出共用来源行。
                "pool_id" when distinctLots=>$"CASE WHEN z.movement_id='{movement.Result!.RelatedMovementIds[1]}' THEN q.plus ELSE q.minus END",
                "root_id"=>"q.rid",
                "terminal_id" or "original_id"=>$"CASE WHEN z.{col}='{born}' THEN q.birth ELSE q.op END",
                "intent_id" or "command_id"=>"gen_random_uuid()",
                "execution_key"=>"z.execution_key||'/'||q.n::text",
                "movement_id"=>"CASE WHEN z.movement_id IS NULL THEN NULL WHEN z.movement_id='"+movement.Result!.RelatedMovementIds[0]+"' THEN q.minus WHEN z.movement_id='"+movement.Result.RelatedMovementIds[1]+"' THEN q.plus ELSE q.recv END",
                "row_version"=>"z.row_version||int4send(q.n)",
                "sequence"=>"z.sequence*100000+q.n",
                _=>"z."+col
            });
            var relevant=name switch{
                "root_identities" or "root_legs"=>$"z.root_id='{move.Root}'",
                "pool_writes"=>$"z.original_id IN ('{born}','{moved}')",
                "movement_sequences"=>$"z.movement_id IN (SELECT movement_id FROM cp6_stock_posting_v1.legs WHERE tenant_id='{h.Tenant}' AND terminal_id IN ('{born}','{moved}'))",
                _=>$"z.terminal_id IN ('{born}','{moved}')"
            };
            var map=distinctLots?"vc_lots":"vc_map";
            var sql=$"INSERT INTO vc_{name} SELECT {string.Join(",",expr)} FROM {source} z CROSS JOIN {map} q WHERE z.tenant_id='{h.Tenant}' AND {relevant}";
            if(analyze)sql+=$"; ANALYZE vc_{name}";
            await db.Database.ExecuteSqlRawAsync(sql);
        }
    }

    private static Task<StockReservationPoolV1> HistoryRead(Harness h,StockReservationDomainV1 domain) =>
        FormalRmaAuthority(h).ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (actor,t)=>StockReservationPoolV1.Capture(h.Db,actor,domain,t),default);

    private static FreeGroup AlternateProduct(FreeGroup g)
    {
        var product=g.Product.ToLowerInvariant()==g.Product ? g.Product.ToUpperInvariant() : g.Product.ToLowerInvariant();
        Assert.NotEqual(g.Product,product);
        return g with {Product=product};
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060R2_receipts_share_stock_under_product_collation()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var first=AlternateProduct(g);
        var a=await first.Post(await first.Plan("RECEIPT",(null,g.A,[],7m)));
        var b=await g.Post(await g.Plan("RECEIPT",(null,g.A,[],3m)));
        Assert.Equal(("SUCCEEDED","SUCCEEDED"),(a.Status,b.Status));
        var id=Assert.Single(a.Result!.PoolVersions).PoolId;
        Assert.Equal(id,Assert.Single(b.Result!.PoolVersions).PoolId);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT w.product=f.code AND w.product COLLATE "C"<>f.code COLLATE "C" AS "Value"
            FROM cp6_stock_posting_v1.pool_writes w
            JOIN cp6_stock_posting_v1.results p ON (p.tenant_id,p.owner,p.terminal_id)=(w.tenant_id,w.owner,w.original_id)
            CROSS JOIN LATERAL (SELECT convert_from(p.original_intent,'UTF8')::jsonb#>>ARRAY['lines','0','productCode'] AS code) f
            WHERE w.tenant_id={h.Tenant} AND w.original_id={b.OperationId}
            """).SingleAsync());
        var row=Assert.Single((await ReadSite(h,StockReservationDomainV1.From(g.Dimensions))).Members);
        Assert.Equal(id,row.RowId);
        Assert.Equal(new[]{a.Result.Roots.Single().RootId,b.Result.Roots.Single().RootId}.Order(),row.Roots);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060R2_same_site_move_accepts_equivalent_product_spelling()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var root=await g.Receive(g.A,100,1);
        var variant=AlternateProduct(g);
        var posted=await variant.Post(await variant.Plan("MOVE",(g.A,g.B,new[]{Segment(root,0,5)},5m)));
        Assert.Equal("SUCCEEDED",posted.Status);
        var pool=await ReadSite(h,StockReservationDomainV1.From(g.Dimensions));
        Assert.Equal(2,pool.Members.Length);
        Assert.All(pool.Members,row=>Assert.Equal(root.Original.Id,Assert.Single(row.Roots)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060R2_original_lot_and_dimensions_follow_database_equality()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h,local:true);
        var posted=await move.Move();
        var expected=await ReadSite(h,move.A);
        var probe=new PoolReadProbe();
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant},null,probe);
        var actual=await FormalRmaAuthority(h with {Db=db}).ExecuteAsync(OperationsOwnerV1.Stock,"query",false,async (actor,t)=>{
            // 只有原件的批号拼写变化。维度重复属性按 jsonb 取末值，库存行和根批号保持原文。
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                CREATE TEMP TABLE site_fixture ON COMMIT DROP AS SELECT * FROM cp6_stock_posting_v1.results
                    WHERE tenant_id={h.Tenant};
                UPDATE site_fixture SET original_intent=convert_to(replace(
                    jsonb_set(convert_from(original_intent,'UTF8')::jsonb,ARRAY['lines','0','lotCode'],'"sim-lot"')::text,
                    '"dimensions": '||chr(123),'"dimensions": '||chr(123)||'"siteId":null,'),'UTF8')
                    WHERE terminal_id={posted.OperationId}
                """,t);
            probe.Table="results";
            return await StockReservationPoolV1.Capture(db,actor,move.A,t);
        },default);
        Assert.True(probe.Hits>0);
        Assert.Equal(FormalJson(expected),FormalJson(actual));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060R3_distinct_remote_lots_do_not_rescan_root_legs()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h,local:true);
        var posted=await move.Move();
        var probe=new HistoryProbe();
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant},null,probe);
        await db.Database.OpenConnectionAsync();
        const int roots=4096;
        await ScaleHistory(db,move,posted,roots,distinctLots:true);
        Assert.Equal(2*roots,await db.Database.SqlQueryRaw<int>("""
            SELECT count(DISTINCT (warehouse,location,product,lot))::int AS "Value" FROM vc_pool_writes
            """).SingleAsync());
        var legs=await db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM vc_root_legs""").SingleAsync();
        Assert.Equal(4*roots,legs);
        probe.Scale=true;
        probe.Plan=_=>{};
        Assert.Empty((await HistoryRead(h with {Db=db},move.A with {SiteId=Guid.NewGuid()})).Members);
        Assert.True(probe.RootPlans>0);
        Assert.InRange(probe.RootLegReads,0,2L*legs);
        Assert.Equal(0,probe.OriginalReads);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060R3_fresh_load_bounds_execution_lookups_and_join_filters()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h);
        var posted=await move.Move();
        var probe=new HistoryProbe();
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant},null,probe);
        await db.Database.OpenConnectionAsync();
        const int roots=1024;
        await ScaleHistory(db,move,posted,roots,analyze:false);
        Assert.Equal(0,await db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_stats s JOIN pg_namespace p ON p.nspname=s.schemaname
            WHERE p.oid=pg_my_temp_schema() AND s.tablename LIKE 'vc_%'
            """).SingleAsync());
        probe.Scale=true;
        probe.Plan=_=>{};
        var sample=h with {Db=db};
        Assert.Empty((await HistoryRead(sample,move.A with {SiteId=Guid.NewGuid()})).Members);
        // 同一份新装载历史，再读真正接收移入的一站，要求有执行查找且不会逐腿遍历整段执行。
        var row=Assert.Single((await HistoryRead(sample,move.B)).Members);
        Assert.Equal(roots,row.Roots.Length);
        Assert.Equal(roots,probe.OriginalReads);
        const long legs=4L*roots;
        Assert.InRange(probe.ExecutionLoops,1,2*legs);
        Assert.InRange(probe.ExecutionReads,1,2*legs);
        Assert.InRange(probe.JoinDiscards,0,2*legs);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060R1_local_move_plan_does_not_rescan_history()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h,local:true);
        var posted=await move.Move();
        var probe=new HistoryProbe();
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant},null,probe);
        await db.Database.OpenConnectionAsync();
        await ScaleHistory(db,move,posted,500);
        probe.Scale=true;
        var plans=0;
        probe.Plan=plan=>{HistoryProbe.CheckScans(plan,1500,1000);plans++;};
        var pool=await HistoryRead(h with {Db=db},move.A);
        Assert.True(plans>0);
        Assert.Equal(2,pool.Members.Length);
        Assert.All(pool.Members,m=>Assert.Equal(500,m.Roots.Length));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060R1_receipt_plan_does_not_rescan_history()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        for(var batch=0;batch<3;batch++)
        {
            var parts=Enumerable.Range(0,50).Select(_=>((ReturnStockPlaceV1?)null,(ReturnStockPlaceV1?)g.A,Array.Empty<ReturnStockSpanV1>(),1m)).ToArray();
            Assert.Equal(50,(await g.Post(await g.Plan("RECEIPT",parts))).Result!.Roots.Length);
        }
        var probe=new HistoryProbe();
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant},null,probe);
        var plans=0;
        probe.Plan=plan=>{HistoryProbe.CheckScans(plan,150,3);plans++;};
        var pool=await HistoryRead(h with {Db=db},StockReservationDomainV1.From(g.Dimensions));
        Assert.True(plans>0);
        Assert.Equal(150,Assert.Single(pool.Members).Roots.Length);
    }

    // 先只让前一万根的腿参与，再放入第 10001 根的出生腿和移位，最后在另一站补一个出生成员。
    private static async Task SetHistoryCount(CP6Context db,int count)
    {
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TEMP TABLE IF NOT EXISTS vc_size(value int,id int PRIMARY KEY DEFAULT 1);
            CREATE OR REPLACE TEMP VIEW vc_root_legs AS
            SELECT r.* FROM vc_all_legs r JOIN vc_map q ON q.rid=r.root_id
            WHERE q.n*2<=(SELECT value FROM vc_size)
               OR (q.n*2=(SELECT value+1 FROM vc_size) AND r.terminal_id=q.birth)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO vc_size(value) VALUES ({count}) ON CONFLICT (id) DO UPDATE SET value=excluded.value");
    }

    private static async Task AddLocalBirth(CP6Context db,ReturnStockDimensionsV1 birth)
    {
        var dim=JsonSerializer.Serialize(birth,RmaFormalStoreV1.Json);
        // 模板的出库位置留给本站出生，异站的同位置副本另用一个行号。
        var other=Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE vc_pool_writes SET pool_id={other} WHERE movement_id IN
                (SELECT minus FROM vc_map UNION ALL SELECT recv FROM vc_map WHERE n<=10001);
            UPDATE vc_movement_sequences SET pool_id={other} WHERE movement_id IN
                (SELECT movement_id FROM vc_pool_writes WHERE pool_id={other});
            UPDATE vc_root_identities SET origin_site={birth.SiteId},dimensions=convert_to({dim},'UTF8')
              WHERE root_id=(SELECT rid FROM vc_map WHERE n=10002);
            UPDATE vc_pool_writes SET dimension_digest={StockPostingPoolWriterV1.DimensionKey(birth)}
              WHERE original_id=(SELECT birth FROM vc_map WHERE n=10002);
            UPDATE vc_results SET original_intent=convert_to(
                jsonb_set(jsonb_set(convert_from(original_intent,'UTF8')::jsonb,ARRAY['lines','0','dimensions'],{dim}::jsonb),
                ARRAY['lines','0','places','0','site'],to_jsonb({birth.SiteId}::uuid))::text,'UTF8')
              WHERE terminal_id=(SELECT birth FROM vc_map WHERE n=10002)
            """);
        await SetHistoryCount(db,20003);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060R1_only_local_distinct_members_spend_the_limit()
    {
        await using var h=await Seed();
        var move=await SiteSetup(h,local:true);
        var posted=await move.Move();
        var probe=new HistoryProbe();
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant},null,probe);
        await db.Database.OpenConnectionAsync();
        var sample=h with {Db=db};
        await ScaleHistory(db,move,posted,10002);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE pg_temp.vc_root_legs RENAME TO vc_all_legs");
        probe.Scale=true;
        await SetHistoryCount(db,20000);
        var full=await HistoryRead(sample,move.A);
        Assert.Equal(2,full.Members.Length);
        Assert.All(full.Members,m=>Assert.Equal(10000,m.Roots.Length));
        await SetHistoryCount(db,20001);
        var limit=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>HistoryRead(sample,move.A));
        Assert.Equal((409,"STOCK_SOURCE_LIMIT"),(limit.Status,limit.Message));

        await SetHistoryCount(db,20002);
        var birth=move.Birth with {SiteId=Guid.NewGuid()};
        var local=StockReservationDomainV1.From(birth);
        probe.Plan=_=>{};
        Assert.Empty((await HistoryRead(sample,local)).Members);
        Assert.Equal(0,probe.OriginalReads);
        probe.OriginalReads=0;
        await AddLocalBirth(db,birth);
        var expected=await HistoryRead(sample,local);
        var existing=Assert.Single(expected.Members);
        Assert.Equal(1,probe.OriginalReads);
        probe.Plan=null;
        Assert.Equal(birth,existing.Dimensions);
        Assert.Single(existing.Roots);

        // 异站出生且摘要未指向本站，即使原件中的站被改成本地，也不能计入本池。
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE vc_results SET original_intent=convert_to(jsonb_set(convert_from(original_intent,'UTF8')::jsonb,
                ARRAY['lines','0','places','1','site'],to_jsonb({birth.SiteId}::uuid))::text,'UTF8')
            WHERE terminal_id=(SELECT op FROM vc_map WHERE n=10001)
            """);
        Assert.Equal(FormalJson(expected),FormalJson(await HistoryRead(sample,local)));

        // 每项破坏均随本次读取回滚。mixed 只改没有出现在根腿视图中的写入，也必须检出。
        foreach(var fault in new[]{"digest","birth","mixed","overlap"})
        {
            var failure=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>FormalRmaAuthority(sample)
                .ExecuteAsync(OperationsOwnerV1.Stock,"query",false,async (actor,t)=>{
                    if(fault=="overlap")
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            UPDATE vc_pool_writes SET pool_id={existing.RowId} WHERE movement_id IN (SELECT minus FROM vc_map);
                            UPDATE vc_movement_sequences SET pool_id={existing.RowId} WHERE movement_id IN (SELECT minus FROM vc_map)
                            """,t);
                    else if(fault=="mixed")
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            UPDATE vc_pool_writes SET pool_id={existing.RowId},dimension_digest=repeat('a',64)
                            WHERE movement_id=(SELECT minus FROM vc_map WHERE n=10002)
                            """,t);
                    else if(fault=="digest")
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            UPDATE vc_pool_writes SET dimension_digest={StockPostingPoolWriterV1.DimensionKey(birth)}
                            WHERE movement_id IN (SELECT plus FROM vc_map)
                            """,t);
                    else
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            UPDATE vc_results SET original_intent=convert_to((
                                convert_from(original_intent,'UTF8')::jsonb #- ARRAY['lines','0','places','0'])::text,'UTF8')
                            WHERE terminal_id=(SELECT birth FROM vc_map WHERE n=10002)
                            """,t);
                    return await StockReservationPoolV1.Capture(db,actor,local,t);
                },default));
            Assert.Equal((409,"STOCK_POOL_DIMENSION_CONFLICT"),(failure.Status,failure.Message));
        }
    }

    private async Task CheckCorrectionHistory(Harness h,ReturnStockDimensionsV1 dimensions,Guid pool,Guid movement)
    {
        var domain=StockReservationDomainV1.From(dimensions);
        Assert.Equal(pool,Assert.Single((await ReadSite(h,domain)).Members).RowId);
        var probe=new PoolReadProbe();
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant},null,probe);
        foreach(var duplicate in new[]{false,true})
        {
            probe.Table=null;
            var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>FormalRmaAuthority(h with {Db=db})
                .ExecuteAsync(OperationsOwnerV1.Stock,"query",false,async (actor,t)=>{
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        CREATE TEMP TABLE site_fixture ON COMMIT DROP AS
                        SELECT * FROM cp6_stock_posting_v1.legs WHERE tenant_id={h.Tenant}
                            AND ({duplicate} OR movement_id IS DISTINCT FROM {movement})
                        UNION ALL SELECT * FROM cp6_stock_posting_v1.legs
                            WHERE tenant_id={h.Tenant} AND {duplicate} AND movement_id={movement}
                        """,t);
                    probe.Hits=0;
                    probe.Table="legs";
                    return await StockReservationPoolV1.Capture(db,actor,domain,t);
                },default));
            Assert.True(probe.Hits>0);
            Assert.Equal((409,"STOCK_POOL_DIMENSION_CONFLICT"),(error.Status,error.Message));
        }
    }
}
