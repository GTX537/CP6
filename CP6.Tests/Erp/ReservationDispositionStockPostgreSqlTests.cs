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
    private sealed class DownstreamSource(SimulatedQuantitySource inner,IReservationDispositionAuthorityV1 authority)
        : IStockQuantitySourceV1,IReservationUseParticipantV1
    {
        public IReservationDispositionAuthorityV1 ReservationAuthority=>authority;
        public IStockCapacityGroupSourceV1? CapacityGroups=>inner.CapacityGroups;
        public string Producer=>inner.Producer;
        public Task<StockPostingAuthorityV1?> ReadPlanAsync(CP6Context db,OperationsAccessV1 reader,ReturnStockPlanRefV1 intent,CancellationToken ct)
            =>inner.ReadPlanAsync(db,reader,intent,ct);
        public Task<StockPostingAuthorityV1?> HoldCurrentAsync(CP6Context db,OperationsAccessV1 actor,ReturnStockPlanRefV1 intent,CancellationToken ct)
            =>inner.HoldCurrentAsync(db,actor,intent,ct);
        public Task<bool> CanReadOriginalAsync(CP6Context db,OperationsAccessV1 reader,StockPostingOriginalV1 original,CancellationToken ct)
            =>inner.CanReadOriginalAsync(db,reader,original,ct);
        public Task<StockSourceClosureV1?> HoldClosureAsync(CP6Context db,OperationsAccessV1 actor,ReturnStockPlanRefV1 intent,
            FulfilmentRefV1 decision,CancellationToken ct)=>inner.HoldClosureAsync(db,actor,intent,decision,ct);
        public Task RequireFinalAsync(CP6Context db,OperationsAccessV1 actor,StockPostingAuthorityV1 admitted,ReturnStockResponseV1 result,CancellationToken ct)
            =>inner.RequireFinalAsync(db,actor,admitted,result,ct);
    }

    private static async Task<StockReservationRowV1> FirstRow(ReleaseCase c)
    {
        var h=c.F.H;
        return await FormalRmaAuthority(h).ExecuteAsync(OperationsOwnerV1.Stock,"query",false,async (actor,t)=>
            (await StockReservationPoolV1.Capture(h.Db,actor,c.F.Authority.Source.Dimensions,t)).Members.Single(x=>x.RowId==c.F.Rows[0]),default);
    }

    private static async Task<ReturnStockResponseV1> ConsumeUse(ReleaseCase c,RsvUseInput input)
    {
        var h=c.F.H;
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        var provider=new SimulatedQuantitySource();
        var domain=await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,(actor,t)=>
            StockReservationPoolV1.Capture(h.Db,actor,c.F.Authority.Source.Dimensions,t),default);
        var execution=input.ExecutionIdentity.Id;
        var cmd=Guid.NewGuid();
        FulfilmentRefV1 Ref(string name)=>SimulatedDisposition.Reference(provider.Producer,execution+"/"+name);
        var source=new ReturnStockWireSourceV1(provider.Producer,"APPROVED",execution,"1",execution,"1");
        var use=new ReturnStockUseV1(input.Action,domain.Domain.OriginPurposeRef,null,null);
        var parts=new List<ReturnStockPartV1>();
        var lines=new List<object>();
        var facts=new List<StockPostingLineAuthorityV1>();
        var versions=new List<ReturnStockPoolVersionV1>();
        foreach(var leg in input.Legs)
        {
            var spans=leg.Spans;
            var row=domain.Members.Single(m=>m.Roots.Contains(spans[0].RootId));
            var pool=await h.Db.Stocks.AsNoTracking().SingleAsync(x=>x.Id==row.RowId);
            var d=row.Dimensions;
            var unit=d.BaseUomRef;
            var lineKey=execution+"-"+lines.Count;
            var allowance=Ref("allowance/"+lines.Count);
            object destination=input.Action=="SHIP"?new {kind="EXTERNAL",custodyReceiptRef=Ref("custody")}:
                new {kind="CONSUMED",consumptionRef=Ref("consumption")};
            var line=new {clientLineKey=lineKey,inputQuantity=leg.Quantity,sourceUse=new ReturnStockSourceUseV1(source,allowance,unit,null),
                sourcePlace=new ReturnStockPlaceV1("LOCATION",row.WarehouseId,row.LocationId),destination,spans,
                reservationMode="CONSUME_OWN_CLAIM",claimSpends=new[]{new {input.ClaimId,input.ExpectedClaimRevision,leg.BindingId,spans}},
                freeIssueAuthority=(FulfilmentRefV1?)null};
            lines.Add(line);
            parts.Add(new(lineKey,source,new(provider.Producer,lineKey,input.Action),leg.Quantity,unit,
                leg.Quantity,unit,allowance,StockPostingBusinessV1.Line(line)));
            versions.Add(new(row.RowId,row.Revision));
            facts.Add(new(lineKey,d,pool.ProductCd,pool.LotNo,pool.OwnerCd,allowance,unit,leg.Quantity,use,Ref("purpose"),Ref("quality"),
                "RELEASED",null,null,[new(c.Claim,leg.BindingId,input.ExpectedClaimRevision,spans,"ALLOCATED")],
                [new(row.WarehouseId,row.LocationId,d.SiteId,Ref("site"))]));
        }
        var manifest=new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1",source,input.Action,use.Action,DateTimeOffset.UnixEpoch,
            parts.ToArray(),input.SourceDecisionRef,c.F.Authority.Scope);
        var wire=Element(new {kind=input.Action,lines});
        var request=new ReturnStockPlanRequestV1(source,Ref("manifest") with {Digest=RmaFormalStoreV1.Digest(manifest)},
            manifest.OccurredAt,use,versions.ToArray(),wire,"隔离模拟源的真实消费");
        var plan=new ReturnStockPlanRefV1(cmd,"1",RmaFormalStoreV1.Digest(request));
        provider.Plans.Add(cmd,new(new(h.Tenant,h.User,ScopeEnvironment,"DEMO",null!,Guid.NewGuid()),plan,
            new(provider.Producer,execution),manifest,request,input.SourceDecisionRef,
            facts.ToArray(),new Dictionary<FulfilmentRefV1,StockPostingConversionV1>()));
        return await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,(actor,t)=>
            stock.PostSourceWithinOwnerAsync(actor,new DownstreamSource(provider,c.Source),plan,cmd,t),default);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_one_ship_two_allocations_40_spent_only_remaining_60_can_stop()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,first:"40",second:"60",total:"100");
        var f=c.F;
        await f.Run(c.Reservation,Allocate,"1","40");
        await f.Run(c.Reservation,Allocate,"2","60");
        var use=await c.Intent("SHIP","SIMULATED-STOCK-SOURCE","3");
        Assert.Equal(2,use.Legs.Select(x=>x.AllocationId).Distinct().Count());
        use=c.Source.Sign(use with {Legs=use.Legs.Select(leg=>leg with {Quantity=Text(20),
            Spans=[leg.Spans.Single() with {To=Text(20)}]}).ToArray()});
        await f.Call("use",use);
        var receipt=await ConsumeUse(c,use);
        Assert.Equal("SUCCEEDED",receipt.Status);
        var selection=new RsvSelection("BACKED",Text(60),f.Spans.Select(x=>x with {From=Text(20),To=Text(Qty(x.To))}).ToArray(),null);
        var change=c.Source.Permit(selection,"cancel-remainder","CANCEL_UNFULFILLED");
        var stop=await f.Call("cancel",new {selection,changeRef=change,reason="只取消剩余六十"},c.Reservation);
        Assert.Empty(stop.GetProperty("uses").EnumerateArray());
        var details=await c.View();
        Assert.Equal(Text(40),details.GetProperty("amounts").GetProperty("consumedNet").GetString());
        Assert.Equal(Text(60),details.GetProperty("amounts").GetProperty("openBacked").GetString());
        Assert.Equal(2,details.GetProperty("consumedDemand").GetArrayLength());
        await RsvError("CONSUMED_NOT_RELEASABLE",()=>c.Draft(c.Ten()));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_consumed_25_cancel_35_release_only_B10_and_keep_original_60()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,allocate:true,first:"40",second:"60",total:"60");
        var f=c.F;
        var use=await c.Intent("CONSUME","SIMULATED-STOCK-SOURCE",legs:1);
        var leg=use.Legs[0];
        use=c.Source.Sign(use with {Legs=[leg with {Quantity=Text(25),Spans=[leg.Spans[0] with {To=Text(25)}]}]});
        await RsvError("USE_REGISTRATION_REQUIRED",()=>ConsumeUse(c,use));
        var recorded=await f.Call("use",use);
        var receipt=await ConsumeUse(c,use);
        var executed=c.Source.Close(use,receipt.OperationId);
        await f.Call("outcome",new {expectedUseRevision="1",sourceReceipt=executed.SourceReceipt,
            stockReceipt=executed.StockReceipt,outcome="EXECUTED"},recorded.GetProperty("useId").GetGuid());
        await RsvError("CONSUMED_NOT_RELEASABLE",()=>c.Draft(c.Ten(),"consumed"));
        var view=await c.View();
        Assert.Equal(Text(35),view.GetProperty("amounts").GetProperty("openBacked").GetString());
        var cancel=new RsvSelection("BACKED",Text(35),[f.Spans[0] with {From=Text(25),To=Text(40)},
            f.Spans[1] with {From=Text(0),To=Text(20)}],null);
        var cancelRef=c.Source.Permit(cancel,"cancel","CANCEL_UNFULFILLED",new RsvRange(Text(25),Text(60)));
        await f.Call("cancel",new {selection=cancel,changeRef=cancelRef,reason="仅停止未履约段"},c.Reservation);
        var a=await c.Draft(c.Ten(1));
        await f.Commit(a,await c.Freeze(a,"3"));
        view=await c.View();
        Assert.Equal(Text(60),view.GetProperty("originalOutcome").GetProperty("acceptedQuantity").GetString());
        Assert.Equal(Text(25),view.GetProperty("amounts").GetProperty("consumedNet").GetString());
        Assert.Equal(Text(25),view.GetProperty("amounts").GetProperty("openBacked").GetString());
        Assert.Equal(Text(10),view.GetProperty("amounts").GetProperty("releasedNet").GetString());
        var rows=await h.Db.Stocks.AsNoTracking().Where(x=>f.Rows.Contains(x.Id)).ToArrayAsync();
        Assert.Equal((75m,25m,50m),(rows.Sum(x=>x.PhysicalQty),rows.Sum(x=>x.AllocatedQty),rows.Sum(x=>x.AvailableQty)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_cancel_holds_gate_against_concurrent_ship_then_release_only_50_of_60()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,allocate:true,first:"10",second:"50",total:"60");
        var f=c.F;
        var use=await c.Intent("SHIP","SIMULATED-STOCK-SOURCE",legs:1);
        Assert.Equal(Text(10),use.Legs.Single().Quantity);
        await f.Call("use",use);
        var all=new RsvSelection("BACKED",Text(60),f.Spans,null);
        var change=c.Source.Permit(all,"cancel-all","CANCEL_UNFULFILLED");
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        c.Source.Observe=async (_,op)=>{
            if(op=="cancel" && entered.TrySetResult())await resume.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var second=c with {F=f with {H=h with {Db=peer}}};
        var cancellation=f.Call("cancel",new {selection=all,changeRef=change,reason="停止余六十"},c.Reservation);
        await Task.WhenAny(entered.Task,cancellation).WaitAsync(TimeSpan.FromSeconds(30));
        if(cancellation.IsCompleted)await cancellation;
        Assert.True(entered.Task.IsCompletedSuccessfully);
        var issue=ConsumeUse(second,use);
        try
        {
            // 两个独立连接竞争同一数量图；须观察到第二条连接在等本次取消持有的锁。
            await using var observer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
            var blocker=((Npgsql.NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
            var until=DateTime.UtcNow.AddSeconds(15);
            var waiting=false;
            while(!waiting && !issue.IsCompleted && DateTime.UtcNow<until)
            {
                waiting=await observer.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM pg_stat_activity WHERE datname=current_database()
                        AND {blocker}=ANY(pg_blocking_pids(pid))) AS "Value"
                    """).SingleAsync();
                if(!waiting)await Task.Delay(25);
            }
            Assert.True(waiting);
        }
        finally {resume.TrySetResult();}
        var stopped=await cancellation;
        Assert.Single(stopped.GetProperty("uses").EnumerateArray());
        await RsvError("USE_FENCED",()=>issue);
        var parent=await c.Draft(all,"whole");
        await c.Drain(parent);
        await RsvError("USE_OUTCOME_UNKNOWN",()=>f.Plan(parent,"2"));
        var independent=await c.Draft(new("BACKED",Text(50),[f.Spans[1]],null),"remaining-50");
        await f.Commit(independent,await c.Freeze(independent,"2"));
        var view=await c.View();
        Assert.Equal("PENDING",view.GetProperty("dispositionState").GetString());
        Assert.Equal(Text(50),view.GetProperty("amounts").GetProperty("releasedNet").GetString());
        Assert.Equal(Text(10),view.GetProperty("amounts").GetProperty("openBacked").GetString());
        await f.AssertStock(10);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_back_across_roots_keeps_demand_order_after_middle_release_and_tail_stop()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,logical:true,first:"5",second:"25");
        var f=c.F;
        var middle=new RsvSelection("UNBACKED",Text(10),null,[new(Text(10),Text(20))]);
        var a=await c.Draft(middle);
        await f.Commit(a,await c.Freeze(a,"1"));
        var tail=new RsvSelection("UNBACKED",Text(10),null,[new(Text(20),Text(30))]);
        var change=c.Source.Permit(tail,"stop-tail","CANCEL_UNFULFILLED");
        await f.Call("cancel",new {selection=tail,changeRef=change,reason="保留已关闭尾段"},c.Reservation);
        await f.Run(c.Reservation,Back,"2","8");
        var view=await c.View();
        var map=view.GetProperty("openDemand").Deserialize<RsvMap[]>(RmaJson)!;
        Assert.Equal(new[]{new RsvRange(Text(0),Text(5)),new RsvRange(Text(5),Text(8))},
            map.Where(m=>m.Span!=null).Select(m=>m.Demand));
        Assert.Equal(new[]{new RsvRange(Text(8),Text(10)),new RsvRange(Text(20),Text(30))},
            map.Where(m=>m.Span==null).Select(m=>m.Demand));
        await RsvError("USE_FENCED",()=>f.Run(c.Reservation,Back,"3","3"));
        await f.AssertStock(8);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1008_cancel_wins_old_issue_and_unknown_does_not_block_other_scope()
    {
        await using var h=await Seed();
        var c=await ReleaseSetup(h,allocate:true);
        var f=c.F;
        var use=await c.Intent("SHIP","SIMULATED-STOCK-SOURCE",legs:1);
        await f.Call("use",use);
        var sel=new RsvSelection("BACKED",Text(30),use.Legs[0].Spans.Concat([f.Spans[1] with {From=Text(0),To=Text(15)}]).ToArray(),null);
        var change=c.Source.Permit(sel,"cancel","CANCEL_UNFULFILLED");
        await f.Call("cancel",new {selection=sel,changeRef=change,reason="核实原发料"},c.Reservation);
        await RsvError("USE_FENCED",()=>ConsumeUse(c,use));
        var blocked=await c.Draft(c.Ten(),"pending");
        await c.Drain(blocked);
        await RsvError("USE_OUTCOME_UNKNOWN",()=>f.Plan(blocked,"2"));
        var safe=await c.Draft(c.Ten(1),"independent");
        await f.Commit(safe,await c.Freeze(safe,"2"));
        Assert.Equal("PENDING",(await c.View()).GetProperty("dispositionState").GetString());
        await f.AssertStock(20);
    }
}
