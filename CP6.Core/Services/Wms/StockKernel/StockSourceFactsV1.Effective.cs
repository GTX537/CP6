using System.Globalization;
using CP6.Core.EFDbContext;

namespace CP6.Core.Services.Wms.StockKernel;

internal static partial class StockSourceFactsV1
{
    private sealed record Explained(MovementRow Row, StockSourceMovementV1 Native, StockSourceMovementV1? Counter, bool Balanced)
    {
        internal void AppendTo(List<StockSourceFactV1> facts)
        {
            // 池仅用来锚定披露及分页。对方为另一库位时，由该库位自己的原生序列给出，不能重复记量。
            if (Counter is { Ordinal: 0 }) facts.Add(new(Row.PoolId, "MOVEMENT", Movement: Counter));
            facts.Add(new(Row.PoolId, "MOVEMENT", Movement: Native));
            if (Counter is { Ordinal: 1 }) facts.Add(new(Row.PoolId, "MOVEMENT", Movement: Counter));
        }
    }

    private static string LegId(Guid tenant, string owner, Guid operation, string line, int ordinal) =>
        StockPlanContractV1.Digest("STK-LEG/1", new { tenant, owner, operation, line, ordinal });

    private static Explained Explain(Guid tenant, MovementRow row, IEnumerable<MovementRange> ranges)
    {
        var grouped = ranges.ToLookup(r => r.Ordinal);
        StockSourceMovementV1 Leg(int? ordinal, string? kind, decimal? quantity, bool native)
        {
            var own = ordinal is int index ? grouped[index].OrderBy(r => r.RootId).ThenBy(r => r.Start).ToArray() : [];
            var accounts = own.Select(r => r.Account).Distinct().ToArray();
            var spans = own.Select(r => new ReturnStockSpanV1(r.RootId, Text(r.Start), Text(r.End))).ToArray();
            string? Id(int? n) => n is int value && row.LineKey != null
                ? LegId(tenant, row.OriginalOwner, row.OriginalId, row.LineKey, value) : null;
            var reverses = row.PriorOwner is { } owner && row.PriorId is Guid operation && row.PriorLine is { } key && ordinal is int n
                ? LegId(tenant, owner, operation, key, 1 - n) : null;
            var proven = row.WriteKind == "CORRECTION_APPLY"
                ? reverses is not null && row.PriorTicks == row.Ticks : reverses is null;
            DateTimeOffset? effectiveAt = proven && row.Ticks is long ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
            return new(native ? row.Id : null, native ? row.Sequence.ToString(CultureInfo.InvariantCulture) : null,
                row.OriginalId, row.OriginalOwner, row.Producer, row.ExecutionKey, row.WriteKind, row.ResultDigest,
                row.DimensionDigest, row.LineKey, ordinal, kind, quantity is decimal q ? Text(q) : null, row.UnitDigest,
                row.TransactionAt, native ? row.Price?.ToString(CultureInfo.InvariantCulture) : null, spans,
                Id(ordinal), Id(1 - ordinal), accounts.Length == 1 ? accounts[0] : null,
                effectiveAt, reverses, !row.Physical ? null : effectiveAt.HasValue ? "COMPLETE" : "UNKNOWN");
        }

        var location = Leg(row.Ordinal, row.LegKind, row.Quantity, true);
        if (!row.Physical) return new(row, location, null, row.Ordinal is null);
        var other = Leg(1 - row.Ordinal, row.OppositeKind, row.OppositeQuantity, false);
        var balanced = row.LegKind == "LOCATION" && row.OppositeKind != null && row.Quantity is decimal quantity &&
            row.OppositeQuantity == -quantity && location.AccountDigest != null && other.AccountDigest != null &&
            location.RootRanges.SequenceEqual(other.RootRanges) &&
            grouped[row.Ordinal!.Value].Sum(r => r.End - r.Start) == Math.Abs(quantity);
        return new(row, location, balanced && other.LegKind != "LOCATION" ? other : null, balanced);
    }

    private static async Task<string> Restate(CP6Context db, StockCommittedCutV1 cut, StockCommittedCutV1.PoolRow pool,
        Explained[] all, DateTimeOffset at, List<StockSourceFactV1> facts, CancellationToken ct)
    {
        string Unknown(string reason)
        {
            facts.Add(new(pool.Id, "POOL", Pool: PoolFact(pool, null, "UNKNOWN",
                StockAvailabilityProjectionV1.Unknown(pool.Id, reason))));
            return reason;
        }

        // 当前余额只用于校验已提交实物账是否完整，不能作为历史余额或计算起点。
        var physical = all.Where(m => m.Row.Physical).ToArray();
        if (pool.PendingVersion && !pool.HasStagedWrite) return Unknown(PendingBookUnproven);
        if (at > pool.ObservedAt || pool.UnexplainedMovements is { Length: > 0 } || physical.Length == 0 ||
            physical.Any(m => !m.Balanced || m.Native.EffectiveAt is null) ||
            physical.Sum(m => m.Row.Quantity!.Value) != pool.Physical)
            return Unknown("STOCK_EFFECTIVE_CUT_UNPROVEN");

        var selected = physical.Where(m => m.Native.EffectiveAt <= at).ToArray();
        var amount = selected.Sum(m => m.Row.Quantity!.Value);
        var rootIds = selected.SelectMany(m => m.Native.RootRanges).Select(s => s.RootId).Distinct().Order().ToArray();
        var roots = await ReadRoots(db, rootIds, cut.For(db), ct);
        var units = roots.Select(r => r.Dimensions.BaseUomRef).Distinct().ToArray();
        if (roots.Length != rootIds.Length || units.Length > 1)
            return Unknown("STOCK_NATIVE_HISTORY_UNPROVEN");

        var positions = await StockAvailabilityProjectionV1.Physical(db, pool.Id, cut, ct, at.UtcTicks);
        var slices = new List<ReturnStockSpanV1>();
        foreach (var root in positions.GroupBy(p => p.Root).OrderBy(g => g.Key))
        {
            decimal end = 0;
            foreach (var span in root.OrderBy(p => p.Start))
            {
                if (span.MissingTime || span.Balance != 1 || span.Start < end)
                    return Unknown("STOCK_ROOT_POSITION_MISMATCH");
                end = span.End;
            }
            var here = root.Where(p => p.Pool == pool.Id).Select(p => new RmaRangeSetV1.Segment(p.Start, p.End));
            foreach (var segment in RmaRangeSetV1.Union(here))
                slices.Add(new(root.Key, Text(segment.From), Text(segment.To)));
        }
        if (slices.Sum(s => StockRmaPostingV1.Number(s.To) - StockRmaPostingV1.Number(s.From)) != amount)
            return Unknown("STOCK_ROOT_POSITION_MISMATCH");

        // 旧的 Claim 和限制没有可证的业务时间。只发布实物位置，不沿用今天的控制、分配和可用量。
        const string reason = "STOCK_EFFECTIVE_CONTROLS_UNPROVEN";
        var book = PoolFact(pool, units.SingleOrDefault(), "UNKNOWN", StockAvailabilityProjectionV1.Unknown(pool.Id, reason))
            with { BookPhysical = Text(amount), BookCoverage = "COMPLETE" };
        facts.Add(new(pool.Id, "POOL", Pool: book));
        facts.AddRange(roots.Select(root => new StockSourceFactV1(pool.Id, "ROOT", Root: root)));
        facts.AddRange(slices.Select(span => new StockSourceFactV1(pool.Id, "SLICE", Slice: new(span, [], "UNKNOWN"))));
        foreach (var m in selected) m.AppendTo(facts);
        return reason;
    }
}
