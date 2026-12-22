using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 对齐独立复核的三个原始反例。仅沿用隔离专业提供者，库存、授权、原件及事务走实际入口。
    [CurrentPermissionPostgresFact]
    public async Task WP1007_R1_committed_Stock_locator_resolves_the_same_operation()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h);
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        var a=await f.Draft(request);
        var prepared=await f.Prepare(a,await f.Plan(a));
        var transport=Guid.NewGuid();
        var result=await f.Commit(a,prepared,transport);
        var lookup=await f.Call("lookup",new {identity=prepared.GetProperty("identity"),commandKey=transport});
        Assert.Equal("FOUND",lookup.GetProperty("lookupStatus").GetString());
        var op=result.GetProperty("stockOperationId").GetGuid();
        var saved=await h.Db.Database.SqlQuery<Guid>($"""
            SELECT command_id AS "Value" FROM cp6_stock_posting_v1.action_results
            WHERE tenant_id={h.Tenant} AND terminal_id={op}
            """).SingleAsync();
        Assert.NotEqual(transport,saved);
        Assert.Equal(op,(await StockPostingSourceLedgerV1.Command(h.Db,saved,default))!.Id);
        Assert.Null(await StockPostingSourceLedgerV1.Command(h.Db,transport,default));
        var payload=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT o.payload AS "Value" FROM cp6_reservation_v1.outbox o
            JOIN cp6_reservation_v1.entries e ON (e.tenant_id,e.id)=(o.tenant_id,o.entry_id)
            WHERE e.tenant_id={h.Tenant} AND e.action_id={a} AND e.stock_id={op}
              AND o.event_kind='RESERVATION_OUTCOME' AND o.xmin=e.xmin
            """).SingleAsync();
        using var outbound=JsonDocument.Parse(payload);
        foreach(var response in new[]{result,await f.Commit(a,prepared,transport),await f.Commit(a,prepared),
            lookup.GetProperty("result"),outbound.RootElement.GetProperty("result")})
        {
            Assert.Equal(result.GetRawText(),response.GetRawText());
            var stock=response.GetProperty("stockResult");
            Assert.Equal(op,stock.GetProperty("operationId").GetGuid());
            var locator=stock.GetProperty("locator").GetProperty("commandKey").GetGuid();
            Assert.Equal(saved,locator);
            Assert.Equal(op,(await StockPostingSourceLedgerV1.Command(h.Db,locator,default))!.Id);
        }
        await f.AssertStock(30m);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_R1_current_allocation_after_route_expiry_preserves_backing()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h,"15","15");
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        var result=await f.Run(request);
        var id=result.GetProperty("reservationId").GetGuid();
        var action=await f.Draft(id,"ALLOCATE_CLAIM","30");
        var before=await f.Call("reservation",id:id);
        var end=f.Authority.End;
        f.Authority.End=DateTimeOffset.UtcNow.AddMinutes(-1);
        await RsvError("ROUTE_POLICY_UNAVAILABLE",()=>f.Plan(action,"1"));
        async Task Current(string validity,string reason)
        {
            var view=await f.Call("reservation",id:id);
            await f.AssertStock(30m);
            Assert.Equal("30.00000000",view.GetProperty("amounts").GetProperty("reservedUnallocated").GetString());
            Assert.Equal(result.GetProperty("requestOutcome").GetRawText(),view.GetProperty("originalOutcome").GetRawText());
            Assert.Equal(before.GetProperty("latestStockReceipt").GetRawText(),view.GetProperty("latestStockReceipt").GetRawText());
            var current=view.GetProperty("current");
            Assert.Equal("ALLOCATE",current.GetProperty("evaluatedAction").GetString());
            Assert.Equal(validity,current.GetProperty("validity").GetString());
            Assert.Contains(current.GetProperty("reasonCodes").EnumerateArray(),x=>x.GetString()==reason);
            if(validity=="RESTRICTED")
                Assert.Contains(current.GetProperty("dependencies").EnumerateArray(),x=>x.GetProperty("kind").GetString()=="ROUTE");
        }
        await Current("RESTRICTED","ROUTE_POLICY_EXPIRED");
        f.Authority.End=null;
        await Current("UNKNOWN","ROUTE_POLICY_UNAVAILABLE");
        f.Authority.End=end;
        f.Authority.MissingRoute=true;
        await Current("UNKNOWN","ROUTE_POLICY_UNAVAILABLE");
        await RsvError("ROUTE_POLICY_UNAVAILABLE",()=>f.Plan(action,"1"));
        f.Authority.MissingRoute=false;
        Assert.Equal("VALID",(await f.Call("reservation",id:id)).GetProperty("current").GetProperty("validity").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_R1_stale_competing_create_can_plan_a_successor_for_remaining_stock()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h,"40","60");
        var first=(await f.Register()).GetProperty("requestId").GetGuid();
        f.Authority.Start=30; f.Authority.RequestNo="R2";
        var other=(await f.Register()).GetProperty("requestId").GetGuid();
        var old=await f.Draft(other);
        var prep=await f.Prepare(old,await f.Plan(old));
        await f.Run(first);
        var key=Guid.NewGuid();
        await RsvError("POOL_STALE",()=>f.Commit(old,prep,key));
        await f.AssertStock(30m);
        var state=await f.Call("action",id:old);
        Assert.Equal("REJECTED_FINAL",state.GetProperty("state").GetString());
        var query=new {identity=prep.GetProperty("identity"),commandKey=key};
        var decision=await f.Call("lookup",query);
        Assert.Equal("FOUND",decision.GetProperty("lookupStatus").GetString());
        var denied=decision.GetProperty("result");
        Assert.Equal("REJECTED_FINAL",denied.GetProperty("status").GetString());
        Assert.Equal("NO_NEW_EFFECT",denied.GetProperty("commitKnowledge").GetString());
        Assert.Equal("POOL_STALE",denied.GetProperty("resultCode").GetString());
        Assert.Equal(JsonValueKind.Null,denied.GetProperty("stockOperationId").ValueKind);
        f.Authority.RequestNo="duplicate";
        await RsvError("DEMAND_SHARE_OVERLAP",()=>f.Register());
        await RevokePhysicalGrant(h,"wms-stock","rsv-plan");
        await RsvError("RESERVATION_NOT_FOUND",()=>f.Draft(other));
        await EngineeringAction(h,"wms-stock","rsv-plan");
        var next=await f.Draft(other);
        Assert.NotEqual(old,next);
        Assert.Equal(old,(await f.Call("action",id:next)).GetProperty("successorOf").GetGuid());
        Assert.Equal(next,await f.Draft(other));
        var plan=await f.Plan(next);
        Assert.True(plan.GetProperty("canPrepare").GetBoolean());
        var nextPrep=await f.Prepare(next,plan);
        var created=await f.Commit(next,nextPrep);
        await f.AssertStock(60m);
        await RsvError("POOL_STALE",()=>f.Commit(old,prep,key));
        await RsvError("POOL_STALE",()=>f.Commit(old,prep));
        await RsvError("ACTION_REVISION_STALE",()=>f.Plan(old));
        Assert.Equal(denied.GetRawText(),(await f.Call("lookup",query)).GetProperty("result").GetRawText());
        Assert.Equal("REJECTED_FINAL",(await f.Call("action",id:old)).GetProperty("state").GetString());
        Assert.Equal(created.GetRawText(),(await f.Commit(next,nextPrep)).GetRawText());
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries
            WHERE tenant_id={h.Tenant} AND request_id={other} AND step='commit' AND kind='CREATE_CLAIM'
            """).SingleAsync());
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(DISTINCT claim_id)::int AS "Value" FROM cp6_reservation_v1.entries
            WHERE tenant_id={h.Tenant} AND request_id={other}
            """).SingleAsync());
        Assert.Equal(2,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.action_results WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        await f.AssertStock(60m);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_R1_transient_or_unobserved_is_not_a_rejection_and_lost_ack_recovers_the_decision()
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var f=await ReservationSetup(h,"40","60");
        var first=(await f.Register()).GetProperty("requestId").GetGuid();
        f.Authority.Start=30; f.Authority.RequestNo="R2";
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        var old=await f.Draft(request);
        var prep=await f.Prepare(old,await f.Plan(old));
        var key=Guid.NewGuid();
        var query=new {identity=prep.GetProperty("identity"),commandKey=key};
        f.Authority.Complete=false;
        await RsvError("SOURCE_CURRENT_UNKNOWN",()=>f.Commit(old,prep,key));
        f.Authority.Complete=true;
        var unknown=await f.Call("lookup",query);
        Assert.Equal("NOT_OBSERVED",unknown.GetProperty("lookupStatus").GetString());
        Assert.False(unknown.GetProperty("canInferNoEffect").GetBoolean());
        Assert.Equal(old,await f.Draft(request));
        Assert.Equal("PREPARED",(await f.Call("action",id:old)).GetProperty("state").GetString());
        await f.Run(first);
        fault.Armed=true;
        await RsvError("OPERATIONS_OUTCOME_UNKNOWN",()=>f.Commit(old,prep,key));
        var found=await f.Call("lookup",query);
        Assert.Equal("REJECTED_FINAL",found.GetProperty("result").GetProperty("status").GetString());
        await RsvError("POOL_STALE",()=>f.Commit(old,prep,key));
        await f.AssertStock(30m);
        f.Authority.Readable=false;
        await RsvError("RESERVATION_NOT_FOUND",()=>f.Call("lookup",query));
        await RsvError("RESERVATION_NOT_FOUND",()=>f.Commit(old,prep,key));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_R1_forward_preserves_original_draft_and_its_single_creation_guard()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20261219231000_StockReservationsV1");
        await using var h=await SeedForDatabase(database);
        var db=h.Db;
        var request=Guid.NewGuid();
        var draft=Guid.NewGuid();
        var claim=Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_reservation_v1.entries(tenant_id,id,request_id,action_id,environment_id,actor_id,mode,step,kind,claim_id,body)
            VALUES({h.Tenant},{draft},{request},{draft},{ScopeEnvironment},{h.User},'DEMO','draft','CREATE_CLAIM',{claim},decode('7b7d','hex'))
            """);
        Task<string> Original()=>db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(body || convert_to((to_jsonb(e)-'successor_of')::text,'UTF8')),'hex') AS "Value"
            FROM cp6_reservation_v1.entries e WHERE tenant_id={h.Tenant} AND id={draft}
            """).SingleAsync();
        Task<string> Acl()=>db.Database.SqlQueryRaw<string>("""
            SELECT coalesce(relacl::text,'') AS "Value" FROM pg_class WHERE oid='cp6_reservation_v1.entries'::regclass
            """).SingleAsync();
        var before=await Original();
        var acl=await Acl();
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before,await Original());
        Assert.Equal(acl,await Acl());
        var duplicate=await Assert.ThrowsAsync<Npgsql.PostgresException>(()=>db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_reservation_v1.entries(tenant_id,id,request_id,action_id,environment_id,actor_id,mode,step,kind,claim_id,body)
            VALUES({h.Tenant},{Guid.NewGuid()},{request},{Guid.NewGuid()},{ScopeEnvironment},{h.User},'DEMO','draft','CREATE_CLAIM',{claim},decode('7b7d','hex'))
            """));
        Assert.Equal("23505",duplicate.SqlState);
    }
}
