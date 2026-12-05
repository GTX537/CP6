using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using System.Text.Json;

namespace CP6.Tests.Erp;

public sealed class StockQuantityPostingTests
{
    [Fact]
    public void StockPosting_formal_receipt_route_is_one_authenticated_GET_on_the_original_work()
    {
        var controller=typeof(CP6.WebApi.Controllers.Wms.RmaFormalController);
        const string route="applications/{applicationId:guid}/physical/works/{workId:guid}/stock-operations/{operation:guid}";
        var attributes=controller.GetMethods().SelectMany(m=>m.GetCustomAttributes(false)
            .OfType<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>()).Where(a=>a.Template==route).ToArray();
        Assert.Equal("GET",Assert.Single(Assert.Single(attributes).HttpMethods));
        Assert.NotNull(Attribute.GetCustomAttribute(controller,typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute)));
        Assert.Equal("api/wms/rma/v1",((Microsoft.AspNetCore.Mvc.RouteAttribute)Attribute.GetCustomAttribute(
            controller,typeof(Microsoft.AspNetCore.Mvc.RouteAttribute))!).Template);
    }

    private static StockRefV1 Ref(string id) => new("SIMULATED", id, "1", "STOCK", "1", new string('a', 64));

    [Fact]
    public void Move_preserves_every_coordinate_across_slice_boundaries_and_rejects_an_unexplained_gap()
    {
        var root = Ref("root");
        var from = Ref("A");
        var to = Ref("B");
        var opening = new StockOpeningRootV1(root, Ref("source"), new(Ref("product"), Ref("tech"), Ref("owner"),
            Ref("unit"), Ref("purpose"), Ref("site")), "10", false, [], [], Ref("eligibility"), true);
        var current = new StockRootCurrentV1(opening, 1, [new("0", "4", from), new("4", "10", from)]);
        var selected = new[] { new StockSpanV1(root, "8", "9"), new StockSpanV1(root, "1", "6") };
        var result = StockPostingCoordinatesV1.Relocate(current, selected, from, to);
        Assert.Equal(new[] { "0.00000000", "1.00000000", "4.00000000", "6.00000000", "8.00000000", "9.00000000" },
            result.Select(slice => slice.From));
        Assert.Equal(new[] { from, to, to, from, to, from }, result.Select(slice => slice.LocationRef));
        Assert.Equal(result, StockPostingCoordinatesV1.Relocate(current, selected.Reverse(), from, to));
        var broken = current with { Slices = [new("0", "4", from), new("5", "10", from)] };
        Assert.Equal("STOCK_ROOT_PARTITION_INVALID", Assert.Throws<OrderPriceCorrectionException>(
            () => StockPostingCoordinatesV1.Relocate(broken, [new(root, "0", "1")], from, to)).Message);
    }

    [Theory]
    [InlineData("RECEIPT", "RECEIVE")]
    [InlineData("MOVE", "MOVE")]
    [InlineData("TRANSIT_DISPATCH", "MOVE")]
    [InlineData("TRANSIT_RECEIVE", "MOVE")]
    [InlineData("RETURN", "RETURN")]
    [InlineData("CONSUME", "CONSUME")]
    [InlineData("SHIP", "SHIP")]
    [InlineData("ADJUSTMENT", "ADJUST")]
    public void Source_posting_kind_requires_its_original_action(string kind, string action) =>
        Assert.Equal(action, StockPostingManifestV1.Action(kind));

    [Theory]
    [InlineData("POSTING")]
    [InlineData("CORRECTION_APPLY")]
    [InlineData("SOURCE_APPLICATION")]
    public void Stock_action_definition_rejects_write_kinds_with_independent_source_contracts(string kind)
    {
        var input=new StockActionInputV1(kind,null,JsonSerializer.SerializeToElement(new { }));
        var e=Assert.Throws<OrderPriceCorrectionException>(()=>StockQuantityActionV1.Project(input,true));
        Assert.Equal(400,e.Status);
        Assert.Equal("INVALID_ACTION_KIND",e.Message);
    }

    [Fact]
    public void Receipt_binds_both_sides_of_every_source_leaf_and_preserves_business_line_order()
    {
        var source = new ReturnStockWireSourceV1("WMS-IN-01", "RECEIPT", "doc", "line", "exec", "1");
        var evidence = new FulfilmentRefV1("SIMULATED", "grant", "1", new string('a', 64));
        var unit = new ReturnStockCodeV1("EA", "1");
        var sourceUse = new ReturnStockSourceUseV1(source, evidence, unit, null);
        var destination = new ReturnStockPlaceV1("LOCATION", Guid.NewGuid(), Guid.NewGuid());
        var dimensions = new ReturnStockDimensionsV1(Guid.NewGuid(),evidence,new("NOT_APPLICABLE",null,evidence),
            new("SELF",evidence),new("RECEIPT","1"),unit,new("DECIMAL_8","1"),new("NOT_TRACKED",null,null,evidence),null,null);
        var lines = new[] { "line-b", "line-a" }.Select(key => new { clientLineKey = key, inputQuantity = "2",dimensions,
            sourceUse, destination, qualityBasis = new ReturnStockQualityV1("REQUIRES_INSPECTION", evidence) }).ToArray();
        var parts = lines.Select(line => new ReturnStockPartV1(line.clientLineKey, source,
            new(source.Producer, line.clientLineKey, "RECEIVE"), "2", unit, "2", unit, evidence, StockPostingBusinessV1.Line(line))).ToArray();
        var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", source, "RECEIPT", "RECEIVE",
            DateTimeOffset.UnixEpoch, parts, evidence, new("site", evidence, evidence.Digest));
        ReturnStockPlanRequestV1 Request(ReturnStockManifestV1 m) => new(source,
            evidence with { Digest = RmaFormalStoreV1.Digest(m) }, m.OccurredAt,
            new("RECEIVE", unit, null, null), [], JsonSerializer.SerializeToElement(new { kind = "RECEIPT", lines }, RmaFormalStoreV1.Json), "验收");
        Assert.Equal(2, StockPostingManifestV1.Bind(manifest, Request(manifest)).Count);
        foreach (var (kind,wrongAction) in new[] {("SHIP","MOVE"),("RETURN","RECEIVE"),("ADJUSTMENT","RECEIVE")})
        {
            var declared=manifest with { PostingKind=kind,RequestedAction=StockPostingManifestV1.Action(kind) };
            var envelope=Request(declared);
            var data=kind=="RETURN" ? JsonSerializer.SerializeToElement(new {kind,lines,originalMovementRef=evidence},RmaFormalStoreV1.Json) :
                JsonSerializer.SerializeToElement(new {kind,lines},RmaFormalStoreV1.Json);
            var wrong=envelope with { Data=data,Use=envelope.Use with {Action=wrongAction} };
            Assert.Equal("ACTION_KIND_MISMATCH",Assert.Throws<OrderPriceCorrectionException>(()=>StockPostingManifestV1.Bind(declared,wrong)).Message);
        }
        var wrongLeaf=manifest with { Parts=[parts[0] with { Source=source with {ExecutionKey="另一传输键"} },parts[1]] };
        Assert.Equal("SOURCE_BINDING_MISMATCH",Assert.Throws<OrderPriceCorrectionException>(()=>
            StockPostingManifestV1.Bind(wrongLeaf,Request(wrongLeaf))).Message);
        var request=Request(manifest);
        var largeGroups=new[] {
            request with { Data=JsonSerializer.SerializeToElement(new {kind="RECEIPT",lines=Enumerable.Repeat(lines[0],501)}) },
            request with { Data=JsonSerializer.SerializeToElement(new {kind="MOVE",lines=new[] {new {spans=new int[1000]},new {spans=new int[1001]}}}) },
            request with { Reason=new string('x',2*1024*1024) }
        };
        foreach (var tooLarge in largeGroups)
            Assert.Equal(413,Assert.Throws<OrderPriceCorrectionException>(()=>StockPostingManifestV1.Bind(manifest,tooLarge)).Status);
        var reordered = manifest with { Parts = parts.Reverse().ToArray() };
        Assert.Equal(2, StockPostingManifestV1.Bind(reordered, Request(reordered)).Count);
        Assert.Equal(StockReceivedIdentitiesV1.SourceSetDigest(manifest), StockReceivedIdentitiesV1.SourceSetDigest(reordered));
        var changed = manifest with { Parts = [parts[0], parts[1] with { BaseQuantity = "3" }] };
        Assert.NotEqual(StockReceivedIdentitiesV1.SourceSetDigest(manifest), StockReceivedIdentitiesV1.SourceSetDigest(changed));
        Assert.Equal("SOURCE_BINDING_MISMATCH", Assert.Throws<OrderPriceCorrectionException>(
            () => StockPostingManifestV1.Bind(changed, Request(changed))).Message);
        var duplicate = manifest with { Parts = [parts[0], parts[1] with { Occurrence = parts[0].Occurrence }] };
        Assert.Throws<OrderPriceCorrectionException>(() => StockPostingManifestV1.Bind(duplicate, Request(duplicate)));
    }
    [Fact]
    public void Business_digest_normalizes_sets_quantities_uuid_and_claim_cas_but_keeps_actual_coordinates()
    {
        var root = Guid.NewGuid();
        var claim = Guid.NewGuid();
        var binding = Guid.NewGuid();
        object Line(bool reverse,string quantity,string revision,string end)
        {
            var ranges = new[] { new { rootId=root.ToString(reverse?"N":"D").ToUpperInvariant(),from="0",to="1" },
                new { rootId=root.ToString("D"),from="2",to=end } };
            if (reverse) Array.Reverse(ranges);
            return new { inputQuantity=quantity,spans=ranges,claimSpends=new[] { new
                { claimId=claim,bindingId=binding,expectedClaimRevision=revision,spans=ranges } } };
        }
        var original=StockPostingBusinessV1.Line(Line(false,"2","1","3"));
        Assert.Equal(original,StockPostingBusinessV1.Line(Line(true,"2.00000000","9","3.000")));
        Assert.NotEqual(original,StockPostingBusinessV1.Line(Line(false,"2","1","4")));
    }
}
