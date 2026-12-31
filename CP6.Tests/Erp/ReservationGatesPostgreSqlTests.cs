using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task RsvError(string code,Func<Task> act)
        => Assert.Equal(code,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(act)).Message);

    [CurrentPermissionPostgresFact]
    public async Task WP1007_grant_admission_overlap_adjacent_committed_and_same_source_conflict()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h);
        var p=f.Authority;
        p.Logical=true; p.Quantity="60";
        var first=(await f.Register()).GetProperty("requestId").GetGuid();
        p.Quantity="40";
        await RsvError("REQUEST_CONTENT_CONFLICT",()=>f.Register());
        p.Start=40; p.RequestNo="B";
        await RsvError("DEMAND_SHARE_OVERLAP",()=>f.Register());
        var initial=await f.Run(first);
        await RsvError("DEMAND_SHARE_OVERLAP",()=>f.Register());
        p.Start=60;
        var second=(await f.Register()).GetProperty("requestId").GetGuid();
        var adjacent=await f.Run(second);
        Assert.NotEqual(initial.GetProperty("reservationId").GetGuid(),adjacent.GetProperty("reservationId").GetGuid());
        p.Start=100; p.Quantity="0.00000001"; p.RequestNo="C";
        await RsvError("GRANT_EXCEEDED",()=>f.Register());
        var registered=await h.Db.Database.SqlQuery<decimal>($"""
            SELECT sum(demand_to-demand_from) AS "Value" FROM cp6_reservation_v1.entries
            WHERE tenant_id={h.Tenant} AND step='commit'
            """).SingleAsync();
        Assert.Equal(100m,registered);
        await f.AssertStock(0);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_partial_final_residual_preserves_original_and_requires_source()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h,"20","20");
        f.Authority.Quantity="60"; f.Authority.Partial=true;
        var id=(await f.Register()).GetProperty("requestId").GetGuid();
        var result=await f.Run(id);
        var outcome=result.GetProperty("requestOutcome");
        Assert.Equal("ACCEPTED_PARTIAL_FINAL",outcome.GetProperty("state").GetString());
        Assert.Equal("20.00000000",outcome.GetProperty("unacceptedFinalQuantity").GetString());
        Assert.Equal("40.00000000",outcome.GetProperty("acceptedQuantity").GetString());
        f.Authority.Start=40; f.Authority.Quantity="20"; f.Authority.RequestNo="residual";
        await RsvError("RESIDUAL_SOURCE_REQUIRED",()=>f.Register());
        f.Authority.Residual=new(id,outcome.GetProperty("receipt").Deserialize<ReturnStockReceiptRefV1>(RmaJson)!,
            new("40.00000000","60.00000000"));
        await f.Register();
        var original=await f.Call("request",id:id);
        Assert.Equal(outcome.GetRawText(),original.GetProperty("outcome").GetRawText());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_forbid_simulation_incomplete_scope_expiry_and_wrong_technical_use()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h);
        var p=f.Authority;
        p.Simulation=true;
        await RsvError("SIMULATION_EFFECT_FORBIDDEN",()=>f.Register());
        p.Simulation=false; p.SimulationChange=true;
        await RsvError("SIMULATION_EFFECT_FORBIDDEN",()=>f.Register());
        p.SimulationChange=false; p.SimulationReceipt=true;
        await RsvError("SIMULATION_EFFECT_FORBIDDEN",()=>f.Register());
        p.SimulationReceipt=false; p.Complete=false;
        await RsvError("SOURCE_CURRENT_UNKNOWN",()=>f.Register());
        p.Complete=true; p.End=DateTimeOffset.UtcNow;
        await RsvError("RESERVATION_EXPIRED",()=>f.Register());
        p.End=DateTimeOffset.UtcNow.AddHours(1);
        var id=(await f.Register()).GetProperty("requestId").GetGuid();
        var a=await f.Draft(id);
        p.MissingProof=true;
        await RsvError("STOCK_RESTRICTION_COVERAGE_UNKNOWN",()=>f.Plan(a));
        p.MissingProof=false; p.Technical=false;
        var plan=await f.Plan(a);
        Assert.False(plan.GetProperty("canPrepare").GetBoolean());
        Assert.Equal("TECH_USE_BLOCKED",plan.GetProperty("blockingReasons")[0].GetString());
        await RsvError("TECH_USE_BLOCKED",()=>f.Prepare(a,plan));
        p.Technical=true;
        var allowed=await f.Plan(a);
        var prepared=await f.Prepare(a,allowed);
        p.SimulationChange=true;
        await RsvError("SIMULATION_EFFECT_FORBIDDEN",()=>f.Commit(a,prepared));
        p.SimulationChange=false; p.SimulationReceipt=true;
        await RsvError("SIMULATION_EFFECT_FORBIDDEN",()=>f.Commit(a,prepared));
        p.SimulationReceipt=false; p.Selector="2";
        await RsvError("POOL_STALE",()=>f.Commit(a,prepared));
        Assert.NotEqual(a,await f.Draft(id));
        await f.AssertStock(0m);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_manual_exact_authority_required_at_freeze_and_again_at_commit()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h);
        var p=f.Authority;
        var id=(await f.Register()).GetProperty("requestId").GetGuid();
        var a=await f.Draft(id);
        var plan=await f.Plan(a,manual:f.Spans);
        var route=plan.GetProperty("selectionPolicyRef").Deserialize<FulfilmentRefV1>(RmaJson)!;
        var digest=plan.GetProperty("planRef").GetProperty("digest").GetString()!;
        var approval=new RsvApproval("approval-1",SimulatedReservationAuthority.Proof("approval"),"1",h.Tenant,
            p.Source.Dimensions.SiteId,p.Source.PolicyDomainRef,a,digest,null,"30.00000000",SpanDigest(f.Spans),
            route,"1",p.Scope,p.Source.DemandRef,null,SimulatedReservationAuthority.Proof("approver"),p.Validity,null,null);
        p.Approval=new(approval,Guid.NewGuid(),true,false,false);
        await RsvError("SCHEMA_INVALID",()=>f.Prepare(a,plan));
        foreach(var wrong in new[]{approval with {ActionId=Guid.NewGuid()},approval with {TenantId=Guid.NewGuid()},
            approval with {SiteId=Guid.NewGuid()},approval with {PlanDigest=new string('a',64)},
            approval with {SelectedSpansDigest=new string('b',64)},approval with {SelectorRevision="2"},
            approval with {BusinessDigest=digest},approval with {ClaimId=Guid.NewGuid()},approval with {RequestedQuantity="29"},
            approval with {PolicyDomainRef=approval.PolicyDomainRef with {Owner="OTHER"}},
            approval with {RoutePolicyRef=route with {Version="2"}},approval with {DemandRef=approval.DemandRef with {Id="OTHER"}},
            approval with {SourceScope=p.Scope with {MemberDigest=new string('c',64)}}})
            await RsvError("PLAN_APPROVAL_MISMATCH",()=>f.Prepare(a,plan,wrong));
        var missing=JsonNode.Parse(JsonSerializer.Serialize(approval,RmaJson))!.AsObject();
        missing.Remove("revokeRef");
        await RsvError("REQUIRED_FIELD_MISSING",()=>f.Prepare(a,plan,missing));
        var frozen=await f.Prepare(a,plan,approval);
        await f.AssertStock(0);
        p.Approval=p.Approval with {Qualified=false};
        await RsvError("APPROVAL_AUTHORITY_INVALID",()=>f.Commit(a,frozen));
        // 冻结的批准已撤销，恢复不了。原方案确定拒绝，后继重新取得批准。
        p.Approval=p.Approval with {Qualified=true,Revoked=true};
        await RsvError("POOL_STALE",()=>f.Commit(a,frozen));
        var next=await f.Draft(id);
        Assert.NotEqual(a,next);
        a=next;
        plan=await f.Plan(a,manual:f.Spans);
        approval=approval with {ActionId=a,PlanDigest=plan.GetProperty("planRef").GetProperty("digest").GetString()!};
        p.Approval=new(approval,Guid.NewGuid(),true,false,false);
        frozen=await f.Prepare(a,plan,approval);
        var body=frozen.GetProperty("nextCommand").GetProperty("body");
        await RsvError("UNKNOWN_FIELD",()=>f.Call("commit",new {intentRef=body.GetProperty("intentRef"),reason="隔离验收",approval},a));
        await f.Commit(a,frozen);
        await f.AssertStock(30);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_lost_commit_lookup_original_under_current_disclosure()
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var f=await ReservationSetup(h);
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        var action=await f.Draft(request);
        var prepared=await f.Prepare(action,await f.Plan(action));
        var command=Guid.NewGuid();
        var lookup=new {identity=prepared.GetProperty("identity"),commandKey=command};
        var before=await f.Call("lookup",lookup);
        Assert.Equal("NOT_OBSERVED",before.GetProperty("lookupStatus").GetString());
        Assert.False(before.GetProperty("canInferNoEffect").GetBoolean());
        fault.Armed=true;
        await RsvError("OPERATIONS_OUTCOME_UNKNOWN",()=>f.Commit(action,prepared,command));
        await f.AssertStock(30);
        var recovered=await f.Call("lookup",lookup);
        Assert.Equal("FOUND",recovered.GetProperty("lookupStatus").GetString());
        await RevokePhysicalGrant(h,"wms-stock","rsv-commit");
        Assert.Equal(recovered.GetProperty("result").GetRawText(),(await f.Commit(action,prepared,command)).GetRawText());
        await f.AssertStock(30);
        f.Authority.Readable=false;
        async Task<string> HiddenResult(string step,Guid id,object? body=null)
        {
            var ex=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Call(step,body,id));
            Assert.Equal(404,ex.Status);
            return JsonSerializer.Serialize(new {code=ex.Status,message=ex.Message});
        }
        var absent=await HiddenResult("request",Guid.NewGuid());
        Assert.Equal(absent,await HiddenResult("request",request));
        Assert.Equal(absent,await HiddenResult("action",Guid.NewGuid()));
        Assert.Equal(absent,await HiddenResult("lookup",default,lookup));
        Assert.Equal(absent,await HiddenResult("planRead",prepared.GetProperty("selectedPlanRef").GetProperty("id").GetGuid()));
        f.Authority.Readable=true;
        await RevokePhysicalGrant(h,"wms-stock","rsv-read");
        Assert.Equal(absent,await HiddenResult("request",request));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_atomic_final_guard_and_serialization_retry_use_same_intent()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h);
        var registrations=0;
        f.Authority.Observe=async(db,op)=>{
            if(op=="register" && ++registrations==1)
                await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE serialization_failure; END $$");
        };
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        Assert.Equal(3,registrations);
        var a=await f.Draft(request);
        var p=await f.Prepare(a,await f.Plan(a));
        var command=Guid.NewGuid();
        var checks=0;
        f.Authority.Observe=(db,op)=>{
            // 登记确定拒绝前先核一次，写前再核一次，第三次才是写后的终检。
            if(op=="commit" && ++checks==3)f.Authority.Active=false;
            return Task.CompletedTask;
        };
        await RsvError("SOURCE_CURRENT_UNKNOWN",()=>f.Commit(a,p,command));
        await f.AssertStock(0);
        async Task<int> Effects()=>await h.Db.Database.SqlQuery<int>($"""
            SELECT (SELECT count(*) FROM cp6_reservation_v1.outbox WHERE tenant_id={h.Tenant})::int+
                   (SELECT count(*) FROM cp6_reservation_v1.demand_map WHERE tenant_id={h.Tenant})::int+
                   (SELECT count(*) FROM cp6_stock_posting_v1.action_results WHERE tenant_id={h.Tenant})::int AS "Value"
            """).SingleAsync();
        Assert.Equal(0,await Effects());
        f.Authority.Active=true;
        checks=0;
        f.Authority.Observe=async(db,op)=>{
            if(op=="commit" && ++checks==3)
                await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE serialization_failure; END $$");
        };
        await f.Commit(a,p,command);
        Assert.Equal(6,checks);
        Assert.Equal(4,await Effects());
        await f.AssertStock(30);
        var repeated=await f.Register();
        Assert.Equal(request,repeated.GetProperty("requestId").GetGuid());
        Assert.Equal("ACCEPTED_FULL",repeated.GetProperty("state").GetString());
        Assert.Equal("30.00000000",repeated.GetProperty("outcome").GetProperty("acceptedQuantity").GetString());
        Assert.Equal(4,await Effects());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_immutable_reference_uuid_and_closed_inputs()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h);
        var r=f.Authority.Reference;
        foreach(var value in new string?[]{"",null})
        {
            var broken=new {sourceRequestRef=new {owner=value,r.Id,r.Version,r.Digest},clientRegistrationKey=Guid.NewGuid()};
            await RsvError("SCHEMA_INVALID",()=>f.Call("register",broken));
        }
        await RsvError("REQUIRED_FIELD_MISSING",()=>f.Call("register",new
            {sourceRequestRef=new {r.Id,r.Version,r.Digest},clientRegistrationKey=Guid.NewGuid()}));
        await RsvError("RESERVATION_NOT_FOUND",()=>f.Call("register",new
            {sourceRequestRef=r with {Owner="OTHER"},clientRegistrationKey=Guid.NewGuid()}));
        var key=Guid.NewGuid();
        var first=await f.Register(key);
        await RsvError("SAME_KEY_DIFFERENT_PAYLOAD",()=>f.Register(key));
        var id=first.GetProperty("requestId").GetGuid();
        var upper="AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA";
        await RsvError("SCHEMA_INVALID",()=>f.Call("draft",new
            {kind=Create,requestId=id,clientActionKey=upper,reason="拒绝不规范输入"}));
        Assert.Equal(id,(await f.Call("request",id:Guid.Parse(id.ToString("D").ToUpperInvariant()))).GetProperty("requestId").GetGuid());
        var failed=await Assert.ThrowsAsync<PostgresException>(()=>h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_reservation_v1.entries SET kind='INVALID' WHERE tenant_id={h.Tenant}
            """));
        Assert.Equal("23514",failed.SqlState);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_two_competing_reservations_use_one_committed_cut()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h,"20","20");
        var first=(await f.Register()).GetProperty("requestId").GetGuid();
        var a=await f.Draft(first);
        var pa=await f.Prepare(a,await f.Plan(a));
        f.Authority.Start=30;f.Authority.RequestNo="B";
        var second=(await f.Register()).GetProperty("requestId").GetGuid();
        var b=await f.Draft(second);
        var pb=await f.Prepare(b,await f.Plan(b));
        await using var other=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        var peer=h with {Db=other};
        var auth=FormalRmaAuthority(peer);
        var secondOwner=new ReservationOwnerV1(other,auth,new StockMovementService(other,new WmsSequenceService(other),owner:auth),f.Authority);
        var f2=f with {H=peer,Owner=secondOwner};
        async Task<string> Attempt(Wp1007Fixture session,Guid action,JsonElement prepared)
        {
            try {return (await session.Commit(action,prepared)).GetProperty("status").GetString()!;}
            catch(OrderPriceCorrectionException ex)when(ex.Message is "STOCK_RANGE_UNAVAILABLE" or "POOL_STALE")
            {return "STALE";}
        }
        var results=await Task.WhenAll(Attempt(f,a,pa),Attempt(f2,b,pb));
        Assert.Equal(new[]{"STALE","SUCCEEDED"},results.Order(StringComparer.Ordinal));
        await f.AssertStock(30);
    }
}
