using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

using CP6.Core.Services.Common;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1008_release_lost_commit_current_disclosure_and_atomic_retry()
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var c=await ReleaseSetup(h);
        var f=c.F;
        var reverseOrder=new[]{c.Ten().Spans![0],c.Ten(1).Spans![0]}.OrderByDescending(s=>s.RootId).ToArray();
        var selection=new RsvSelection("BACKED",Text(20),reverseOrder,null);
        var a=await c.Draft(selection);
        var p=await c.Freeze(a,"1");
        var command=Guid.NewGuid();
        var calls=0;
        c.Source.Observe=(db,op)=>{
            if(op=="commit" && ++calls==2)c.Source.Authorized=false;
            return Task.CompletedTask;
        };
        await RsvError("RESERVATION_NOT_FOUND",()=>f.Commit(a,p,command));
        await f.AssertStock(30);
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant}
            AND action_id={a} AND step='commit'
            """).SingleAsync());
        c.Source.Authorized=true;
        calls=0;
        c.Source.Observe=async (db,op)=>{
            if(op=="commit" && ++calls==2)await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE serialization_failure; END $$");
        };
        fault.Armed=true;
        await RsvError("OPERATIONS_OUTCOME_UNKNOWN",()=>f.Commit(a,p,command));
        Assert.Equal(4,calls);
        var original=await f.Call("restore",new {commandKey=command});
        var result=await f.Call("lookup",new {identity=p.GetProperty("identity"),commandKey=command});
        Assert.Equal(original.GetRawText(),result.GetProperty("result").GetRawText());
        await f.AssertStock(10);
        await RevokePhysicalGrant(h,"wms-stock","rsv-release-commit");
        Assert.Equal(original.GetRawText(),(await f.Commit(a,p,command)).GetRawText());
        var another=await c.Draft(new("BACKED",Text(5),[f.Spans[0] with {From=Text(10),To=Text(15)}],null),"another");
        await RsvError("RESERVATION_NOT_FOUND",()=>c.Drain(another));
        f.Authority.Readable=false;
        await RsvError("RESERVATION_NOT_FOUND",()=>f.Call("restore",new {commandKey=command}));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_expiry_closes_admission_preserves_obligation_then_independent_release()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,allocate:true,lifetime:TimeSpan.FromSeconds(15));
        var f=c.F;
        var use=await c.Intent();
        var end=f.Authority.End!.Value;
        Assert.False(Valid(f.Authority.Validity,end));
        var remaining=end-DateTimeOffset.UtcNow;
        if(remaining>TimeSpan.Zero)await Task.Delay(remaining+TimeSpan.FromMilliseconds(30));
        Assert.Contains((await c.View()).GetProperty("allowedActions").EnumerateArray(),
            x=>x.GetProperty("action").GetString()=="EXPIRE" && x.GetProperty("enabled").GetBoolean());
        var item=await f.Call("expire",new {reason="已到期"},c.Reservation);
        Assert.Equal("EXPIRY_DISPOSITION",item.GetProperty("kind").GetString());
        Assert.Equal(item.GetRawText(),(await f.Call("expire",new {reason="已到期"},c.Reservation)).GetRawText());
        await RsvError("USE_FENCED",()=>f.Call("use",use));
        await f.AssertStock(30);
        f.Authority.Active=false;
        f.Authority.MissingRoute=true;
        var a=await c.Draft(c.Ten());
        await f.Commit(a,await c.Freeze(a,"2"));
        Assert.Equal("PENDING",(await c.View()).GetProperty("dispositionState").GetString());
        Assert.DoesNotContain((await c.View()).GetProperty("allowedActions").EnumerateArray(),
            x=>x.GetProperty("action").GetString()=="EXPIRE");
        await f.AssertStock(20);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_back_or_release_and_same_decision_two_sessions()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,logical:true);
        var f=c.F;
        var back=await f.Draft(c.Reservation,Back,"10");
        var plan=await f.Prepare(back,await f.Plan(back,"1"));
        var selection=new RsvSelection("UNBACKED",Text(10),null,[new(Text(0),Text(10))]);
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        var peer=DecisionActor(h with {Db=db},f.Authority.SecondActor);
        var owner=FormalRmaAuthority(peer);
        var other=c with {F=f with {H=peer,Owner=new(db,owner,new StockMovementService(db,new WmsSequenceService(db),owner:owner),c.Source)}};
        var drafts=await Task.WhenAll(c.Draft(selection),other.Draft(selection));
        Assert.Equal(drafts[0],drafts[1]);
        var a=drafts[0];
        var p=await c.Freeze(a,"1");
        var competing=Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>other.F.Commit(back,plan));
        await Task.WhenAll(f.Commit(a,p),competing);
        Assert.Contains((await competing).Message,new[]{"USE_FENCED","STOCK_CLAIM_VERSION_CONFLICT"});
        await f.AssertStock(0);
        Assert.Equal(Text(20),(await c.View()).GetProperty("amounts").GetProperty("unbacked").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_release_draft_recovers_peer_preparation_and_result_under_current_read_permission()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h);
        var f=c.F;
        await using var db=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        var peer=DecisionActor(h with {Db=db},f.Authority.SecondActor);
        var owner=FormalRmaAuthority(peer);
        var other=f with {H=peer,Owner=new(db,owner,new StockMovementService(db,new WmsSequenceService(db),owner:owner),c.Source)};
        var selection=c.Ten();
        var decision=c.Source.Permit(selection,"release-part",Release);
        var context=new {selection,releaseDecisionRef=decision};
        foreach(var actor in new[]{f,other})
            Assert.Equal(c.Claim,(await actor.Call("releaseContext",context,c.Reservation)).GetProperty("claimId").GetGuid());
        var action=await c.Draft(selection);
        var preparation=await c.Freeze(action,"1");
        var body=Element(c.Input(selection));
        var lookup=new {clientActionKey=body.GetProperty("clientActionKey"),targetRequestId=c.Request};
        var pending=await other.Call("draft",body);
        Assert.Equal("PREPARED",pending.GetProperty("state").GetString());
        Assert.Equal("3",pending.GetProperty("revision").GetString());
        Assert.Equal(action,pending.GetProperty("actionId").GetGuid());
        Assert.Equal(preparation.GetRawText(),pending.GetProperty("originalPreparation").GetRawText());
        Assert.Equal(pending.GetRawText(),(await other.Call("actionLookup",lookup)).GetRawText());
        var result=await f.Commit(action,preparation);
        var command=Guid.NewGuid();
        var done=await other.Call("draft",c.Input(selection),command:command);
        Assert.Equal("SUCCEEDED",done.GetProperty("state").GetString());
        Assert.Equal("4",done.GetProperty("revision").GetString());
        Assert.Equal(c.Claim,done.GetProperty("claimId").GetGuid());
        Assert.Equal(action,done.GetProperty("actionId").GetGuid());
        Assert.Equal(result.GetRawText(),done.GetProperty("originalResult").GetRawText());
        Assert.Equal(done.GetRawText(),(await other.Call("actionLookup",lookup)).GetRawText());
        Assert.Equal(done.GetRawText(),(await other.Call("restore",new {commandKey=command})).GetRawText());
        await RevokePhysicalGrant(h,"wms-stock","rsv-operation-read");
        await RsvError("RESERVATION_NOT_FOUND",()=>other.Call("actionLookup",lookup));
        await RsvError("RESERVATION_NOT_FOUND",()=>other.Call("draft",c.Input(selection)));
        await RsvError("RESERVATION_NOT_FOUND",()=>other.Call("restore",new {commandKey=command}));
        await f.AssertStock(20);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_disposition_capabilities_follow_grants_and_hidden_writes_leave_no_command()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h);
        var f=c.F;
        async Task<string[]> Actions()=>(await c.View()).GetProperty("allowedActions").EnumerateArray()
            .Where(x=>x.GetProperty("enabled").GetBoolean()).Select(x=>x.GetProperty("action").GetString()!).Order().ToArray();
        Assert.Equal(new[]{"CANCEL","DRAIN","RELEASE_COMMIT","RELEASE_PLAN","RELEASE_PREPARE"},await Actions());
        c.Source.Authorized=false;
        Assert.Empty(await Actions());
        c.Source.Authorized=true;
        await RevokePhysicalGrant(h,"wms-stock","rsv-use-close");
        Assert.DoesNotContain("DRAIN",await Actions());
        await RevokePhysicalGrant(h,"wms-stock","rsv-prepare");
        Assert.DoesNotContain("RELEASE_PREPARE",await Actions());
        await RevokePhysicalGrant(h,"wms-stock","rsv-release-commit");
        Assert.Equal(new[]{"CANCEL","RELEASE_PLAN"},await Actions());
        await RevokePhysicalGrant(h,"wms-stock","rsv-demand-control");
        await RevokePhysicalGrant(h,"wms-stock","rsv-release-plan");
        Assert.Empty(await Actions());
        var selection=c.Ten();
        var changeRef=c.Source.Permit(selection,"cancel","CANCEL_UNFULFILLED");
        foreach(var step in new[]{"cancel","expire"})
        {
            var command=Guid.NewGuid();
            object body=step=="cancel"?new {selection,changeRef,reason="隔离撤权"}:new {reason="隔离到期"};
            await RsvError("RESERVATION_NOT_FOUND",()=>f.Call(step,body,c.Reservation,command));
            await RsvError("RESERVATION_NOT_FOUND",()=>f.Call("restore",new {commandKey=command}));
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_reservation_v1.commands
                    WHERE tenant_id={h.Tenant} AND command_id={command}) AS "Value"
                """).SingleAsync());
        }
        await f.AssertStock(30);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_http_hidden_use_fence_and_original_are_byte_identical()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,allocate:true);
        var f=c.F;
        var key=Guid.NewGuid();
        var use=await f.Call("use",await c.Intent(),command:key);
        var a=await c.Draft(c.Ten());
        await c.Drain(a);
        var auth=FormalRmaAuthority(h);
        await using var services=new ServiceCollection().AddSingleton(h.Db).AddSingleton(auth)
            .AddSingleton(new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:auth))
            .AddSingleton<IReservationAuthorityV1>(c.Source).BuildServiceProvider();
        var api=new OutboundRoutingController(new OutboundRoutingService(h.Db))
            {ControllerContext=new(){HttpContext=new DefaultHttpContext{RequestServices=services}}};
        static async Task<byte[]> Bytes(Task<IActionResult> call)
        {
            var result=Assert.IsType<NotFoundObjectResult>(await call);
            Assert.Equal(404,result.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(result.Value);
        }
        var absent=await Bytes(api.ReadReservationUse(Guid.NewGuid(),default));
        Assert.Equal(absent,await Bytes(api.ReadNoFurtherUse(Guid.NewGuid(),default)));
        Assert.Equal(absent,await Bytes(api.OriginalReservationCommand(Element(new {commandKey=Guid.NewGuid()}),default)));
        f.Authority.Readable=false;
        Assert.Equal(absent,await Bytes(api.ReadReservationUse(use.GetProperty("useId").GetGuid(),default)));
        Assert.Equal(absent,await Bytes(api.ReadNoFurtherUse(a,default)));
        Assert.Equal(absent,await Bytes(api.OriginalReservationCommand(Element(new {commandKey=key}),default)));
        f.Authority.Readable=true;
        await RevokePhysicalGrant(h,"wms-stock","rsv-read");
        Assert.Equal(absent,await Bytes(api.ReadNoFurtherUse(a,default)));
    }
}
