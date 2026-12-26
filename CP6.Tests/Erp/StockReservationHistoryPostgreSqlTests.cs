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

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand cmd,
            CommandEventData data,InterceptionResult<DbDataReader> result,CancellationToken ct=default)
        {
            if(Scale && cmd.CommandText.Contains("pool_id=ANY(") && cmd.CommandText.Contains("max(sequence)"))
                cmd.CommandText=cmd.CommandText.Replace(Table("movement_sequences"),"pg_temp.vc_movement_sequences");
            if(!cmd.CommandText.Contains("cp6_stock_posting_v1.root_identities i") ||
                !cmd.CommandText.Contains("AS \"Dimensions\""))return result;
            if(Scale)
                foreach(var name in Tables)cmd.CommandText=cmd.CommandText.Replace(Table(name),"pg_temp.vc_"+name);
            if(Plan==null)return result;
            await using var explain=new NpgsqlCommand("EXPLAIN (ANALYZE,BUFFERS,FORMAT JSON,TIMING OFF) "+cmd.CommandText,
                (NpgsqlConnection)cmd.Connection!,(NpgsqlTransaction?)cmd.Transaction);
            foreach(NpgsqlParameter p in cmd.Parameters)
                explain.Parameters.Add(new NpgsqlParameter(p.ParameterName,p.NpgsqlDbType){Value=p.Value});
            using var doc=JsonDocument.Parse((string)(await explain.ExecuteScalarAsync(ct))!);
            Plan(doc.RootElement[0]);
            return result;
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

    private static async Task ScaleHistory(CP6Context db,SiteMove move,ReturnStockResponseV1 movement,int size)
    {
        var h=move.Fixture.H;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            CREATE TEMP TABLE vc_map AS SELECT n,gen_random_uuid() AS rid,gen_random_uuid() AS birth,gen_random_uuid() AS op,
                gen_random_uuid() AS plus,gen_random_uuid() AS minus,gen_random_uuid() AS recv
                FROM generate_series(1,{size}) n
            """);
        var moved=movement.OperationId;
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
            var sql=$"INSERT INTO vc_{name} SELECT {string.Join(",",expr)} FROM {source} z CROSS JOIN vc_map q WHERE z.tenant_id='{h.Tenant}' AND {relevant}; ANALYZE vc_{name}";
            await db.Database.ExecuteSqlRawAsync(sql);
        }
    }

    private static Task<StockReservationPoolV1> HistoryRead(Harness h,StockReservationDomainV1 domain) =>
        FormalRmaAuthority(h).ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (actor,t)=>StockReservationPoolV1.Capture(h.Db,actor,domain,t),default);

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
        await db.Database.ExecuteSqlInterpolatedAsync($"""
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
        Assert.Empty((await HistoryRead(sample,local)).Members);
        await AddLocalBirth(db,birth);
        var existing=Assert.Single((await HistoryRead(sample,local)).Members);
        Assert.Equal(birth,existing.Dimensions);
        Assert.Single(existing.Roots);

        // 每项破坏均随本次读取回滚，避免前一项污染下一项。
        foreach(var fault in new[]{"digest","place","birth"})
        {
            var failure=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>FormalRmaAuthority(sample)
                .ExecuteAsync(OperationsOwnerV1.Stock,"query",false,async (actor,t)=>{
                    if(fault=="digest")
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            UPDATE vc_pool_writes SET dimension_digest={StockPostingPoolWriterV1.DimensionKey(birth)}
                            WHERE movement_id=(SELECT plus FROM vc_map WHERE n=10001)
                            """,t);
                    else
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            UPDATE vc_results SET original_intent=convert_to((CASE WHEN {fault}='birth' THEN
                                convert_from(original_intent,'UTF8')::jsonb #- ARRAY['lines','0','places','0']
                              ELSE jsonb_set(convert_from(original_intent,'UTF8')::jsonb,
                                ARRAY['lines','0','places','1','site'],to_jsonb({birth.SiteId}::uuid)) END)::text,'UTF8')
                            WHERE terminal_id=(SELECT CASE WHEN {fault}='birth' THEN birth ELSE op END
                                FROM vc_map WHERE n=CASE WHEN {fault}='birth' THEN 10002 ELSE 10001 END)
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
