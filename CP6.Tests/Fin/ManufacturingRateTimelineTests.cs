using CP6.Core.Services.Fin;

namespace CP6.Tests.Fin;

public sealed class ManufacturingRateTimelineTests
{
    [Fact]
    public void Adjacent_rates_use_occurrence_time_and_leave_the_previous_snapshot_unchanged()
    {
        var first = new ManufacturingRateSegmentV1(Guid.NewGuid(), new(2026, 6, 1), new(2026, 7, 1));
        var second = new ManufacturingRateSegmentV1(Guid.NewGuid(), new(2026, 7, 1), null);
        var original = new[] { first };
        var start = new DateTime(2026, 6, 30, 23, 0, 0);
        var end = new DateTime(2026, 7, 1, 2, 0, 0);

        var pieces = ManufacturingRateTimelineV1.Split([first, second], start, end);

        Assert.Equal(new[] { first.RateId, second.RateId }, pieces.Select(p => p.Segment.RateId));
        Assert.Equal(new[] { 1m, 2m }, pieces.Select(p => p.Hours));
        Assert.Equal(12.50m, pieces[0].Hours * 12.50m + pieces[1].Hours * 0m);
        Assert.Equal(first, Assert.Single(original));
    }

    [Fact]
    public void Gap_or_overlap_in_the_occurrence_interval_rejects_the_entire_selection()
    {
        var first = new ManufacturingRateSegmentV1(Guid.NewGuid(), new(2026, 6, 1), new(2026, 7, 1));
        var next = new ManufacturingRateSegmentV1(Guid.NewGuid(), new(2026, 7, 2), null);
        var start = new DateTime(2026, 6, 30, 23, 0, 0);
        var end = new DateTime(2026, 7, 2, 2, 0, 0);

        Assert.Throws<CP6.Core.Services.Erp.OrderPriceCorrectionException>(() => ManufacturingRateTimelineV1.Split([first, next], start, end));
        Assert.Throws<CP6.Core.Services.Erp.OrderPriceCorrectionException>(() => ManufacturingRateTimelineV1.Split(
            [first, next with { From = new(2026, 6, 30) }], start, end));
    }
}
