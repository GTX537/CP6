using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class PickingSource(IStockControlSourceV1 inner,SimulatedDisposition authority)
        : IStockControlSourceV1,IReservationUseParticipantV1
    {
        public IReservationDispositionAuthorityV1 ReservationAuthority=>authority;
        public Task<StockControlAdmissionV1?> ReadAsync(CP6Context db,OperationsAccessV1 actor,StockSourceCanonicalV1 locator,
            bool update,CancellationToken ct)=>inner.ReadAsync(db,actor,locator,update,ct);
        public Task<bool> CanReadAsync(CP6Context db,OperationsAccessV1 actor,StockControlReceiptV1 original,CancellationToken ct)
            =>inner.CanReadAsync(db,actor,original,ct);
        public Task RequireFinalAsync(CP6Context db,OperationsAccessV1 actor,StockControlAdmissionV1 admission,
            StockControlReceiptV1 receipt,CancellationToken ct)=>inner.RequireFinalAsync(db,actor,admission,receipt,ct);
    }

    private static async Task<StockControlReceiptV1> PlaceOrPick(ReleaseCase c,RsvUseInput? pick)
    {
        var h=c.F.H;
        var row=await FirstRow(c);
        var command=Guid.NewGuid();
        var kind=pick==null?"HOLD_PLACE":"CLAIM_PICK";
        var producer=pick?.Producer??"SIMULATED-QC";
        var execution=pick?.ExecutionIdentity.Id??command.ToString("D");
        var basis=pick?.SourceDecisionRef??SimulatedDisposition.Reference(producer,execution);
        var expected=new[]{new ReturnStockPoolVersionV1(row.RowId,row.Revision)};
        var subject=pick?.ClaimId??Guid.NewGuid();
        var body=pick==null?Element(new {expectedPools=expected,reason="隔离真实冻结",kind="LOCAL_HOLD",authorityRef=basis,
            spans=c.Ten().Spans,source=new ReturnStockWireSourceV1(producer,"CONTROL",execution,execution,execution,"1")}):
            Element(new {expectedPools=expected,reason="隔离真实拣货",pick.ExpectedClaimRevision,sourceActionRef=basis,
                pick.Legs[0].Quantity,pick.Legs[0].Spans,pick.Legs[0].AllocationId,pickExecutionRef=pick.ExecutionIdentity});
        var request=new StockActionInputV1(kind,pick==null?null:subject,body);
        var core=StockQuantityActionV1.Project(request,true);
        var definition=new StockActionDefinitionV1("STK-SOURCE-ACTION-1",new(producer,execution),kind,basis,
            pick==null?new("CONTROL_REQUEST",execution):new("CLAIM",subject.ToString("D")),core,
            StockPostingBusinessV1.Digest(core),c.F.Authority.Scope,"AUTHORIZED");
        var source=new SimulatedControl(definition,subject,command,basis,"30",row.Dimensions,row.RowId,command);
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        return await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,(actor,t)=>
            stock.ApplySourceActionWithinOwnerAsync(actor,new PickingSource(source,c.Source),definition.Locator,request,command,t),default);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_real_pick_requires_disposition_and_preserves_hold_free_and_legacy_fence()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,allocate:true);
        var f=c.F;
        var pick=await c.Intent("PICK","OUT",legs:1);
        await f.Call("use",pick);
        var picked=await PlaceOrPick(c,pick);
        var hold=await PlaceOrPick(c,null);
        var a=await c.Draft(c.Ten());
        await c.Drain(a);
        await RsvError("USE_OUTCOME_UNKNOWN",()=>f.Plan(a,"3"));
        c.Source.Close(pick,picked.Operation);
        var auth=FormalRmaAuthority(h);
        var availability=new StockOperationsService(h.Db,auth,null,new SimulatedPoolRestrictionUnion(null));
        var before=await availability.AvailabilityAsync(f.Rows[0]);
        Assert.Equal(Zero,before.FreeForNewClaim);
        await f.Commit(a,await c.Freeze(a,"3"));
        var after=await availability.AvailabilityAsync(f.Rows[0]);
        Assert.Equal(Zero,after.FreeForNewClaim);
        Assert.Equal(Text(5),after.OpenBacked);
        var ranges=await StockControlRangesV1.Read(h.Db,c.Ten().Spans![0],default);
        Assert.All(ranges,x=>Assert.Equal(hold.Subject,Assert.Single(x.Current).Subject));
        var pool=await h.Db.Stocks.AsNoTracking().SingleAsync(x=>x.Id==f.Rows[0]);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:auth);
        Task<string> LegacyRelease()=>stock.ApplyAsync(new StockMovementRequest {
            WarehouseCd=pool.WarehouseCd,LocationCd=pool.LocationCd,ProductCd=pool.ProductCd,LotNo=pool.LotNo,
            Qty=1,TxnType=WmsTxnType.UNRSV,RelatedNo="SIMULATED-LEGACY"});
        await RsvError("ACTION_FORBIDDEN",LegacyRelease);
        await EngineeringAction(h,"wms-stock","adjust");
        if(!await h.Db.Sys_RoleFieldPerms.AnyAsync(x=>x.RoleId==72 && x.ResourceKey=="wms-stock" && x.FieldName=="UnitPrice"))
        {
            h.Db.Sys_RoleFieldPerms.Add(new() {RoleId=72,ResourceKey="wms-stock",FieldName="UnitPrice",Access=1});
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
        }
        await RsvError("RESERVATION_WRITER_FENCED",LegacyRelease);
        await f.AssertStock(20);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_pick_recorded_before_disposition_rechecks_exact_evidence_and_preserves_original()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,allocate:true);
        var f=c.F;
        var pick=await c.Intent("PICK","OUT",legs:1);
        var useId=(await f.Call("use",pick)).GetProperty("useId").GetGuid();
        var picked=await PlaceOrPick(c,pick);
        var hold=await PlaceOrPick(c,null);
        var executed=c.Source.Close(pick,picked.Operation,disposition:false);
        var body=new RsvOutcomeInput("1",executed.SourceReceipt!,executed.StockReceipt,"EXECUTED");
        var first=Guid.NewGuid();
        var original=await f.Call("outcome",body,useId,first);
        Assert.Equal("EXECUTED",original.GetProperty("state").GetString());
        var action=await c.Draft(c.Ten());
        var fence=await c.Drain(action);
        Assert.Equal(pick.UseRequestKey,Assert.Single(fence.GetProperty("pendingUseKeys").EnumerateArray()).GetString());
        await RsvError("USE_OUTCOME_UNKNOWN",()=>f.Plan(action,"3"));

        var key=pick.UseRequestKey;
        var current=c.Source.Close(pick,picked.Operation);
        var evidence=c.Source.Dispositions[key];
        var leg=pick.Legs[0];
        var shifted=leg with {Spans=[leg.Spans[0] with {From=Text(1),To=Text(1+Size(leg.Spans[0]))}]};
        async Task Pending()
        {
            var proof=await f.Call("proof",id:action);
            Assert.False(proof.GetProperty("complete").GetBoolean());
            Assert.Equal(key,Assert.Single(proof.GetProperty("pendingUseKeys").EnumerateArray()).GetString());
        }
        c.Source.Dispositions.Clear();
        await Pending();
        foreach(var invalid in new[]{
            evidence with {Reference=evidence.Reference with {Owner="MAT"}},
            evidence with {Reference=evidence.Reference with {Version="2"}},
            evidence with {Execution=pick with {Legs=[]}},
            evidence with {Scope=evidence.Scope with {MemberDigest=new string('b',64)}},
            evidence with {Execution=pick with {Legs=[shifted]}},
            evidence with {Execution=pick with {ExecutionIdentity=pick.ExecutionIdentity with {Version="2"}}},
            evidence with {SourceReceipt=evidence.SourceReceipt with {Digest=new string('e',64)}},
            evidence with {StockReceipt=evidence.StockReceipt with {Version="2"}},
            evidence with {Validity=evidence.Validity with {ValidTo=DateTimeOffset.UnixEpoch.AddDays(1)}},
            evidence with {Current=false}})
        {
            c.Source.Dispositions[key]=invalid;
            await Pending();
        }
        c.Source.Dispositions[key]=evidence;
        var changed=evidence.SourceReceipt with {Version="2"};
        c.Source.Facts[key]=current with {SourceReceipt=changed};
        c.Source.Dispositions[key]=evidence with {SourceReceipt=changed};
        await Pending();
        await f.AssertStock(30);

        c.Source.Facts[key]=current;
        c.Source.Dispositions[key]=evidence;
        var complete=await f.Call("proof",id:action);
        Assert.True(complete.GetProperty("complete").GetBoolean());
        Assert.Equal(fence.GetProperty("gateRevision").GetString(),complete.GetProperty("gateRevision").GetString());
        var outcome=Assert.Single(complete.GetProperty("outcomes").EnumerateArray());
        Assert.Equal("EXECUTED_DISPOSITIONED",outcome.GetProperty("outcome").GetString());
        Assert.Equal(Element(evidence.Reference).GetRawText(),outcome.GetProperty("disposition").GetRawText());
        var prepared=await f.Prepare(action,await f.Plan(action,"3"));
        var calls=0;
        c.Source.Observe=(_,op)=>{
            if(op=="commit" && ++calls==2)c.Source.Dispositions[key]=evidence with {Current=false};
            return Task.CompletedTask;
        };
        var command=Guid.NewGuid();
        await RsvError("USE_OUTCOME_UNKNOWN",()=>f.Commit(action,prepared,command));
        Assert.Equal(2,calls);
        await f.AssertStock(30);
        c.Source.Observe=null;
        c.Source.Dispositions[key]=evidence;
        var result=await f.Commit(action,prepared,command);
        Assert.Equal(result.GetRawText(),(await f.Commit(action,prepared,command)).GetRawText());
        Assert.Equal(original.GetRawText(),(await f.Call("outcome",body,useId,first)).GetRawText());
        Assert.Equal(original.GetRawText(),(await f.Call("useRead",id:useId)).GetRawText());
        Assert.Equal(Text(10),(await c.View()).GetProperty("amounts").GetProperty("releasedNet").GetString());
        await f.AssertStock(20);
        var ranges=await StockControlRangesV1.Read(h.Db,c.Ten().Spans![0],default);
        Assert.NotEmpty(ranges);
        Assert.All(ranges,x=>Assert.Equal(hold.Subject,Assert.Single(x.Current).Subject));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_use_owner_channels_no_double_count_and_disjoint_claim_untouched()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,allocate:true,first:"30",second:"30");
        var f=c.F;
        foreach(var (producer,action) in new[]{("IN","MOVE"),("OUT","SHIP"),("TRANSFER","MOVE"),("MAT","CONSUME")})
        {
            var use=await c.Intent(action,producer,legs:1);
            var view=await f.Call("use",use);
            Assert.Equal(use.ExecutionIdentity.Id,view.GetProperty("executionIdentity").GetProperty("id").GetString());
            c.Source.Close(use);
        }
        await f.AssertStock(30);
        f.Authority.Start=30;
        f.Authority.RequestNo="R-other";
        var another=await f.Run((await f.Register()).GetProperty("requestId").GetGuid());
        var other=another.GetProperty("reservationId").GetGuid();
        var original=(await f.Call("reservation",id:other)).GetProperty("amounts").GetRawText();
        var a=await c.Draft(c.Ten());
        var prep=await c.Freeze(a,"2");
        Assert.Equal(4,(await f.Call("proof",id:a)).GetProperty("outcomes").GetArrayLength());
        await f.Commit(a,prep);
        Assert.Equal(original,(await f.Call("reservation",id:other)).GetProperty("amounts").GetRawText());
        await f.AssertStock(50);
    }
}
