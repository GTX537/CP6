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

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed record ReleaseCase(Wp1007Fixture F,SimulatedDisposition Source,Guid Request,Guid Reservation,Guid Claim)
    {
        internal object Input(RsvSelection selection,string part="release-part",string purpose=Release)
        {
            var decision=Source.Permit(selection,part,purpose);
            return new {kind=Release,reservationId=Reservation,clientActionKey=Guid.NewGuid(),
                selection,releaseDecisionRef=decision,reason="隔离验收"};
        }
        internal async Task<Guid> Draft(RsvSelection selection,string part="release-part") =>
            (await F.Call("draft",Input(selection,part))).GetProperty("actionId").GetGuid();
        internal Task<JsonElement> Drain(Guid a)=>F.Call("drain",new {expectedActionRevision="1",reason="隔离验收"},a);
        internal async Task<JsonElement> Freeze(Guid a,string revision)
        {
            Assert.Equal("COMPLETE",(await Drain(a)).GetProperty("coverage").GetProperty("state").GetString());
            var proof=await F.Call("proof",id:a);
            Assert.Empty(proof.GetProperty("pendingUseKeys").EnumerateArray());
            var plan=await F.Plan(a,revision);
            Assert.Equal(Reservation,plan.GetProperty("reservationId").GetGuid());
            Assert.Equal(Owner,plan.GetProperty("noFurtherUseRef").GetProperty("owner").GetString());
            Assert.Equal(JsonValueKind.Null,plan.GetProperty("routeDecisionRef").ValueKind);
            Assert.Equal(JsonValueKind.Null,plan.GetProperty("selectionPolicyRef").ValueKind);
            Assert.Equal(Zero,plan.GetProperty("unfilledQuantity").GetString());
            var frozen=await F.Prepare(a,plan);
            Assert.Equal(plan.GetProperty("releaseSelection").GetRawText(),frozen.GetProperty("releaseSelection").GetRawText());
            Assert.Equal(plan.GetProperty("releaseDecisionRef").GetRawText(),frozen.GetProperty("releaseDecisionRef").GetRawText());
            return frozen;
        }
        internal RsvSelection Ten(int row=0)=>new("BACKED",Text(10),[F.Spans[row] with {From=Text(0),To=Text(10)}],null);
        internal Task<JsonElement> View()=>F.Call("reservation",id:Reservation);
        internal async Task<RsvUseInput> Intent(string action="SHIP",string producer="OUT",string revision="2",int legs=2)
        {
            var view=await View();
            var selected=view.GetProperty("bindings").EnumerateArray().Take(legs).Select(b=>
            {
                var span=b.GetProperty("spans")[0].Deserialize<ReturnStockSpanV1>(RmaJson)!;
                return new RsvUseLeg(b.GetProperty("bindingId").GetGuid(),b.GetProperty("allocationId").GetGuid(),
                    [span],Text(Size(span)),F.Authority.Source.DemandRef);
            }).ToArray();
            return Source.Sign(new(Guid.NewGuid().ToString("D"),producer,Reservation,Claim,action,
                SimulatedDisposition.Reference(producer,Guid.NewGuid().ToString("D")),revision,
                SimulatedDisposition.Reference(producer,"approval"),selected));
        }
    }

    private async Task<ReleaseCase> ReleaseSetup(Harness h,bool logical=false,bool allocate=false,
        string first="15",string second="15",string total="30",TimeSpan? lifetime=null)
    {
        var f=await ReservationSetup(h,first,second);
        foreach(var code in new[]{"rsv-release-plan","rsv-release-commit","rsv-use-register","rsv-use-close","rsv-demand-control"})
            await EngineeringAction(h,"wms-stock",code);
        f.Authority.Logical=logical;
        f.Authority.Quantity=total;
        if(lifetime!=null)f.Authority.End=DateTimeOffset.UtcNow+lifetime.Value;
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        var created=await f.Run(request);
        var reservation=created.GetProperty("reservationId").GetGuid();
        var claim=created.GetProperty("requestOutcome").GetProperty("claimId").GetGuid();
        if(allocate)await f.Run(reservation,Allocate,"1",total);
        var auth=FormalRmaAuthority(h);
        var provider=new SimulatedDisposition(f.Authority,reservation,claim);
        f=f with { Owner=new(h.Db,auth,new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:auth),provider) };
        return new(f,provider,request,reservation,claim);
    }

    [CurrentPermissionPostgresFact]
    public Task WP1008_backed_two_locations_preserve_budget_and_original()=>OriginalRelease(false);
    [CurrentPermissionPostgresFact]
    public Task WP1008_logical_without_physical_spans_advances_pool_once()=>OriginalRelease(true);

    private async Task OriginalRelease(bool logical)
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,logical);
        var f=c.F;
        var before=await c.View();
        f.Authority.MissingRoute=true;
        f.Authority.Active=false;
        var selection=logical?new RsvSelection("UNBACKED",Text(10),null,[new(Text(0),Text(10))]):c.Ten();
        var a=await c.Draft(selection);
        var p=await c.Freeze(a,"1");
        var key=Guid.NewGuid();
        var result=await f.Commit(a,p,key);
        Assert.Equal("SUCCEEDED",result.GetProperty("status").GetString());
        Assert.Equal(result.GetRawText(),(await f.Commit(a,p,key)).GetRawText());
        Assert.Equal(result.GetRawText(),(await f.Commit(a,p)).GetRawText());
        Assert.Equal(a,await c.Draft(selection));
        var after=await c.View();
        Assert.Equal(before.GetProperty("originalOutcome").GetRawText(),after.GetProperty("originalOutcome").GetRawText());
        var amounts=after.GetProperty("amounts");
        Assert.Equal(Text(30),amounts.GetProperty("granted").GetString());
        Assert.Equal(Text(20),amounts.GetProperty(logical?"unbacked":"openBacked").GetString());
        Assert.Equal(Text(10),amounts.GetProperty("releasedNet").GetString());
        Assert.Equal(result.GetProperty("stockResult").GetProperty("result").GetProperty("poolVersions").GetRawText(),
            after.GetProperty("poolVersions").GetRawText());
        await f.AssertStock(logical?0:20);
        f.Authority.Active=true;
        f.Authority.MissingRoute=false;
        Assert.Equal(Text(30),(await f.Call("source",new {sourceRequestRef=f.Authority.Reference}))
            .GetProperty("grant").GetProperty("registeredClaimQuantity").GetString());
        f.Authority.RequestNo="new";
        await RsvError("DEMAND_SHARE_OVERLAP",()=>f.Register());
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.outbox
            WHERE tenant_id={h.Tenant} AND event_kind='RELEASE_OUTCOME'
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_all_legs_unknown_partial_closure_new_use_and_stale_fence()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,allocate:true);
        var f=c.F;
        var intent=await c.Intent();
        var registered=await f.Call("use",intent);
        var id=registered.GetProperty("useId").GetGuid();
        Assert.Equal(2,registered.GetProperty("legs").GetArrayLength());
        Assert.Equal(id,(await f.Call("use",intent)).GetProperty("useId").GetGuid());
        await RsvError("USE_IDENTITY_CONFLICT",()=>f.Call("use",intent with {Legs=[intent.Legs[0]]}));
        var action=await c.Draft(c.Ten());
        var drain=await c.Drain(action);
        Assert.Equal(intent.UseRequestKey,Assert.Single(drain.GetProperty("pendingUseKeys").EnumerateArray()).GetString());
        await RsvError("USE_OUTCOME_UNKNOWN",()=>f.Plan(action,"2"));
        await RsvError("USE_FENCED",async ()=>await f.Call("use",await c.Intent("PICK","IN")));
        c.Source.Close(intent with {Legs=[intent.Legs[0]]});
        await RsvError("USE_OUTCOME_UNKNOWN",()=>f.Plan(action,"2"));
        var closure=c.Source.Close(intent);
        await f.Call("outcome",new {expectedUseRevision="1",sourceReceipt=closure.SourceReceipt,
            stockReceipt=closure.StockReceipt,outcome=closure.State},id);
        var prep=await c.Freeze(action,"2");
        c.Source.Control="4";
        await RsvError("USE_FENCE_CHANGED",()=>f.Commit(action,prep));
        await f.AssertStock(30);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_missing_participant_mixed_selection_noncanonical_and_wrong_decision()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h);
        var f=c.F;
        var decision=c.Source.Permit(c.Ten(),"p",Release);
        object Input(object selected,object reference)=>new {kind=Release,reservationId=c.Reservation,
            selection=selected,clientActionKey=Guid.NewGuid(),releaseDecisionRef=reference,reason="隔离验收"};
        await RsvError("UNKNOWN_FIELD",()=>f.Call("draft",Input(c.Ten() with {DemandRanges=[new("0","10")]},decision)));
        await RsvError("SCHEMA_INVALID",()=>f.Call("draft",Input(new {kind="BACKED",quantity="10",
            spans=new[]{new {rootId="AAAAAAAA-AAAA-4AAA-8AAA-AAAAAAAAAAAA",from="0",to="10"}}},decision)));
        foreach(var bad in new object[]{decision with {Owner="OUT"},decision with {Id="wrong"},decision with {Version="2"},
            decision with {Digest=new string('a',64)}})
            await RsvError("RELEASE_DECISION_INVALID",()=>f.Call("draft",Input(c.Ten(),bad)));
        foreach(var bad in new object[]{decision with {Owner=""},decision with {Id=null!},decision with {Version=""},decision with {Digest=""}})
            await RsvError("SCHEMA_INVALID",()=>f.Call("draft",Input(c.Ten(),bad)));
        await RsvError("REQUIRED_FIELD_MISSING",()=>f.Call("draft",Input(c.Ten(),new {decision.Id,decision.Version,decision.Digest})));
        var a=await c.Draft(c.Ten());
        c.Source.OmitTransfer=true;
        Assert.Equal("UNKNOWN",(await c.Drain(a)).GetProperty("coverage").GetProperty("state").GetString());
        await RsvError("USE_OUTCOME_UNKNOWN",()=>f.Plan(a,"1"));
        c.Source.OmitTransfer=false;
        c.Source.LegacyOpen=true;
        await RsvError("USE_OUTCOME_UNKNOWN",()=>f.Plan(a,"1"));
        await f.AssertStock(30);
    }
}
