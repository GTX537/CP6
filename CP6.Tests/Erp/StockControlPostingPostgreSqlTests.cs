using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class SimulatedControl(StockActionDefinitionV1 definition,Guid subject,Guid binding,
        FulfilmentRefV1 grant,string ceiling,ReturnStockDimensionsV1 dimensions,Guid pool,
        Guid originalCommand,StockReleaseProtectionV1? releaseProtection=null,string mode="DEMO") : IStockControlSourceV1
    {
        public Task<StockControlAdmissionV1?> ReadAsync(CP6Context db,OperationsAccessV1 actor,StockSourceCanonicalV1 locator,
            bool forUpdate,CancellationToken ct)=>Task.FromResult<StockControlAdmissionV1?>(locator!=definition.Locator ? null :
                new(new(db,db.Database.CurrentTransaction!,db.CurrentTenantId,actor.ActorId,definition),subject,binding,ScopeEnvironment,mode,grant,
                    ceiling,dimensions.BaseUomRef,new Dictionary<Guid,ReturnStockDimensionsV1>{{pool,dimensions}},releaseProtection,originalCommand));
        public Task<bool> CanReadAsync(CP6Context db,OperationsAccessV1 reader,StockControlReceiptV1 original,CancellationToken ct)
            =>Task.FromResult(original.Subject==subject);
        public Task RequireFinalAsync(CP6Context db,OperationsAccessV1 current,StockControlAdmissionV1 admitted,
            StockControlReceiptV1 result,CancellationToken ct)
        {
            Assert.Same(admitted.Source.Transaction,db.Database.CurrentTransaction);
            Assert.Equal(definition.ActionRef,result.Authority);
            return Task.CompletedTask;
        }
    }

    private static async Task<StockControlReceiptV1> ReservePostedRange(Harness h,ReturnStockDimensionsV1 dimensions,
        string left,string right,string? grantQuantity=null,Action<IStockControlSourceV1>? captureSource=null,Guid? postedRoot=null)
    {
        await EngineeringAction(h,"wms-stock","edit");
        if (!await h.Db.Database.SqlQueryRaw<bool>("""SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.environment) AS "Value" """).SingleAsync())
            await RegisterScope(h);
        var pool=await h.Db.Stocks.AsNoTracking().SingleAsync(s=>s.LocationCd=="RMA-Q");
        var root=postedRoot??await h.Db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT r.root_id AS "Value" FROM cp6_stock_return_v1.root_receipts r
            JOIN cp6_stock_return_v1.movement_sequences m USING(tenant_id,movement_id)
            WHERE r.tenant_id={h.Tenant} AND m.pool_id={pool.Id}
            """).SingleAsync();
        var revision=await h.Db.Database.SqlQuery<long>($"""
            SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences WHERE tenant_id={h.Tenant} AND pool_id={pool.Id}
            """).SingleAsync();
        var subject=Guid.NewGuid();
        var key=subject.ToString("D");
        var producer="SIMULATED-RESERVATION";
        var reference=new FulfilmentRefV1(producer,key,"1",RmaFormalStoreV1.Digest(key));
        var quantity=grantQuantity??RmaRangeSetV1.Text(StockRmaPostingV1.Number(right)-StockRmaPostingV1.Number(left));
        var wire=new ReturnStockWireSourceV1(producer,"DEMAND",key,key,key,"1");
        var use=new ReturnStockUseV1("RESERVE",dimensions.OriginPurposeRef,reference,null);
        var input=JsonSerializer.SerializeToElement(new { reservationKey=key,source=wire,sourceGrantRef=reference,requestedUse=use,
            poolId=pool.Id,expectedPoolRevision=revision.ToString(CultureInfo.InvariantCulture),grantedQuantity=quantity,
            baseUomRef=dimensions.BaseUomRef,backing=new[]{new ReturnStockSpanV1(root,left,right)},reason="模拟已批准需求占用" },RmaJson);
        var request=new StockActionInputV1("CLAIM_CREATE",null,input);
        var business=StockQuantityActionV1.Project(request,true);
        var definition=new StockActionDefinitionV1("STK-SOURCE-ACTION-1",new(producer,key),request.WriteKind,reference,
            new("RESERVATION_KEY",key),business,StockPostingBusinessV1.Digest(business),new("SITE",reference,reference.Digest),"AUTHORIZED");
        var source=new SimulatedControl(definition,subject,Guid.NewGuid(),reference,quantity,dimensions,pool.Id,subject);
        captureSource?.Invoke(source);
        var owner=FormalRmaAuthority(h); var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        return await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,(a,t)=>
            stock.ApplySourceActionWithinOwnerAsync(a,source,definition.Locator,request,subject,t),default);
    }
    [CurrentPermissionPostgresFact]
    public async Task StockPosting_control_source_exact_claim_hold_transitions_and_cas()
    {
        await using var h=await Seed();
        var f=await PhysicalReturnSetup(h,false);
        var work=await PreparePhysical(f,"0","1");
        await f.Owner.CommitPhysicalReturnAsync(f.Approval.Application.ApplicationId,work.Work.WorkId,Guid.NewGuid(),PhysicalAction(work));
        var dimensions=f.Case.Dimensions;
        var receipt=await ReservePostedRange(h,dimensions,"0","0.25","0.5");
        var claim=receipt.Subject; var pool=receipt.Pools.Single().PoolId; var root=receipt.Changes.Single().Span.RootId;
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        ReturnStockSpanV1[] Range(string from,string to)=>[new(root,from,to)];
        async Task<StockControlReceiptV1> Change(string kind,Guid subject,long revision,ReturnStockSpanV1[] spans,
            string amount,Guid? allocation=null,ReturnStockSpanV1[]? replacement=null,bool executionUnknown=false)
        {
            var action=Guid.NewGuid(); var key=action.ToString("D"); var producer="SIMULATED-RESERVATION";
            var basis=new FulfilmentRefV1(producer,key,"1",RmaFormalStoreV1.Digest(key));
            var water=await h.Db.Database.SqlQuery<long>($"""
                SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences WHERE tenant_id={h.Tenant} AND pool_id={pool}
                """).SingleAsync();
            var expected=new[]{new ReturnStockPoolVersionV1(pool,water.ToString(CultureInfo.InvariantCulture))};
            var rev=revision.ToString(CultureInfo.InvariantCulture);
            var input=new Dictionary<string,object?> {["expectedPools"]=expected,["reason"]="有来源的数量动作"};
            if (kind=="HOLD_PLACE")
            {
                input["kind"]="LOCAL_HOLD";input["authorityRef"]=basis;input["spans"]=spans;
                input["source"]=new ReturnStockWireSourceV1(producer,"CONTROL",key,key,key,"1");
            }
            else if (kind=="HOLD_RELEASE")
            { input["expectedRevision"]=rev;input["releaseAuthorityRef"]=basis;input["spans"]=spans; }
            else
            {
                input["expectedClaimRevision"]=rev;input["sourceActionRef"]=basis;input["quantity"]=amount;
                if (kind=="CLAIM_REBIND")
                { input["oldSpans"]=spans;input["newSpans"]=replacement;input["baseUomRef"]=dimensions.BaseUomRef; }
                else input["spans"]=spans;
                if (kind=="CLAIM_ALLOCATE") input["allocationKey"]=key;
                if (kind=="CLAIM_PICK") {input["allocationId"]=allocation;input["pickExecutionRef"]=basis;}
            }
            var request=new StockActionInputV1(kind,kind=="HOLD_PLACE" ? null : subject,JsonSerializer.SerializeToElement(input,RmaJson));
            var business=StockQuantityActionV1.Project(request,true);
            var definition=new StockActionDefinitionV1("STK-SOURCE-ACTION-1",new(producer,key),kind,basis,
                new(kind switch {"HOLD_PLACE"=>"CONTROL_REQUEST","HOLD_RELEASE"=>"RESTRICTION",_=>"CLAIM"},
                    kind=="HOLD_PLACE" ? key : subject.ToString("D")),business,StockPostingBusinessV1.Digest(business),new("SITE",basis,basis.Digest),"AUTHORIZED");
            // 模拟需求 Owner 在隔离库给出本次动作的完整执行闭合证据。
            var protection=kind is "CLAIM_RELEASE" or "CLAIM_REBIND" or "HOLD_RELEASE"
                ? new StockReleaseProtectionV1(subject,revision,basis,true,
                    executionUnknown ? [new("SIMULATED-SHIP","unconfirmed")] : [])
                : null;
            var provider=new SimulatedControl(definition,subject,action,basis,"1",dimensions,pool,action,protection);
            Task<StockControlReceiptV1> RunWithKey(Guid key)=>owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,
                (a,t)=>stock.ApplySourceActionWithinOwnerAsync(a,provider,definition.Locator,request,key,t),default);
            Task<StockControlReceiptV1> Run()=>owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,
                (a,t)=>stock.ApplySourceActionWithinOwnerAsync(a,provider,definition.Locator,request,action,t),default);
            if (executionUnknown)
                Assert.Equal("STOCK_ORIGINAL_COMMAND_REQUIRED",
                    (await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>RunWithKey(Guid.NewGuid()))).Message);
            var first=await Run();
            Assert.Equal(FormalJson(first),FormalJson(await Run()));
            var recovered=await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
                (a,t)=>stock.ReadSourceActionWithinOwnerAsync(a,provider,action,t),default);
            Assert.Equal(FormalJson(first),FormalJson(recovered));
            return first;
        }
        Assert.Equal("0.25",receipt.Unbacked);
        receipt=await Change("CLAIM_BACKING",claim,1,Range("0.25","0.5"),"0.25");
        Assert.Equal("0",receipt.Unbacked);
        var allocated=await Change("CLAIM_ALLOCATE",claim,2,Range("0","0.25"),"0.25");
        var binding=allocated.Changes.Single(c=>c.Change==1).Control.Binding;
        var picked=await Change("CLAIM_PICK",claim,3,Range("0","0.25"),"0.25",binding);
        Assert.Equal("PICKED",picked.Changes.Single(c=>c.Change==1).Control.State);
        var hold=Guid.NewGuid();
        await Change("HOLD_PLACE",hold,0,Range("0.3","0.4"),"0.1");
        Assert.Equal("STOCK_RELEASE_EXECUTION_UNKNOWN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            Change("HOLD_RELEASE",hold,1,Range("0.3","0.4"),"0.1",executionUnknown:true))).Message);
        Assert.Equal("STOCK_RANGE_RESTRICTED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            Change("CLAIM_ALLOCATE",claim,4,Range("0.3","0.4"),"0.1"))).Message);
        await Change("HOLD_RELEASE",hold,1,Range("0.3","0.4"),"0.1");
        await Change("CLAIM_REBIND",claim,4,Range("0.3","0.4"),"0.1",replacement:Range("0.5","0.6"));
        Assert.Equal("STOCK_RELEASE_EXECUTION_UNKNOWN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            Change("CLAIM_RELEASE",claim,5,Range("0.5","0.6"),"0.1",executionUnknown:true))).Message);
        Assert.Equal(0.5m,await h.Db.Stocks.Where(s=>s.Id==pool).Select(s=>s.AllocatedQty).SingleAsync());
        await Change("CLAIM_RELEASE",claim,5,Range("0.5","0.6"),"0.1");
        var cut=await StockCommittedCutV1.Capture(h.Db,default);
        var balance=Assert.IsType<StockClaimBalanceV1>(await StockClaimBalanceV1.Read(h.Db,claim,cut,default));
        Assert.Equal(0.5m,balance.Granted);
        Assert.Equal(0.4m,balance.OpenBacked);
        Assert.Equal(0.25m,balance.PickedNotIssued);
        Assert.Equal(0.1m,balance.ReleasedNet);
        Assert.Equal(balance.Granted,balance.Unbacked+balance.OpenBacked+balance.ConsumedNet+balance.ReleasedNet);
        Assert.Equal(0.4m,await h.Db.Stocks.Where(s=>s.Id==pool).Select(s=>s.AllocatedQty).SingleAsync());
        Assert.Equal("STOCK_ACTION_VERSION_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            Change("CLAIM_RELEASE",claim,5,Range("0.45","0.46"),"0.01"))).Message);
        var blocked=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            Change("CLAIM_REBIND",claim,6,Range("0.4","0.5"),"0.1",replacement:Range("0","0.1")));
        Assert.Equal("STOCK_RANGE_UNAVAILABLE",blocked.Message);
        Assert.Equal(6L,await StockQuantityControlV1.CurrentRevision(h.Db,claim,default));
        await Change("CLAIM_REBIND",claim,6,Range("0.4","0.5"),"0.1",replacement:Range("0.45","0.55"));
        Assert.Equal(0.4m,await h.Db.Stocks.Where(s=>s.Id==pool).Select(s=>s.AllocatedQty).SingleAsync());
    }
}
