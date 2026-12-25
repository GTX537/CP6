using CP6.Core.Services.Wms.Reservations;
using Microsoft.EntityFrameworkCore.Storage;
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
    private sealed record Wp1007Fixture(Harness H, ReservationOwnerV1 Owner, SimulatedReservationAuthority Authority,
        Guid[] Rows, ReturnStockSpanV1[] Spans)
    {
        internal Task<JsonElement> Call(string operation, object? body = null, Guid id = default, Guid? command = null)
            => Owner.ExecuteAsync(operation, id, command ?? Guid.NewGuid(),
                JsonSerializer.SerializeToElement(body ?? new { }, RmaJson), default);
        internal Task<JsonElement> Register(Guid? key=null) => Call("register",
            new { sourceRequestRef=Authority.Reference, clientRegistrationKey=Guid.NewGuid() }, command:key);
        internal async Task<Guid> Draft(Guid id, string kind = "CREATE_CLAIM", string quantity = "30")
        {
            object input = kind=="CREATE_CLAIM"
                ? new {kind,requestId=id,clientActionKey=Guid.NewGuid(),reason="隔离验收"}
                : new {kind,reservationId=id,clientActionKey=Guid.NewGuid(),quantity,reason="隔离验收"};
            return (await Call("draft",input)).GetProperty("actionId").GetGuid();
        }
        internal Task<JsonElement> Plan(Guid action,string? claimRevision=null,ReturnStockSpanV1[]? manual=null) =>
            Call("plan",new {clientPlanKey=Guid.NewGuid(),expectedActionRevision="1",expectedClaimRevision=claimRevision,
                policyRef=(object?)null,manualSelection=manual},action);
        internal Task<JsonElement> Prepare(Guid action,JsonElement plan,object? approval=null) =>
            Call("prepare",new {planRef=plan.GetProperty("planRef"),expectedActionRevision="1",
                manualSelectionApproval=approval,reason="隔离验收"},action);
        internal Task<JsonElement> Commit(Guid action,JsonElement prepared,Guid? command=null) =>
            Call("commit",prepared.GetProperty("nextCommand").GetProperty("body"),action,command);
        internal async Task<JsonElement> Run(Guid id,string kind="CREATE_CLAIM",string? revision=null,string quantity="30")
        {
            var action=await Draft(id,kind,quantity);
            return await Commit(action,await Prepare(action,await Plan(action,revision)));
        }
        internal async Task AssertStock(decimal allocated)
        {
            var stocks=await H.Db.Stocks.AsNoTracking().Where(s=>Rows.Contains(s.Id)).ToArrayAsync();
            Assert.Equal(2,stocks.Length);
            var physical=Spans.Sum(RsvRules.Size);
            Assert.Equal((physical,allocated,physical-allocated),(stocks.Sum(s=>s.PhysicalQty),stocks.Sum(s=>s.AllocatedQty),stocks.Sum(s=>s.AvailableQty)));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_023_backed_only_one_create_for_same_lot_two_locations()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h);
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        Assert.Equal(request,(await f.Register()).GetProperty("requestId").GetGuid());
        var peer=DecisionActor(h,f.Authority.SecondActor);
        var peerOwner=FormalRmaAuthority(peer);
        var another=f with {H=peer,Owner=new(h.Db,peerOwner,
            new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:peerOwner),f.Authority)};
        Assert.Equal(request,(await another.Register()).GetProperty("requestId").GetGuid());
        var action=await f.Draft(request);
        Assert.Equal(action,await another.Draft(request));
        var plan=await f.Plan(action);
        Assert.Equal(2,plan.GetProperty("selectedSpans").GetArrayLength());
        var prepared=await f.Prepare(action,plan);
        await f.AssertStock(0m);
        var key=Guid.NewGuid();
        var result=await f.Commit(action,prepared,key);
        Assert.Equal("SUCCEEDED",result.GetProperty("status").GetString());
        var reservation=result.GetProperty("reservationId").GetGuid();
        Assert.Equal(result.GetRawText(),(await f.Commit(action,prepared,key)).GetRawText());
        Assert.Equal(result.GetRawText(),(await f.Commit(action,prepared)).GetRawText());
        await f.AssertStock(30m);
        var view=await f.Call("reservation",id:reservation);
        Assert.Equal(2,view.GetProperty("bindings").GetArrayLength());
        Assert.Equal("30.00000000",view.GetProperty("amounts").GetProperty("openBacked").GetString());
        await f.Run(reservation,"ALLOCATE_CLAIM","1");
        await f.AssertStock(30m);
        var updated=await f.Call("reservation",id:reservation);
        Assert.Equal("30.00000000",updated.GetProperty("amounts").GetProperty("allocatedUnpicked").GetString());
        Assert.All(updated.GetProperty("bindings").EnumerateArray(),b=>Assert.NotEqual(Guid.Empty,b.GetProperty("allocationId").GetGuid()));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1007_logical_back_quality_change_keeps_original_claim()
    {
        await using var h=await Seed();
        var f=await ReservationSetup(h,"40","60");
        f.Authority.Logical=true;
        f.Authority.Quantity="60";
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        await f.AssertStock(0m);
        var result=await f.Run(request);
        var reservation=result.GetProperty("reservationId").GetGuid();
        await f.AssertStock(0m);
        var initial=await f.Call("reservation",id:reservation);
        Assert.Equal("60.00000000",initial.GetProperty("amounts").GetProperty("unbacked").GetString());
        var backing=await f.Draft(reservation,"BACK_CLAIM","60");
        var backPlan=await f.Plan(backing,"1");
        var chosen=backPlan.GetProperty("selectedSpans").Deserialize<ReturnStockSpanV1[]>(RmaJson)!;
        Assert.Equal(new[]{40m,20m},chosen.Select(RsvRules.Size));
        Assert.Equal(f.Spans.Select(s=>s.RootId),chosen.Select(s=>s.RootId));
        await f.Commit(backing,await f.Prepare(backing,backPlan));
        var action=await f.Draft(reservation,"ALLOCATE_CLAIM","60");
        var prepared=await f.Prepare(action,await f.Plan(action,"2"));
        f.Authority.Blocked=[f.Spans[1]];
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Commit(action,prepared));
        await f.AssertStock(60m);
        var view=await f.Call("reservation",id:reservation);
        Assert.Equal("60.00000000",view.GetProperty("amounts").GetProperty("reservedUnallocated").GetString());
        Assert.Equal("RESTRICTED",view.GetProperty("current").GetProperty("validity").GetString());
    }

    // 首轮仓外红态的双库位真入库夹具。仅模拟外部来源、免检及用途许可。
    private async Task<Wp1007Fixture> ReservationSetup(Harness h,string first="15",string second="15",
        PhysicalReturnFixture? physical = null, bool singleRoot = false)
    {
        foreach(var action in new[]{"rsv-read","rsv-register","rsv-plan","rsv-prepare","rsv-commit","rsv-allocate","rsv-operation-read"})
            await EngineeringAction(h,"wms-stock",action);
        var fixture = physical ?? await PhysicalReturnSetup(h, false, 100m);
        await EngineeringAction(h, "wms-stock", "query");
        await EngineeringAction(h, "wms-stock", "edit");
        if (!await h.Db.Database.SqlQueryRaw<bool>("""SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.environment) AS "Value" """).SingleAsync())
            await RegisterScope(h);
        var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(w => w.WarehouseCd == "W01");
        foreach (var code in new[]{"R7-A","R7-B"})
            h.Db.Locations.Add(new() { WarehouseCd = "W01", LocationCd = code, AreaCd = "A", LocationName = "隔离模拟库位" + code, IsPickable = true });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var owner = FormalRmaAuthority(h);
        var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner:owner);
        var provider = new SimulatedQuantitySource();
        var dimensions = fixture.Case.Dimensions with { Lot = new("TRACKED", "SIM-LOT", "SIM-LOT", null) };
        var unit = dimensions.BaseUomRef;
        var sandbox = Guid.NewGuid();
        var product = (await h.Db.OutboundOrderDetails.AsNoTracking().SingleAsync(d => d.Id == Guid.Parse(fixture.Case.ShipmentLineId))).ProductCd;

        async Task<ReturnStockSpanV1> Receive(string location,string quantity)
        {
            var place = await h.Db.Locations.AsNoTracking().SingleAsync(x => x.WarehouseCd == "W01" && x.LocationCd == location);
            var id = Guid.NewGuid();
            var lineKey = id.ToString("D");
            FulfilmentRefV1 Ref(string n) => new(provider.Producer, lineKey + "/" + n, "1", RmaFormalStoreV1.Digest(n));
            var source = new ReturnStockWireSourceV1(provider.Producer, "APPROVED", lineKey, "1", lineKey, "1");
            var allowance = Ref("allowance");
            var use = new ReturnStockUseV1("RECEIVE", dimensions.OriginPurposeRef, null, null);
            var qa = Ref("explicit-skip");
            var site = Ref("site");
            var line = new { clientLineKey = lineKey, inputQuantity = quantity,
                sourceUse = new ReturnStockSourceUseV1(source, allowance, unit, null), dimensions,
                destination = new ReturnStockPlaceV1("LOCATION", warehouse.Id, place.Id),
                qualityBasis = new ReturnStockQualityV1("EXPLICIT_SKIP", qa) };
            var part = new ReturnStockPartV1(lineKey,source,new(provider.Producer,lineKey,"RECEIPT"),quantity,unit,
                quantity,unit,allowance,StockPostingBusinessV1.Line(line));
            var authority = Ref("approval");
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", source, "RECEIPT", use.Action, DateTimeOffset.UnixEpoch,
                [part], authority, new("SIMULATED-SITE", site, site.Digest));
            var wire = JsonSerializer.SerializeToElement(new { kind="RECEIPT", lines=new[]{line} }, RmaJson);
            var request = new ReturnStockPlanRequestV1(source, Ref("manifest") with {Digest=RmaFormalStoreV1.Digest(manifest)},
                manifest.OccurredAt, use, [], wire, "隔离模拟免检来源");
            var plan = new ReturnStockPlanRefV1(id, "1", RmaFormalStoreV1.Digest(request));
            provider.Plans.Add(id, new(new(h.Tenant,h.User,ScopeEnvironment,"DEMO",null!,sandbox),plan,
                new(provider.Producer,lineKey),manifest,request,authority,
                [new(lineKey,dimensions,product,"SIM-LOT",null,allowance,unit,quantity,use,Ref("purpose"),qa,"RELEASED",null,null,[],
                    [new(warehouse.Id,place.Id,dimensions.SiteId,site)])],new Dictionary<FulfilmentRefV1,StockPostingConversionV1>()));
            var placed = await owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true,
                (a,t) => stock.PostSourceWithinOwnerAsync(a,provider,plan,id,t),default);
            return new(Assert.Single(placed.Result!.Roots).RootId,"0",quantity);
        }

        ReturnStockSpanV1[] spans = singleRoot ? [await Receive("R7-A",first)] :
            [await Receive("R7-A",first), await Receive("R7-B",second)];
        if (!singleRoot) Assert.NotEqual(spans[0].RootId,spans[1].RootId);
        var rows = await h.Db.Stocks.AsNoTracking().Where(x=>x.WarehouseCd=="W01" && x.LotNo=="SIM-LOT" &&
            (x.LocationCd=="R7-A" || x.LocationCd=="R7-B")).OrderBy(x=>x.LocationCd).ToArrayAsync();
        Assert.Equal(spans.Length, rows.Length);
        if (!singleRoot) Assert.NotEqual(rows[0].Id,rows[1].Id);
        var authority=new SimulatedReservationAuthority(h,dimensions,warehouse.Id,spans,rows.Select(x=>x.Id).ToArray())
            {SecondActor=fixture.Approval.Reviewer.User};
        return new(h,new(h.Db,owner,stock,authority),authority,authority.Rows,spans);
    }
}
