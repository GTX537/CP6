using CP6.Core.Services.Plan;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static SupplyCutV1 ProjectSupply(SupplyWindowV1 window, params SupplyFactV1[] facts)
    {
        var pages = new[] { "PLAN", "PUR", "WMS", "MES" }.Select(owner =>
        {
            var page = SourcePage(window, owner, facts.Where(f => f.Native.Owner == owner).ToArray());
            return new SupplyObservationV1(page, PolicyStart.AddHours(1), SupplyStoreV1.Hash(page));
        }).ToArray();
        return SupplyProjectionV1.Create(new(Guid.NewGuid(), window, 10), "A", 8, pages);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_partial_ranges_hold_protection_late_and_PR_never_become_confirmed_ATP()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var plan = SupplyFact(window, "PLAN", "FIRM", 100);
        var po = SupplyFact(window, "PUR", "PO", 60, plan);
        var stock = SupplyFact(window, "WMS", "STOCK", 20, po);
        var reject = SupplyFact(window, "WMS", "STOCK", 10, po, 20) with { Eligibility = "REJECT" };
        var cut = ProjectSupply(window, plan, po, stock, reject);
        Assert.Equal("COMPLETE", cut.State);
        Assert.Equal(100, cut.Rows.Sum(row => row.Remaining));
        Assert.Equal(90, cut.Rows.Sum(row => row.Eligible));
        Assert.Equal(40, cut.Rows.Single(row => row.Fact == plan).Remaining);
        Assert.Equal(30, cut.Rows.Single(row => row.Fact == po).Remaining);
        var pr = SupplyFact(window, "PUR", "PR", 40, plan, 60);
        var controlled = ProjectSupply(window, plan, po, stock with { Protected = 12 }, reject, pr);
        Assert.Equal(38, controlled.Rows.Sum(row => row.Eligible));
        Assert.Equal(0, controlled.Rows.Single(row => row.Fact == pr).Eligible);
        Assert.Equal(0, Assert.Single(ProjectSupply(window, stock with
        {
            Parent = null, TransferProof = null, AvailableAt = window.Until
        }).Rows).Eligible);
        var noProof = ProjectSupply(window, plan, po, stock with { Parent = null, TransferProof = null });
        Assert.Equal("UNKNOWN", noProof.State);
        var previous = stock.Native;
        var corrected = stock with { Native = previous with { Version = 2 }, Semantics = "CORRECTION",
            Quantity = 10, Previous = previous };
        Assert.Contains("TRANSITION_UNRESOLVED", ProjectSupply(window, plan, po, stock, corrected).Reasons);
        Assert.Equal("UNKNOWN", ProjectSupply(window, plan with { Protected = null }).State);
        Assert.Equal("UNKNOWN", ProjectSupply(window, plan with { UnitId = Guid.NewGuid() }).State);
        Assert.Equal("UNKNOWN", ProjectSupply(window, plan with { Eligibility = "PENDING" }).State);
        Assert.Equal("UNKNOWN", ProjectSupply(window, plan with { Stage = "PR-STUB" }).State);
        Assert.Equal("UNKNOWN", ProjectSupply(window, plan with { Stage = "CONVERTED" }).State);
        Assert.Equal("UNKNOWN", ProjectSupply(window, plan with { Quantity = 1.000000001m }).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_H6_no_stage_regression_and_exact_source_manifest_on_replay()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var po = SupplyFact(window, "PUR", "PO", 12);
        var oldStage = po with { Stage = "PR", Native = po.Native with { Version = 2 }, Previous = po.Native };
        var regressed = ProjectSupply(window, po, oldStage);
        Assert.Contains("TRANSITION_UNRESOLVED", regressed.Reasons);
        var stock = SupplyFact(window, "WMS", "STOCK", 12, po);
        var cut = ProjectSupply(window, po, stock);
        var page = SupplyProjectionV1.Page(cut, "MRP", 1, true);
        var wire = System.Text.Json.JsonSerializer.SerializeToElement(page);
        Assert.Equal(4, wire.GetProperty("SourcePages").GetArrayLength());
        Assert.Equal(po.Native.LineId, wire.GetProperty("Rows")[0].GetProperty("Replaces")[0]
            .GetProperty("Native").GetProperty("LineId").GetGuid());
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_H5_mixed_query_watermark_and_empty_sources_require_positive_evidence()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var service = Supply(h);
        var absent = await service.CaptureAsync(new(Guid.NewGuid(), window, 5));
        Assert.Null((await service.ReadMrpAsync(absent.Id, 1)).Total);
        var page = SourcePage(window, "WMS") with { Count = 2 };
        await service.ReceiveAsync(Guid.NewGuid(), page);
        await service.ReceiveAsync(Guid.NewGuid(), page with { QueryId = Guid.NewGuid(), Ordinal = 2, Watermark = 2 });
        foreach (var owner in new[] { "PLAN", "PUR", "MES" })
            await service.ReceiveAsync(Guid.NewGuid(), SourcePage(window, owner));
        var mixed = await service.CaptureAsync(new(Guid.NewGuid(), window, 5));
        Assert.Contains("PAGE_GAP", (await service.ReadAtpAsync(mixed.Id, 1)).Reasons);
        await service.ReceiveAsync(Guid.NewGuid(), page with { Ordinal = 2, QueryId = Guid.NewGuid() });
        var torn = await service.CaptureAsync(new(Guid.NewGuid(), window, 5));
        Assert.Contains("PAGE_CONFLICT", (await service.ReadMrpAsync(torn.Id, 1)).Reasons);
    }
}
