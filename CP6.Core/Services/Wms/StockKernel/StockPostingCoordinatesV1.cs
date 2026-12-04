using System.Numerics;
using static CP6.Core.Services.Wms.StockKernel.StockDirectMoveValuesV1;

namespace CP6.Core.Services.Wms.StockKernel;

// 每个根独立分割。返回完整的新份额集，调用方核完所有根和容量后在原事务内统一写入。
internal static class StockPostingCoordinatesV1
{
    internal static StockSliceV1[] Relocate(StockRootCurrentV1 current, IEnumerable<StockSpanV1> requested,
        StockRefV1 from, StockRefV1 to)
    {
        if (from == to) throw Error("STOCK_MOVE_RANGE_INVALID", 400);
        var root = current.Root;
        var quantity = Number(root.Quantity, positive: true);
        var slices = current.Slices.OrderBy(s => Number(s.From)).ToArray();
        BigInteger cursor = 0;
        foreach (var slice in slices)
        {
            var end = Number(slice.To);
            if (Number(slice.From) != cursor || end <= cursor) throw Error("STOCK_ROOT_PARTITION_INVALID", 422);
            cursor = end;
        }
        if (cursor != quantity) throw Error("STOCK_ROOT_PARTITION_INVALID", 422);

        var ranges = requested.OrderBy(s => Number(s.From)).ToArray();
        BigInteger previous = -1;
        foreach (var span in ranges)
        {
            var start = Number(span.From);
            var end = Number(span.To);
            if (span.RootRef != root.Ref || start < previous || end <= start || end > quantity)
                throw Error("STOCK_MOVE_RANGE_INVALID", 400);
            if (root.Serial && (start != 0 || end != quantity || quantity != Number("1")))
                throw Error("STOCK_SERIAL_SPLIT_FORBIDDEN", 422);
            previous = end;
        }
        if (ranges.Length == 0) throw Error("STOCK_MOVE_RANGE_INVALID", 400);

        var output = new List<StockSliceV1>();
        var index = 0;
        foreach (var slice in slices)
        {
            var start = Number(slice.From);
            var end = Number(slice.To);
            while (index < ranges.Length && Number(ranges[index].From) < end)
            {
                var range = ranges[index];
                if (slice.LocationRef != from) throw Error("STOCK_SOURCE_POSITION_CHANGED", 412);
                var left = BigInteger.Max(start, Number(range.From));
                var right = BigInteger.Min(end, Number(range.To));
                if (start < left) output.Add(new(Text(start), Text(left), slice.LocationRef));
                output.Add(new(Text(left), Text(right), to));
                start = right;
                if (right != Number(range.To)) break;
                index++;
            }
            if (start < end) output.Add(new(Text(start), Text(end), slice.LocationRef));
        }
        return output.ToArray();
    }
}
