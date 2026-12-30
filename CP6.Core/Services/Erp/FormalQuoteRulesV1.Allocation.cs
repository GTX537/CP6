using System.Collections.Immutable;
using System.Numerics;

namespace CP6.Core.Services.Erp;

internal sealed record QuoteAllocationRequestV1(Guid LineId, string RequestedQuantity);
internal sealed record QuoteAllocationRangeV1(Guid LineId, string From, string To);
internal sealed record QuoteAllocationV1(Guid AllocationId, long VersionNo, long Revision, string Digest,
    string State, QuoteAllocationRangeV1[] Ranges);
internal sealed record QuoteAllocationSetV1(Guid QuoteId, long AllocationSetRevision, QuoteAllocationV1[] Allocations);

internal sealed record QuoteAllocationStampV1(Guid AllocationId, long VersionNo, long Revision, string Digest,
    string State, string RangesDigest);
internal sealed record QuoteAllocationVectorV1(Guid QuoteId, long VersionNo, long AllocationSetRevision,
    ImmutableArray<QuoteAllocationStampV1> Stamps)
{
    internal bool Matches(QuoteAllocationVectorV1 current) =>
        QuoteId == current.QuoteId && VersionNo == current.VersionNo &&
        AllocationSetRevision == current.AllocationSetRevision && Stamps.SequenceEqual(current.Stamps);
}

internal sealed record QuoteAllocatedRangeV1(string From, string To, string Net, string Tax);
internal sealed record QuoteAllocatedLineV1(Guid LineId, string RequestedQuantity, string UnitPrice,
    string Net, string Tax, string Gross, string RoundingAdjustment, ImmutableArray<QuoteAllocatedRangeV1> Ranges);
internal sealed record QuoteAllocationPlanV1(QuoteAllocationVectorV1 Vector, ImmutableArray<QuoteAllocatedLineV1> Lines);

internal static partial class FormalQuoteRulesV1
{
    private const int MaxRanges = 200;
    private const long MaxRevision = 9_007_199_254_740_991;

    private sealed record AllocationLine(QuoteLineV1 Line, BigInteger Quantity, BigInteger Price, int Digits, bool Batch)
    {
        internal List<(BigInteger From, BigInteger To)> Occupied { get; } = [];
    }

    // 只消费同一租户下已核实的封版和完整分配快照。此处不判断接受事实、授权或取消证明。
    internal static QuoteAllocationPlanV1 Allocate(QuoteVersionV1 version, QuoteAllocationSetV1 set,
        QuoteAllocationRequestV1[] requests)
    {
        if (version.QuoteId == Guid.Empty || version.VersionNo is < 1 or > MaxRevision ||
            set.QuoteId != version.QuoteId || set.AllocationSetRevision is < 1 or > MaxRevision ||
            set.Allocations == null || requests is not { Length: >= 1 and <= 200 } ||
            requests.Any(x => x == null) || requests.Select(x => x.LineId).Distinct().Count() != requests.Length)
            throw Invalid("QUOTE_ALLOCATION_INVALID");

        var sources = version.Sources;
        if (sources.PriceDigits is < 0 or > 6 || sources.MinorDigits is < 0 or > 4)
            throw Invalid("QUOTE_SOURCES_REQUIRED");
        var rate = TaxRate(sources);
        var lines = new Dictionary<Guid, AllocationLine>();
        var byId = sources.Lines.ToDictionary(x => x.LineId);
        foreach (var line in version.Body.Lines)
        {
            if (!byId.TryGetValue(line.LineId, out var source) || source.Unit is not { QuantityScale: >= 0 and <= 6 } unit ||
                !Reference(unit.Reference, "Main.UOM") || !Code(unit.Dimension) || !Code(unit.UnitKey) || line.Unit != unit.UnitKey)
                throw Invalid("QUOTE_LINE_SOURCE_INVALID");
            var quantity = Units(line.Quantity, unit.QuantityScale, true);
            var batch = unit.Dimension == "BATCH_COUNT" || unit.UnitKey == "BATCH_COUNT";
            if (batch && quantity != Scale) throw Invalid("QUOTE_ALLOCATION_BATCH_INVALID");
            lines.Add(line.LineId, new(line, quantity, Units(line.UnitPrice, sources.PriceDigits), unit.QuantityScale, batch));
        }

        var vector = ReadAllocations(version.VersionNo, set, lines);
        var result = ImmutableArray.CreateBuilder<QuoteAllocatedLineV1>(requests.Length);
        foreach (var request in requests.OrderBy(x => x.LineId))
        {
            if (!lines.TryGetValue(request.LineId, out var line)) throw Invalid("QUOTE_ALLOCATION_INVALID");
            result.Add(AllocateLine(line, request.RequestedQuantity, rate, sources.MinorDigits));
        }
        return new(vector, result.MoveToImmutable());
    }

    private static QuoteAllocationVectorV1 ReadAllocations(long versionNo, QuoteAllocationSetV1 set,
        Dictionary<Guid, AllocationLine> lines)
    {
        var stamps = new Dictionary<Guid, QuoteAllocationStampV1>();
        foreach (var item in set.Allocations)
        {
            // PREPARED 仅为意图。只有整份 OWNER_RELEASED 才能归还已经占用的坐标。
            if (item == null) throw Invalid("QUOTE_ALLOCATION_INVALID");
            if (item.State == "PREPARED") continue;
            var released = item.State == "OWNER_RELEASED";
            if (item.AllocationId == Guid.Empty || item.Revision is < 1 or > MaxRevision || !Hash(item.Digest) ||
                item.VersionNo < 1 || item.VersionNo > versionNo || !released && item.VersionNo != versionNo ||
                !released && item.State is not ("COMMITTED" or "UNKNOWN" or "CANCEL_PENDING" or "CANCEL_UNKNOWN") ||
                item.Ranges is not { Length: > 0 } || item.Ranges.Any(x => x == null || x.LineId == Guid.Empty))
                throw Invalid("QUOTE_ALLOCATION_INVALID");

            var ranges = new List<QuoteAllocationRangeV1>();
            foreach (var group in item.Ranges.GroupBy(x => x.LineId).OrderBy(x => x.Key))
            {
                // 旧版已释放的行可能已改量或移除，保留历史戳，不能拿新版单位重解旧版坐标。
                AllocationLine? line = null;
                if (item.VersionNo == versionNo && !lines.TryGetValue(group.Key, out line))
                    throw Invalid("QUOTE_ALLOCATION_INVALID");
                if (group.Count() > MaxRanges) throw Invalid("QUOTE_ALLOCATION_RANGE_LIMIT");
                var digits = line?.Digits ?? 6;
                BigInteger previous = 0;
                var sorted = group.Select(x => (Range: x, From: Units(x.From, digits), To: Units(x.To, digits)))
                    .OrderBy(x => x.From);
                foreach (var (range, from, to) in sorted)
                {
                    if (from >= to || line != null && to > line.Quantity) throw Invalid("QUOTE_ALLOCATION_RANGE_INVALID");
                    if (from < previous) throw Invalid("QUOTE_ALLOCATION_OVERLAP");
                    if (line is { Batch: true } && (from != 0 || to != Scale)) throw Invalid("QUOTE_ALLOCATION_BATCH_INVALID");
                    if (!released) line!.Occupied.Add((from, to));
                    previous = to;
                    ranges.Add(range);
                }
            }
            if (!stamps.TryAdd(item.AllocationId, new(item.AllocationId, item.VersionNo, item.Revision,
                item.Digest, item.State, Digest(ranges)))) throw Invalid("QUOTE_ALLOCATION_INVALID");
        }

        // 先检查整份快照，包括未请求的行和本次取足数量之后的区间。
        foreach (var line in lines.Values)
        {
            line.Occupied.Sort();
            for (var i = 1; i < line.Occupied.Count; i++)
                if (line.Occupied[i].From < line.Occupied[i - 1].To) throw Invalid("QUOTE_ALLOCATION_OVERLAP");
        }
        return new(set.QuoteId, versionNo, set.AllocationSetRevision, stamps.Values.OrderBy(x => x.AllocationId).ToImmutableArray());
    }

    private static QuoteAllocatedLineV1 AllocateLine(AllocationLine line, string requestedQuantity, BigInteger rate, int digits)
    {
        var quantity = Units(requestedQuantity, line.Digits, true);
        if (line.Batch && quantity != Scale) throw Invalid("QUOTE_ALLOCATION_BATCH_INVALID");
        var minor = BigInteger.Pow(10, digits);
        var ranges = ImmutableArray.CreateBuilder<QuoteAllocatedRangeV1>();
        var remaining = quantity;
        BigInteger cursor = 0, net = 0, tax = 0;

        // 末尾的零长哨兵让最后一个空档与中间空档走同一条路径。
        foreach (var (start, end) in line.Occupied.Append((line.Quantity, line.Quantity)))
        {
            if (cursor < start)
            {
                if (ranges.Count == MaxRanges) throw Invalid("QUOTE_ALLOCATION_RANGE_LIMIT");
                var to = BigInteger.Min(start, cursor + remaining);
                var left = Endpoint(cursor, line.Price, rate, minor);
                var right = Endpoint(to, line.Price, rate, minor);
                var partNet = right.Net - left.Net;
                var partTax = right.Tax - left.Tax;
                ranges.Add(new(FormatUnits(cursor, 6), FormatUnits(to, 6), Amount(partNet, digits), Amount(partTax, digits)));
                net += partNet;
                tax += partTax;
                remaining -= to - cursor;
                if (remaining.IsZero) break;
            }
            cursor = end;
        }
        if (!remaining.IsZero) throw Invalid("QUOTE_ALLOCATION_EXCEEDED");
        var adjustment = net - Endpoint(quantity, line.Price, rate, minor).Net;
        var signed = (adjustment.Sign < 0 ? "-" : "") + Amount(BigInteger.Abs(adjustment), digits);
        return new(line.Line.LineId, requestedQuantity, line.Line.UnitPrice!, Amount(net, digits), Amount(tax, digits),
            Amount(net + tax, digits), signed, ranges.ToImmutable());
    }
}
