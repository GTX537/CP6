using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task StockClaim_native_consumption_spends_only_its_own_binding_and_preserves_the_other_claim()
    {
        await using var h = await Seed();
        var f = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        await EngineeringAction(h, "wms-stock", "edit");
        if (!await h.Db.Database.SqlQueryRaw<bool>(
            """SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.environment) AS "Value" """).SingleAsync())
            await RegisterScope(h);
        var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(w => w.WarehouseCd == "W01");
        var location = await h.Db.Locations.AsNoTracking().SingleAsync(l =>
            l.WarehouseCd == "W01" && l.LocationCd == "RMA-Q");
        var owner = FormalRmaAuthority(h);
        var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: owner);
        var provider = new SimulatedQuantitySource();
        var dimensions = f.Case.Dimensions;
        var originalLine = await h.Db.OutboundOrderDetails.AsNoTracking().SingleAsync(d => d.Id == Guid.Parse(f.Case.ShipmentLineId));
        var sandbox = Guid.NewGuid();
        var received = await ReceiveEligibleStock();
        var root = Assert.Single(received.Result!.Roots).RootId;
        var claimA = await ReservePostedRange(h, dimensions, "0", "30", postedRoot: root);
        var claimB = await ReservePostedRange(h, dimensions, "30", "40", postedRoot: root);
        var pool = await h.Db.Stocks.AsNoTracking().SingleAsync(p => p.Id == claimA.Pools.Single().PoolId);
        var bindingA=claimA.Changes.Single().Control.Binding;
        var issueRevision="1";
        var issueState="RESERVED";
        ReturnStockPlanRefV1? issuedPlan=null;
        var restrictions = new SimulatedRestrictionCoverage(root);
        var availability = new StockOperationsService(h.Db, owner, null, restrictions);
        StockAvailabilityV1? duringConsume = null;

        Task<StockControlReceiptV1> Handling(string kind,long revision,Guid? allocatedBinding)
        {
            var command=Guid.NewGuid();
            const string producer="SIMULATED-PICK";
            var locator=new StockSourceCanonicalV1(producer,command.ToString("D"));
            var basis=new FulfilmentRefV1(producer,locator.ExecutionKey,"1",RmaFormalStoreV1.Digest(locator));
            var input=new Dictionary<string,object?> {["expectedPools"]=claimB.Pools,["reason"]="模拟原拣货",
                ["expectedClaimRevision"]=revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["sourceActionRef"]=basis,["quantity"]="20",["spans"]=new[]{new ReturnStockSpanV1(root,"0","20")}};
            if (allocatedBinding is null) input["allocationKey"]=locator.ExecutionKey;
            else { input["allocationId"]=allocatedBinding; input["pickExecutionRef"]=basis; }
            var request=new StockActionInputV1(kind,claimA.Subject,JsonSerializer.SerializeToElement(input,RmaJson));
            var core=StockQuantityActionV1.Project(request,true);
            var definition=new StockActionDefinitionV1("STK-SOURCE-ACTION-1",locator,kind,basis,
                new("CLAIM",claimA.Subject.ToString("D")),core,StockPostingBusinessV1.Digest(core),
                new("SITE",basis,basis.Digest),"AUTHORIZED");
            var authority=new SimulatedControl(definition,claimA.Subject,command,basis,"30",dimensions,pool.Id,command);
            return owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,
                (access,ct)=>stock.ApplySourceActionWithinOwnerAsync(access,authority,locator,request,command,ct),default);
        }

        // 使用正式库存过账和明确的模拟免检决定。RMA 待检收货仍受待检门保护。
        Task<ReturnStockResponseV1> ReceiveEligibleStock()
        {
            const string kind = "RECEIPT";
            const string quantity = "100";
            var id = Guid.NewGuid();
            var lineKey = id.ToString("D");
            FulfilmentRefV1 Ref(string name) => new(provider.Producer, lineKey + "/" + name, "1", RmaFormalStoreV1.Digest(name));
            var source = new ReturnStockWireSourceV1(provider.Producer, "APPROVED", lineKey, "1", lineKey, "1");
            var allowance = Ref("allowance");
            var unit = dimensions.BaseUomRef;
            var use = new ReturnStockUseV1("RECEIVE", dimensions.OriginPurposeRef, null, null);
            var qa = Ref("explicit-skip");
            var site = Ref("site");
            var line = new
            {
                clientLineKey = lineKey,
                inputQuantity = quantity,
                sourceUse = new ReturnStockSourceUseV1(source, allowance, unit, null),
                dimensions,
                destination = new ReturnStockPlaceV1("LOCATION", warehouse.Id, location.Id),
                qualityBasis = new ReturnStockQualityV1("EXPLICIT_SKIP", qa),
            };
            var part = new ReturnStockPartV1(lineKey, source, new(provider.Producer, lineKey, kind), quantity, unit,
                quantity, unit, allowance, StockPostingBusinessV1.Line(line));
            var authority = Ref("decision");
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", source, kind, use.Action, DateTimeOffset.UnixEpoch,
                [part], authority, new("SIMULATED-SITE", site, site.Digest));
            var wire = JsonSerializer.SerializeToElement(new { kind, lines = new[] { line } }, RmaJson);
            var request = new ReturnStockPlanRequestV1(source, Ref("manifest") with { Digest = RmaFormalStoreV1.Digest(manifest) },
                manifest.OccurredAt, use, [], wire, "模拟完整免检来源");
            var plan = new ReturnStockPlanRefV1(id, "1", RmaFormalStoreV1.Digest(request));
            provider.Plans.Add(id, new(new(h.Tenant, h.User, ScopeEnvironment, "DEMO", null!, sandbox), plan,
                new(provider.Producer, lineKey), manifest, request, authority,
                [new(lineKey, dimensions, originalLine.ProductCd, dimensions.Lot.LotCode ?? "", null, allowance, unit, quantity, use,
                    Ref("purpose"), qa, "RELEASED", null, null, [],
                    [new(warehouse.Id, location.Id, dimensions.SiteId, site)])], new Dictionary<FulfilmentRefV1, StockPostingConversionV1>()));
            return owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true,
                (access, ct) => stock.PostSourceWithinOwnerAsync(access, provider, plan, id, ct), default);
        }

        Task<ReturnStockResponseV1> Consume(string quantity, string from, string to, bool readAvailability = false)
        {
            const string kind = "CONSUME";
            var id = Guid.NewGuid();
            var lineKey = id.ToString("D");
            FulfilmentRefV1 Ref(string name) => new(provider.Producer, lineKey + "/" + name, "1", RmaFormalStoreV1.Digest(name));
            var source = new ReturnStockWireSourceV1(provider.Producer, "APPROVED", lineKey, "1", lineKey, "1");
            var allowance = Ref("allowance");
            var unit = dimensions.BaseUomRef;
            var spans = new[] { new ReturnStockSpanV1(root, from, to) };
            var use = new ReturnStockUseV1("CONSUME", dimensions.OriginPurposeRef, null, null);
            var fromPlace = new ReturnStockPlaceV1("LOCATION", warehouse.Id, location.Id);
            var line = new
            {
                clientLineKey = lineKey,
                inputQuantity = quantity,
                sourceUse = new ReturnStockSourceUseV1(source, allowance, unit, null),
                sourcePlace = fromPlace,
                destination = new { kind = "CONSUMED", consumptionRef = Ref("consumption") },
                spans,
                reservationMode = "CONSUME_OWN_CLAIM",
                claimSpends = new[] { new { claimId = claimA.Subject, expectedClaimRevision = issueRevision, bindingId = bindingA, spans } },
                freeIssueAuthority = (FulfilmentRefV1?)null,
            };
            var part = new ReturnStockPartV1(lineKey, source, new(provider.Producer, lineKey, kind), quantity, unit,
                quantity, unit, allowance, StockPostingBusinessV1.Line(line));
            var authority = Ref("decision");
            var site = Ref("site");
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", source, kind, use.Action, DateTimeOffset.UnixEpoch,
                [part], authority, new("SIMULATED-SITE", site, site.Digest));
            var wire = JsonSerializer.SerializeToElement(new { kind, lines = new[] { line } }, RmaJson);
            var request = new ReturnStockPlanRequestV1(source, Ref("manifest") with { Digest = RmaFormalStoreV1.Digest(manifest) },
                manifest.OccurredAt, use, claimB.Pools, wire, "模拟批准消费准确 Claim");
            var plan = new ReturnStockPlanRefV1(id, "1", RmaFormalStoreV1.Digest(request));
            issuedPlan=plan;
            provider.Plans.Add(id, new(new(h.Tenant, h.User, ScopeEnvironment, "DEMO", null!, sandbox), plan,
                new(provider.Producer, lineKey), manifest, request, authority,
                [new(lineKey, dimensions, pool.ProductCd, pool.LotNo, pool.OwnerCd, allowance, unit, quantity, use,
                    Ref("purpose"), Ref("quality"), "RELEASED", null, null,
                    [new(claimA.Subject, bindingA, issueRevision, spans, issueState)],
                    [new(warehouse.Id, location.Id, dimensions.SiteId, site)])], new Dictionary<FulfilmentRefV1, StockPostingConversionV1>()));
            return owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, async (access, ct) =>
            {
                var posted = await stock.PostSourceWithinOwnerAsync(access, provider, plan, id, ct);
                if (readAvailability) duringConsume = await access.ReadStockAvailability(pool.Id, restrictions, ct);
                return posted;
            }, default);
        }

        Assert.Equal(1L,await StockQuantityControlV1.CurrentRevision(h.Db,claimA.Subject,default));
        Assert.Equal(1L,await StockQuantityControlV1.CurrentRevision(h.Db,claimB.Subject,default));
        var wrong = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume("10", "30", "40"));
        Assert.Equal("STOCK_CLAIM_BINDING_MISMATCH", wrong.Message);
        var allocated=await Handling("CLAIM_ALLOCATE",1,null);
        bindingA=allocated.Changes.Single(c=>c.Change==1).Control.Binding;
        await Handling("CLAIM_PICK",2,bindingA);
        issueRevision="3";
        issueState="PICKED";
        var beforeConsume = await availability.AvailabilityAsync(pool.Id);
        Assert.Equal(("100.00000000", "40.00000000", "55.00000000"),
            (beforeConsume.PhysicalQuantity, beforeConsume.OpenBacked, beforeConsume.FreeForNewClaim));
        var posted = await Consume("20", "0", "20", readAvailability: true);
        Assert.Equal("SUCCEEDED", posted.Status);
        var cut = await StockCommittedCutV1.Capture(h.Db, default);
        var a = Assert.IsType<StockClaimBalanceV1>(await StockClaimBalanceV1.Read(h.Db, claimA.Subject, cut, default));
        var b = Assert.IsType<StockClaimBalanceV1>(await StockClaimBalanceV1.Read(h.Db, claimB.Subject, cut, default));
        Assert.Equal((30m, 10m, 20m), (a.Granted, a.OpenBacked, a.ConsumedNet));
        Assert.Equal((10m, 10m, 0m), (b.Granted, b.OpenBacked, b.ConsumedNet));
        var current = await h.Db.Stocks.AsNoTracking().SingleAsync(p => p.Id == pool.Id);
        Assert.Equal((80m, 20m), (current.PhysicalQty, current.AllocatedQty));
        var afterConsume = await availability.AvailabilityAsync(pool.Id);
        Assert.Equal(("80.00000000", "20.00000000", "55.00000000"),
            (afterConsume.PhysicalQuantity, afterConsume.OpenBacked, afterConsume.FreeForNewClaim));

        var reversal = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            StockPostingLegsV1.Reverse(h.Db, posted.Result!.RelatedMovementIds,
                new ReturnStockOccurrenceV1("SIMULATED-CORRECTION", "no-restore", "CORRECTION_APPLY"),
                [new ReturnStockSpanV1(root, "0", "20")], default));
        Assert.Equal("STOCK_CORRECTION_CLAIM_RESTORE_UNPROVEN", reversal.Message);

        // 模拟专业 Owner 证明发料未发生。库存 Owner 按同一精确原组恢复实物和原 Claim。
        FulfilmentRefV1 Proof(string name)=>new(provider.Producer,name,"1",RmaFormalStoreV1.Digest(name));
        var locator=new StockSourceCanonicalV1(provider.Producer,"模拟纠正/精确原耗用");
        var correctionCommand=Guid.NewGuid();
        var correction=new StockClaimCorrectionV1(locator,correctionCommand,issuedPlan!,posted.OperationId,
            posted.Result!.RelatedMovementIds.Single(),claimA.Subject,bindingA,4,posted.Result.PoolVersions.Single(),
            new(root,"0","20"),Proof("已审批纠正"),Proof("恢复原预留"),Proof("来源执行已闭合"));
        provider.ClaimCorrection=correction with { RestoreClaimAuthority=correction.RestoreClaimAuthority with { Digest="" } };
        Task<ReturnStockResponseV1> Restore(StockSourceCanonicalV1 key,Guid command)=>
            owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,
                (access,ct)=>stock.ApplyClaimCorrectionWithinOwnerAsync(access,provider,key,command,ct),default);
        Assert.Equal("STOCK_CORRECTION_CLAIM_RESTORE_UNPROVEN",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Restore(locator,correctionCommand))).Message);
        provider.ClaimCorrection=correction;
        Assert.Equal("STOCK_ORIGINAL_COMMAND_REQUIRED",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Restore(locator,Guid.NewGuid()))).Message);
        var restored=await Restore(locator,correctionCommand);
        Assert.Equal(FormalJson(restored),FormalJson(await Restore(locator,correctionCommand)));
        var original=await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (access,ct)=>stock.ReadSourcePostingWithinOwnerAsync(access,provider,issuedPlan!,ct),default);
        Assert.Equal(FormalJson(posted),FormalJson(original));
        Assert.Equal(20m,(await StockClaimBalanceV1.Read(h.Db,claimA.Subject,cut,default))!.ConsumedNet);
        cut=await StockCommittedCutV1.Capture(h.Db,default);
        a=Assert.IsType<StockClaimBalanceV1>(await StockClaimBalanceV1.Read(h.Db,claimA.Subject,cut,default));
        b=Assert.IsType<StockClaimBalanceV1>(await StockClaimBalanceV1.Read(h.Db,claimB.Subject,cut,default));
        Assert.Equal((30m,30m,0m,0m,0m),(a.Granted,a.ReservedUnallocated,a.AllocatedUnpicked,a.PickedNotIssued,a.ConsumedNet));
        Assert.Equal((10m,10m,0m),(b.Granted,b.OpenBacked,b.ConsumedNet));
        current=await h.Db.Stocks.AsNoTracking().SingleAsync(p=>p.Id==pool.Id);
        Assert.Equal((100m,40m),(current.PhysicalQty,current.AllocatedQty));
        var competingLocator=locator with { ExecutionKey="模拟重复纠正/同一原耗用" };
        var competingCommand=Guid.NewGuid();
        provider.ClaimCorrection=correction with { Locator=competingLocator,Command=competingCommand, ClaimRevision=5,
            Pool=restored.Result!.PoolVersions.Single() };
        Assert.Equal("STOCK_CORRECTION_ALREADY_RESTORED",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Restore(competingLocator,competingCommand))).Message);
        provider.ClaimCorrection=null;
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
                (access,ct)=>stock.ReadSourceCommandWithinOwnerAsync(access,provider,correctionCommand,ct),default))).Status);
        Assert.Equal(beforeConsume, duringConsume);
        await CheckCorrectionHistory(h,dimensions,pool.Id,correction.OriginalMovement);
    }
}
