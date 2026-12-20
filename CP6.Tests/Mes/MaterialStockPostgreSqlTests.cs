using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 只模拟专业用途和限制来源。出入库、原区间、Claim、消费及切点全部调用已交付的库存服务。
    private sealed class SimulatedMaterialUse : IStockRestrictionCutSourceV1
    {
        public Task<bool> CanUseAsync(CP6Context db, OperationsAccessV1 reader, StockRequestedUseV1 use,
            Guid[] pools, CancellationToken ct) => Task.FromResult(use is { Action: "CONSUME", DemandRef.Owner: "MES_MAT",
                TechnicalRequirementRef.Owner: QualitySpecificationValuesV1.Owner });
        public Task<bool> CanDiscloseAsync(CP6Context db, OperationsAccessV1 reader, StockNativeSourceHeadV1 source,
            CancellationToken ct) => Task.FromResult(source.Schema == "SIMULATED/1");
        public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 reader,
            StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct) =>
            Task.FromResult(Enum.GetValues<StockRestrictionKindV1>().Select(kind =>
            {
                var proof = MaterialValuesV1.Flat(MaterialProof("SIMULATED", kind.ToString()));
                return new StockRestrictionCoverageV1(kind, question, cut, proof, [],
                    new(proof, "SIMULATED/1", "SIMULATED/1", kind.ToString(), "1"));
            }).ToArray());
    }

    private static async Task<ReturnStockResponseV1> PostMaterialStock(Harness h, ReturnStockDimensionsV1 dims,
        string product, MaterialCase? x, string action, string from, string to,
        Action<SimulatedQuantitySource, ReturnStockPlanRefV1>? remember = null)
    {
        var id = Guid.NewGuid();
        var key = id.ToString("D");
        var provider = new SimulatedQuantitySource();
        var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(w => w.WarehouseCd == "W01");
        var locations = await h.Db.Locations.AsNoTracking().Where(l => l.WarehouseCd == "W01").ToArrayAsync();
        ReturnStockPlaceV1 Place(string code) => new("LOCATION", warehouse.Id, locations.Single(l => l.LocationCd == code).Id);
        var kind = action == "RETURN" ? "MOVE" : action;
        var quantity = MaterialValuesV1.Format(MaterialValuesV1.Number(to) - MaterialValuesV1.Number(from));
        FulfilmentRefV1 EvidenceFor(string name) => new(provider.Producer, key + "/" + name, "1", RmaFormalStoreV1.Digest(name));
        var source = new ReturnStockWireSourceV1(provider.Producer, "APPROVED", key, "1", key, "1");
        var use = new ReturnStockUseV1(StockPostingManifestV1.Action(kind), new("TRIAL","1"),
            x == null ? null : MaterialValuesV1.Demand(x.Head.Transition.Binding),
            x == null ? null : MaterialValuesV1.Technical(x.Head.Line));
        var qa = EvidenceFor("qa");
        var allowance = EvidenceFor("allowance");
        var unit = dims.BaseUomRef;
        var sourceUse = new ReturnStockSourceUseV1(source, allowance, unit, null);
        var spans = x == null ? Array.Empty<ReturnStockSpanV1>() : [new ReturnStockSpanV1(x.StockRoot, from, to)];
        var places = new List<ReturnStockPlaceV1>();
        var claims = new List<StockPostingClaimV1>();
        object line;
        if (x == null)
        {
            var destination = Place("RMA-Q");
            places.Add(destination);
            line = new { clientLineKey = key, inputQuantity = quantity, sourceUse, dimensions = dims, destination,
                qualityBasis = new ReturnStockQualityV1("EXPLICIT_SKIP", qa) };
        }
        else
        {
            var sourcePlace = Place(action == "MOVE" ? "RMA-Q" : "MAT-LINE");
            places.Add(sourcePlace);
            var revision = (await StockQuantityControlV1.CurrentRevision(h.Db, x.Claim, default)).ToString(CultureInfo.InvariantCulture);
            var binding = Assert.Single(x.Reservation.Changes).Control.Binding;
            claims.Add(new(x.Claim, binding, revision, spans, "RESERVED"));
            if (kind == "CONSUME")
                line = new { clientLineKey = key, inputQuantity = quantity, sourceUse, sourcePlace, spans,
                    destination = new { kind = "CONSUMED", consumptionRef = EvidenceFor("consumption") },
                    reservationMode = "CONSUME_OWN_CLAIM", freeIssueAuthority = (FulfilmentRefV1?)null,
                    claimSpends = new[] { new { claimId = x.Claim, expectedClaimRevision = revision, bindingId = binding, spans } } };
            else
            {
                var destination = Place(action == "MOVE" ? "MAT-LINE" : "RMA-Q");
                places.Add(destination);
                line = new { clientLineKey = key, inputQuantity = quantity, sourceUse, sourcePlace, destination, spans,
                    retainedClaimIds = new[] { x.Claim } };
            }
        }
        var ids = places.Select(p => p.LocationId).ToArray();
        var pools = await (from s in h.Db.Stocks join l in h.Db.Locations on
            new { s.WarehouseCd, s.LocationCd } equals new { l.WarehouseCd, l.LocationCd }
            where ids.Contains(l.Id) && s.ProductCd == product && s.LotNo == (dims.Lot.LotCode ?? "") select s.Id).ToArrayAsync();
        var expected = new List<ReturnStockPoolVersionV1>();
        foreach (var pool in pools)
        {
            var sequence = await h.Db.Database.SqlQuery<long>($"""
                SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences
                WHERE tenant_id={h.Tenant} AND pool_id={pool}
                """).SingleAsync();
            expected.Add(new(pool, sequence.ToString(CultureInfo.InvariantCulture)));
        }
        var part = new ReturnStockPartV1(key, source, new(provider.Producer, key, kind), quantity, unit,
            quantity, unit, allowance, StockPostingBusinessV1.Line(line));
        var decision = EvidenceFor("decision");
        var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", source, kind, use.Action, DateTimeOffset.UnixEpoch,
            [part], decision, new("SIMULATED-SITE", EvidenceFor("site"), EvidenceFor("site").Digest));
        var request = new ReturnStockPlanRequestV1(source, EvidenceFor("manifest") with { Digest = RmaFormalStoreV1.Digest(manifest) },
            manifest.OccurredAt, use, expected.ToArray(), JsonSerializer.SerializeToElement(new {kind, lines = new[] { line }}, RmaJson),
            "隔离模拟专业准入与用途");
        var plan = new ReturnStockPlanRefV1(id, "1", RmaFormalStoreV1.Digest(request));
        provider.Plans.Add(id, new(new(h.Tenant, h.User, ScopeEnvironment, "DEMO", null!, Guid.NewGuid()), plan,
            new(provider.Producer, key), manifest, request, decision,
            [new(key, dims, product, dims.Lot.LotCode ?? "", null, allowance, unit, quantity, use,
                EvidenceFor("purpose"), qa, "RELEASED", null, null, claims.ToArray(),
                places.Select(p => new StockPostingPlaceAuthorityV1(warehouse.Id, p.LocationId, dims.SiteId, EvidenceFor("site"))).ToArray())],
            new Dictionary<FulfilmentRefV1, StockPostingConversionV1>()));
        var authority = FormalRmaAuthority(h);
        var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: authority);
        remember?.Invoke(provider,plan);
        return await authority.ExecuteAsync(OperationsOwnerV1.Stock, "query", true,
            (a,t) => stock.PostSourceWithinOwnerAsync(a, provider, plan, id, t), default);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0805_actual_issue_consume_return_union_and_contradictory_receipt()
    {
        await using var h = await Seed();
        var x = await MaterialScenario(h, physical: true);
        h.Db.Locations.Add(new() { WarehouseCd = "W01", LocationCd = "MAT-LINE", AreaCd = "A", LocationName = "模拟线边" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var product = await h.Db.Stocks.Where(s => s.Id == x.Source.Pool).Select(s => s.ProductCd).SingleAsync();
        SimulatedQuantitySource? source = null;
        ReturnStockPlanRefV1? consumedPlan = null;
        ReturnStockResponseV1? consumption = null;
        ReturnStockResponseV1? lastMove = null;
        async Task<MaterialPhysicalV1> Move(string kind, string from, string to, Guid? issue = null)
        {
            var receipt = await PostMaterialStock(h, x.Dimensions, product, x, kind, from, to,
                (provider, plan) => { if (kind == "CONSUME") (source, consumedPlan) = (provider, plan); });
            if (kind == "CONSUME") consumption = receipt;
            lastMove = receipt;
            x.Source.Side ??= await h.Db.Stocks.Where(s => s.LocationCd == "MAT-LINE").Select(s => s.Id).SingleAsync();
            var evt = new MaterialPhysicalV1(receipt.OperationId, "WMS-STOCK-01", RmaFormalStoreV1.Digest(receipt),
                kind, x.Claim, x.Source.Side.Value, [new(x.StockRoot, from, to)],
                MaterialProof("MES_MAT", receipt.OperationId.ToString("D")), issue);
            x.Source.Movements = [.. x.Source.Movements, evt];
            return evt;
        }
        var issued = await Move("MOVE","0","20");
        var first = await x.Owner.ContextAsync(x.Id, default);
        Assert.Equal(("20","20","40"), (first.Reserved?.Value,first.LineSide?.Value,first.Net?.Value));
        x.Source.Movements = [];
        Assert.Equal("UNKNOWN",(await x.Owner.ContextAsync(x.Id,default)).Knowledge);
        x.Source.Movements = [issued];
        var original = await Move("CONSUME","0","12");
        var second = await x.Owner.ContextAsync(x.Id, default);
        Assert.Equal(("12","8","40"), (second.Consumed?.Value,second.LineSide?.Value,second.Net?.Value));
        var returned = await Move("RETURN","12","20",issued.OperationId);
        var last = await x.Owner.ContextAsync(x.Id, default);
        Assert.Equal(("12","8","0","8","40"), (last.Consumed?.Value,last.Reserved?.Value,last.LineSide?.Value,
            last.Returned?.Value,last.Net?.Value));
        var basis = await x.Owner.RemainingAsync(x.Id,new(last.MaterialRevision,last.AsKnownCut),default);
        Assert.Empty(basis.UnconsumedLineSpans);
        Assert.Equal("12",basis.ConfirmedConsumedNet.Value);
        var read = await x.Owner.ReadAsync(x.Id,last.Request("NET_RESIDUAL","physical"),default);
        Assert.Contains(read.Offsets,o=>o.OriginalFact.Ref.Id==original.OperationId.ToString("D"));
        Assert.Equal(20m,read.OffsetCoverageMembers.Sum(m=>MaterialValuesV1.Number(m.Quantity.Value)));
        var count = await h.Db.StockTransactions.CountAsync();
        x.Source.Movements = [issued,original with { OperationId = Guid.NewGuid() },returned];
        Assert.Equal("UNKNOWN",(await x.Owner.ContextAsync(x.Id,default)).Knowledge);
        Assert.Equal(read.CaptureRef,(await x.Owner.OriginalAsync(x.Id,"physical",default)).CaptureRef);
        Assert.Equal(count,await h.Db.StockTransactions.CountAsync());
        var locator = new StockSourceCanonicalV1(source!.Producer,"隔离批准纠正");
        var command = Guid.NewGuid();
        FulfilmentRefV1 Approved(string name) => new(source.Producer,name,"1",RmaFormalStoreV1.Digest(name));
        var revision = await StockQuantityControlV1.CurrentRevision(h.Db,x.Claim,default);
        source.ClaimCorrection = new(locator,command,consumedPlan!,original.OperationId,
            consumption!.Result!.RelatedMovementIds.Single(),x.Claim,x.Reservation.Changes.Single().Control.Binding,
            revision,lastMove!.Result!.PoolVersions.Single(p => p.PoolId == x.Source.Side),new(x.StockRoot,"10","12"),
            Approved("纠正"),Approved("恢复"),Approved("关闭"));
        var authority = FormalRmaAuthority(h);
        var service = new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:authority);
        var correction = await authority.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,
            (a,t) => service.ApplyClaimCorrectionWithinOwnerAsync(a,source,locator,command,t));
        x.Source.Movements = [issued,original,returned];
        Assert.Equal("UNKNOWN",(await x.Owner.ContextAsync(x.Id,default)).Knowledge);
        x.Source.Movements = [issued,original,returned,new(correction.OperationId,"WMS-STOCK-01",
            RmaFormalStoreV1.Digest(correction),"CORRECTION",x.Claim,x.Source.Side!.Value,[new(x.StockRoot,"10","12")],
            MaterialProof("MES_MAT","confirmed-correction"),original.OperationId)];
        var corrected = await x.Owner.ContextAsync(x.Id,default);
        Assert.Equal(("10","10","2","40"),(corrected.Consumed?.Value,corrected.Reserved?.Value,
            corrected.LineSide?.Value,corrected.Net?.Value));
        Assert.Equal(read.CaptureRef,(await x.Owner.OriginalAsync(x.Id,"physical",default)).CaptureRef);
    }
}
