using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plan;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<SupplyPageV1[]> SupplyViews(SupplyService service, SupplyWindowV1 window)
    {
        var cut = await service.CaptureAsync(new(Guid.NewGuid(), window, 5));
        return [await service.ReadMrpAsync(cut.Id, 1), await service.ReadAtpAsync(cut.Id, 1)];
    }

    private static void AssertNativeConflict(SupplyPageV1 page)
    {
        Assert.Equal(("UNKNOWN", (string?)null), (page.State, page.Total));
        Assert.Contains("NATIVE_CONFLICT", page.Reasons);
        Assert.Empty(page.Rows);
        Assert.False(page.ExecutionPermit);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_R1_P1_different_bodies_across_horizons_poison_both_views_in_either_order()
    {
        foreach (var reverse in new[] { false, true })
        {
            await using var h = await Seed();
            var wide = await SupplyWindow(h);
            var shorter = wide with { Until = wide.Until.AddDays(-1) };
            var stock = SupplyFact(wide, "WMS", "STOCK", 80);
            var service = Supply(h);
            await SeedSupply(service, reverse ? shorter : wide, stock);
            await SeedSupply(service, reverse ? wide : shorter, stock with { Quantity = 100 });
            var first = await SupplyViews(service, wide);
            var second = await SupplyViews(service, shorter);
            Assert.All(first.Concat(second), AssertNativeConflict);
            var third = wide with { Until = wide.Until.AddDays(-2) };
            await SeedSupply(service, third, stock);
            Assert.All(await SupplyViews(service, third), AssertNativeConflict);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_R1_equivalent_body_ignores_query_metadata_decimal_scale_and_time_offset()
    {
        await using var h = await Seed();
        var wide = await SupplyWindow(h);
        var shorter = wide with { Until = wide.Until.AddDays(-1) };
        var stock = SupplyFact(wide, "WMS", "STOCK", 80) with { Pegging = new(Guid.NewGuid(), Guid.NewGuid(), 5) };
        var service = Supply(h);
        await SeedSupply(service, wide, stock);
        var original = await SupplyViews(service, wide);
        var equivalent = stock with { Quantity = 80.000m, Offset = 0.0m, Protected = 0.00m,
            Pegging = stock.Pegging! with { Quantity = 5.00m }, RecordedAt = stock.RecordedAt.ToOffset(TimeSpan.FromHours(8)) };
        await SeedSupply(service, shorter, equivalent);
        var current = await SupplyViews(service, shorter);
        Assert.All(original.Concat(current), page => Assert.Equal(("COMPLETE", "80"), (page.State, page.Total)));
        Assert.Equal("CURRENT", (await service.ReadMrpAsync(original[0].CutId, 1)).Current);
        await service.ReceiveAsync(Guid.NewGuid(), SourcePage(shorter, "WMS", stock) with { Watermark = 2 });
        Assert.All(await SupplyViews(service, shorter), page => Assert.Equal("80", page.Total));
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_R1_conflict_invalidates_only_related_original_pages_and_allows_one_new_frontier()
    {
        await using var h = await Seed();
        var wide = await SupplyWindow(h);
        var other = wide with { Until = wide.Until.AddDays(-2) };
        var stock = SupplyFact(wide, "WMS", "STOCK", 80);
        var service = Supply(h);
        await SeedSupply(service, wide, stock);
        await SeedSupply(service, other, stock with { Native = stock.Native with { LineId = Guid.NewGuid() } });
        var unrelated = await SupplyViews(service, other);
        var original = await SupplyViews(service, wide);
        await SeedSupply(service, wide with { Until = wide.Until.AddDays(-1) }, stock with { Quantity = 100 });
        var id = original[0].CutId;
        var replay = new[] { await service.ReadMrpAsync(id, 1), await service.ReadAtpAsync(id, 1) };
        for (var i = 0; i < original.Length; i++)
        {
            Assert.Equal("80", original[i].Total);
            Assert.Equal("CURRENT", original[i].Current);
            Assert.Equal(JsonSerializer.Serialize(original[i] with { Current = "STALE" }), JsonSerializer.Serialize(replay[i]));
        }
        Assert.Equal("CURRENT", (await service.ReadAtpAsync(unrelated[0].CutId, 1)).Current);
        Assert.All(await SupplyViews(service, wide), AssertNativeConflict);
        Assert.Equal("SUPPLY_USE_ORIGINAL", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.CaptureAsync(new(Guid.NewGuid(), wide, 5)))).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_R1_concurrent_windows_one_immutable_original_and_two_observed_digests()
    {
        await using var h = await Seed();
        var wide = await SupplyWindow(h);
        var shorter = wide with { Until = wide.Until.AddDays(-1) };
        var stock = SupplyFact(wide, "WMS", "STOCK", 80);
        var changed = stock with { Quantity = 100 };
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var one = Supply(h);
        var two = Supply(h, db);
        foreach (var window in new[] { wide, shorter })
            foreach (var owner in new[] { "PLAN", "PUR", "MES" })
                await one.ReceiveAsync(Guid.NewGuid(), SourcePage(window, owner));
        var pair = await Task.WhenAll(one.ReceiveAsync(Guid.NewGuid(), SourcePage(wide, "WMS", stock)),
            two.ReceiveAsync(Guid.NewGuid(), SourcePage(shorter, "WMS", changed)));
        Assert.All(await SupplyViews(one, wide), AssertNativeConflict);
        Assert.All(await SupplyViews(two, shorter), AssertNativeConflict);
        var body = await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_plan_supply_v1.native_facts WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        Assert.Contains(JsonSerializer.Deserialize<SupplyFactV1>(body), new[] { stock, changed });
        var digests = await h.Db.Database.SqlQuery<string>($"""
            SELECT digest AS "Value" FROM cp6_plan_supply_v1.page_facts
            WHERE tenant_id={h.Tenant} AND page_id IN ({pair[0].Id},{pair[1].Id})
            """).ToArrayAsync();
        Assert.Equal(new[] { SupplyStoreV1.Hash(stock), SupplyStoreV1.Hash(changed) }.Order(), digests.Order());
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_R1_same_native_tuple_in_another_tenant_is_independent()
    {
        await using var first = await Seed();
        var a = await SupplyWindow(first);
        var stock = SupplyFact(a, "WMS", "STOCK", 80);
        await SeedSupply(Supply(first), a, stock);
        await using var second = await Seed();
        var b = await SupplyWindow(second);
        await SeedSupply(Supply(second), b, stock with { Quantity = 100, UnitId = b.Scope.Unit.Id });
        Assert.All(await SupplyViews(Supply(second), b), page => Assert.Equal("100", page.Total));
        Assert.All(await SupplyViews(Supply(first), a), page => Assert.Equal("80", page.Total));
    }
}
