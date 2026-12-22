using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using Po = CP6.Core.Services.Pur.PurchaseOrderCommercialOwner;

namespace CP6.Tests.Pur;

public sealed class PurchaseOrderLateReceiptTimeTests
{
    [Theory]
    [InlineData(-1000, null)]
    [InlineData(-1, "PO_RECEIPT_TIME_AMBIGUOUS")]
    [InlineData(0, "PO_RECEIPT_TIME_AMBIGUOUS")]
    [InlineData(1, "PO_RECEIPT_TIME_AMBIGUOUS")]
    [InlineData(1000, "PO_FACT_CONTENT_CONFLICT")]
    public void WP07_05_late_receipt_requires_an_earlier_millisecond(int offsetMicroseconds, string? expectedCode)
    {
        var cancelledAt = new DateTimeOffset(2026, 12, 22, 0, 0, 0, TimeSpan.Zero).AddMicroseconds(500);
        var receivedAt = cancelledAt.AddMicroseconds(offsetMicroseconds).ToOffset(TimeSpan.FromHours(8));
        var effectiveAt = RfqCommercialWire.Parse<DateTimeOffset>(Po.Canonical(receivedAt));
        if (expectedCode is null)
        {
            Po.RequireReceiptBeforeCancellation(effectiveAt, cancelledAt);
            return;
        }

        var error = Assert.Throws<OrderPriceCorrectionException>(() =>
            Po.RequireReceiptBeforeCancellation(effectiveAt, cancelledAt));
        Assert.Equal(409, error.Status);
        Assert.Equal(expectedCode, error.Message);
    }
}
