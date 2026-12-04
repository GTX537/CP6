using CP6.Core.Services.Erp;
using CP6.Entity.DTOs;

namespace CP6.Tests.Erp;

public sealed class SheetPriceBatchTests
{
    [Fact]
    public void WP0405_selection_digest_agrees_on_set_order_and_uuid_value()
    {
        var preview = Guid.Parse("87f81d27-be7d-435d-b7b3-02d2f9ba02c5");
        var digest = new string('a', 64);
        const string lower = "M:87f81d27-be7d-435d-b7b3-02d2f9ba02c5";
        const string upper = "M:87F81D27-BE7D-435D-B7B3-02D2F9BA02C5";
        var first = SheetPricePublicationV1.SelectionDigest(preview, digest, [lower, "L:17"]);
        Assert.Equal(first, SheetPricePublicationV1.SelectionDigest(preview, digest, ["L:17", upper]));
        Assert.NotEqual(first, SheetPricePublicationV1.SelectionDigest(preview, digest, [lower, "L:18"]));
        Assert.Throws<OrderPriceCorrectionException>(() => SheetPricePublicationV1.SelectionDigest(preview, digest, ["L:017"]));
    }

    [Fact]
    public async Task WP0405_legacy_service_rejects_batch_before_touching_price_storage()
    {
        var service = new SheetUnitPriceService(null!);
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.BatchUpdateAsync(new SheetPriceBatchUpdateDto { Rows = [] }, "fixture"));

        Assert.Equal(409, error.Status);
        Assert.Equal("COMPATIBILITY_UPGRADE_REQUIRED", error.Message);
    }
}
