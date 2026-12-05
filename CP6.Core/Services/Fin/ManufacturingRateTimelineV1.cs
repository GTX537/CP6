using static CP6.Core.Services.Fin.ManufacturingFinanceScopeV1;

namespace CP6.Core.Services.Fin;

internal static class ManufacturingRateTimelineV1
{
    internal sealed record Piece(ManufacturingRateSegmentV1 Segment, DateTime From, DateTime To)
    {
        internal decimal Hours => (To.Ticks - From.Ticks) / (decimal)TimeSpan.TicksPerHour;
    }

    internal static Piece[] Split(IEnumerable<ManufacturingRateSegmentV1> timeline, DateTime start, DateTime end)
    {
        if (end <= start)
            throw Error("COST_ACTUAL_INTERVAL_REQUIRED", 422);

        var pieces = new List<Piece>();
        var coveredUntil = start;
        foreach (var segment in timeline.OrderBy(item => item.From))
        {
            var from = segment.From.ToDateTime(TimeOnly.MinValue);
            var to = segment.ToExclusive?.ToDateTime(TimeOnly.MinValue) ?? end;
            if (to <= start || from >= end)
                continue;

            var clippedFrom = from < start ? start : from;
            var clippedTo = to > end ? end : to;
            if (clippedFrom != coveredUntil || clippedTo <= clippedFrom)
                throw Error("PUBLISHED_RATE_UNAVAILABLE", 409);
            pieces.Add(new(segment, clippedFrom, clippedTo));
            coveredUntil = clippedTo;
        }
        if (coveredUntil != end)
            throw Error("PUBLISHED_RATE_UNAVAILABLE", 409);
        return pieces.ToArray();
    }
}
