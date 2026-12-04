using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class StockPostingSourcesPostgreSqlTests(TenantManagementPostgresFixture server)
{
    private static readonly FulfilmentRefV1 Grant = new("SIMULATED-OWNER","grant/50","1",new string('a',64));
    private static StockPostingSourceCutV1 Cut(string key,string leaf,string amount)
    {
        var locator=new StockSourceCanonicalV1("SIMULATED-OWNER",key);
        return new(locator,locator,"POSTING",Grant,new string('b',64),new string('c',64),
            [new(new("SIMULATED-OWNER",leaf,"MOVE"),Grant,new("EA","1"),"50",amount)]);
    }

    private static async Task<StockPostingOriginalV1> Apply(CP6Context db,StockPostingSourceCutV1 cut,bool visible=true)
    {
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var held=Assert.Single(await StockPostingSourceLedgerV1.Hold(db,[cut],(_,_)=>Task.FromResult(visible),default));
        var result=held.Original;
        if (result==null)
        {
            result=new("SIMULATED-STOCK",Guid.NewGuid(),new string('d',64));
            await held.Record(result,default);
        }
        await tx.CommitAsync();
        return result;
    }

    [CurrentPermissionPostgresFact]
    public async Task StockPosting_cross_wrapper_original_scope_conflicts_and_shared_budget_under_two_connections()
    {
        var database=await server.CreateIsolatedDatabaseAsync();
        var tenant=new TenantContext { CurrentTenantId=Guid.NewGuid() };
        await using var a=server.ContextForDatabase(database,tenant);
        await using var b=server.ContextForDatabase(database,tenant);
        var first=Cut("original","leaf-1","30");
        var saved=await Apply(a,first);
        var alias=first with { Transport=new("SIMULATED-TRANSPORT","alias") };
        Assert.Equal(saved,await Apply(b,alias));
        var changed=alias with { BusinessDigest=new string('e',64) };
        Assert.Equal("STOCK_ORIGINAL_NOT_FOUND",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(a,changed,false))).Message);
        Assert.Equal("SAME_KEY_DIFFERENT_PAYLOAD",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(a,changed))).Message);
        var overlap=Cut("second-parent","leaf-1","30");
        Assert.Equal("SOURCE_LEAF_ALREADY_BOUND",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(b,overlap))).Message);
        Assert.Equal("STOCK_ORIGINAL_NOT_FOUND",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(b,overlap,false))).Message);
        Assert.Equal(saved,await Apply(b,alias));
        async Task<bool> Rival(CP6Context db,string key)
        {
            try { await Apply(db,Cut(key,key,"20")); return true; }
            catch (OrderPriceCorrectionException ex) when(ex.Message=="SOURCE_ALLOWANCE_EXHAUSTED") { return false; }
        }
        var results=await Task.WhenAll(Rival(a,"A"),Rival(b,"B"));
        Assert.Single(results.Where(x=>x));
        Assert.Equal(50m,await a.Database.SqlQuery<decimal>($"""
            SELECT sum(amount) AS "Value" FROM cp6_stock_posting_v1.source_uses WHERE tenant_id={tenant.CurrentTenantId}
            """).SingleAsync());
        await using var other=server.ContextForDatabase(database,new TenantContext{CurrentTenantId=Guid.NewGuid()});
        Assert.NotEqual(saved,await Apply(other,first));
    }

    [CurrentPermissionPostgresFact]
    public async Task StockPosting_second_batch_overdraw_and_native_rollback_leave_no_original_or_source_usage()
    {
        var tenant=new TenantContext { CurrentTenantId=Guid.NewGuid() };
        await using var db=server.Context(tenant);
        await using(var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var failure=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>StockPostingSourceLedgerV1.Hold(db,
                [Cut("first","1","30"),Cut("second","2","21")],(_,_)=>Task.FromResult(true),default));
            Assert.Equal("SOURCE_ALLOWANCE_EXHAUSTED",failure.Message);
            await tx.RollbackAsync();
        }
        await using(var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var participants=await StockPostingSourceLedgerV1.Hold(db,[Cut("first","1","30"),Cut("second","2","20")],
                (_,_)=>Task.FromResult(true),default);
            foreach(var p in participants) await p.Record(new("SIMULATED-STOCK",Guid.NewGuid(),Grant.Digest),default);
            await tx.RollbackAsync();
        }
        Assert.Equal(0,await db.Database.SqlQuery<int>($"""
            SELECT (SELECT count(*) FROM cp6_stock_posting_v1.executions WHERE tenant_id={tenant.CurrentTenantId})::integer+
                   (SELECT count(*) FROM cp6_stock_posting_v1.source_uses WHERE tenant_id={tenant.CurrentTenantId})::integer AS "Value"
            """).SingleAsync());
        await Apply(db,Cut("first","1","50"));
    }
}
