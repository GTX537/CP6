using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1007_route_first_match_scope_fallback_unknown_current_and_exact_unit()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h);
        var p=f.Authority;
        var auth=FormalRmaAuthority(h);
        await auth.ExecuteAsync("wms-stock","query",false,async (reader,t)=>{
            var e=(await p.ResolveAsync(h.Db,reader,p.Reference,"plan",null,false,t))!;
            var w1=p.Warehouse;var w2=Guid.NewGuid();
            var s=e.Request with {WarehouseIds=[w1,w2]};
            var first=new RsvRule(1,[w1,w1],null,null,null,null,["SHIP"]);
            var second=new RsvRule(2,[w2],null,null,null,null,null);
            var policy=e.Route! with {Rules=[second,first]};
            var now=DateTimeOffset.UtcNow;
            Guid[] Choose(RsvRoute r)=>ReservationPlannerV1.Warehouses(s,e,r,now);
            Assert.Equal(new[]{w1},Choose(policy));
            Assert.Equal(new[]{w2},Choose(policy with {Rules=[first with {Products=["OTHER"]},second]}));
            Assert.Equal(new[]{w2},Choose(policy with {Rules=[first with {Customers=["C"]},second]}));
            Assert.Equal("ROUTE_POLICY_UNAVAILABLE",Assert.Throws<OrderPriceCorrectionException>(()=>
                Choose(policy with {Rules=[first,first]})).Message);
            Assert.Equal("ROUTE_INPUT_UNKNOWN",Assert.Throws<OrderPriceCorrectionException>(()=>
                Choose(policy with {Rules=[first with {Prefix="SIM",CodePolicy=SimulatedReservationAuthority.Proof("unconfirmed")},second]})).Message);
            Assert.Equal("NO_ROUTE",Assert.Throws<OrderPriceCorrectionException>(()=>Choose(policy with {Rules=[]})).Message);
            Assert.Equal(new[]{w2},Choose(policy with {Rules=[],Fallback="NO_MATCH_ONLY",FallbackWarehouses=[w2,w2]}));
            Assert.Empty(ReservationPlannerV1.Warehouses(s with {WarehouseIds=[w2]},e,policy,now));
            Assert.False(Valid(p.Validity with {ValidTo=now},now));
            Assert.False(Valid(p.Validity with {ValidTo=null},now));
            Assert.True(Valid(p.Validity with {Kind="NO_END",ValidTo=null},now));
            var conversion=SimulatedReservationAuthority.Proof("conversion");
            var converted=e.Request with { InputUomRef=new("BOX","1"),ConversionRef=conversion,InputQuantity="2",
                RequestedBaseQuantity="20",DemandShare=e.Request.DemandShare with { Range=new("0","20") } };
            var convertedEvidence=e with {Request=converted,Reference=e.Reference with {Digest=Hash("RSV-REQUEST-1",converted)},
                Conversion=new(conversion,converted.InputUomRef,converted.Dimensions.BaseUomRef,"10","1")};
            RequireSource(convertedEvidence,now);
            Assert.Equal("QUANTITY_CONVERSION_INEXACT",Assert.Throws<OrderPriceCorrectionException>(()=>
                RequireSource(convertedEvidence with {Conversion=convertedEvidence.Conversion! with {Denominator="3"}},now)).Message);
            Assert.Throws<OrderPriceCorrectionException>(()=>Qty("0.000000001"));
            return true;
        },default);
        await f.AssertStock(0);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_shortage_exact_tail_and_denial_on_revoked_write_before_effect()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h,"40","60");
        var p=f.Authority;
        p.Quantity="60";
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        var action=await f.Draft(request);
        p.Blocked=[f.Spans[1]];
        var shortage=await f.Plan(action);
        Assert.False(shortage.GetProperty("canPrepare").GetBoolean());
        Assert.Empty(shortage.GetProperty("selectedSpans").EnumerateArray());
        await f.AssertStock(0);
        p.Blocked=[new(f.Spans[1].RootId,"50","60")];
        var valid=await f.Plan(action);
        var last=valid.GetProperty("selectedSpans")[1];
        Assert.Equal("0.00000000",last.GetProperty("from").GetString());
        Assert.Equal("20.00000000",last.GetProperty("to").GetString());
        var prepared=await f.Prepare(action,valid);
        await RevokePhysicalGrant(h,"wms-stock","rsv-commit");
        await RsvError("RESERVATION_NOT_FOUND",()=>f.Commit(action,prepared));
        await f.AssertStock(0);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_logical_open_amount_is_not_a_residual_and_another_claim_cannot_take_it()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h,"40","60");
        var p=f.Authority;
        p.Logical=true; p.Quantity="60";
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        var result=await f.Run(request);
        var reservation=result.GetProperty("reservationId").GetGuid();
        await f.Run(reservation,"BACK_CLAIM","1","40");
        await f.AssertStock(40);
        var view=await f.Call("reservation",id:reservation);
        Assert.Equal("20.00000000",view.GetProperty("amounts").GetProperty("unbacked").GetString());
        Assert.Equal("0.00000000",view.GetProperty("originalOutcome").GetProperty("unacceptedFinalQuantity").GetString());
        p.RequestNo="duplicate";p.Start=40;p.Quantity="20";
        await RsvError("DEMAND_SHARE_OVERLAP",()=>f.Register());
        p.RequestNo="other";p.Start=60;
        var other=(await f.Register()).GetProperty("requestId").GetGuid();
        var otherResult=await f.Run(other);
        var otherId=otherResult.GetProperty("reservationId").GetGuid();
        var a=await f.Draft(otherId,"BACK_CLAIM","20");
        var attempt=f.Spans[0] with {To="20"};
        await RsvError("MANUAL_SELECTION_INVALID",()=>f.Plan(a,"1",[attempt]));
        await f.AssertStock(40);
    }
}
