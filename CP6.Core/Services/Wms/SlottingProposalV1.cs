using System.Collections.Immutable;
using System.Numerics;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.SlottingValuesV1;

namespace CP6.Core.Services.Wms;

internal static class SlottingProposalV1
{
    private static OrderPriceCorrectionException Invalid(string code = "SLOT_SELECTION_INVALID") => new(code, 400);

    internal static SlottingPreviewV1 Freeze(SlottingAnalysisV1 analysis,
        SlottingSelectionV1 selection, SlottingDraftV1? previous)
    {
        if (analysis.State != "COMPLETE" || analysis.Basis is not { } basis || analysis.Digest == null)
            return new(analysis, null, analysis.State);
        if (previous != null && (previous.PlanId != basis.PlanId || previous.AnalysisId != basis.AnalysisId
            || previous.Scope != basis.Scope || previous.AnalysisDigest != analysis.Digest || previous.SourceCut != basis.SourceCut
            || previous.Version is < 1 or long.MaxValue || previous.Moves.IsDefault || previous.Omitted.IsDefault
            || previous.Digest != Digest(previous)))
            throw new OrderPriceCorrectionException("SLOT_PROPOSAL_STALE", 412);

        if (selection.Moves.IsDefault || selection.Omitted.IsDefault) throw Invalid();
        var remaining = analysis.Rows.ToDictionary(r => r.Frequency.LineKey, StringComparer.Ordinal);
        foreach (var omission in selection.Omitted)
            if (string.IsNullOrWhiteSpace(omission.Reason) || !remaining.Remove(omission.LineKey)) throw Invalid();

        var moves = ImmutableArray.CreateBuilder<SlottingFrozenMoveV1>(selection.Moves.Length);
        var ranges = new List<ChosenSpan>();
        var capacity = new CapacityBudget();
        foreach (var move in selection.Moves.OrderBy(m => m.LineKey, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(move.Reason) || !remaining.Remove(move.LineKey, out var row)
                || row.Frequency.Dimension != Normalize(move.Stock.Dimension) || move.Spans.IsDefaultOrEmpty)
                throw Invalid();

            var source = move.Stock.Source;
            var target = move.Target;
            if (!CompleteReferences(source.LocationRef, source.KindRef, source.ConditionRef, target.LocationRef, target.KindRef,
                    target.ConditionRef, move.Stock.Observation) || move.Stock.Available.IsDefaultOrEmpty)
                return new(analysis, null, "UNKNOWN");
            if (source.Blocked || target.Blocked || Identity(source.LocationRef) == Identity(target.LocationRef))
                return new(analysis, null, "NO_ELIGIBLE_TARGET");

            if (move.Capacities.IsDefaultOrEmpty || move.Capacities.Any(c =>
                    !CompleteReferences(c.TargetRef, c.Domain, c.Metric, c.Unit, c.Observation)))
                return new(analysis, null, "UNKNOWN");
            var capacities = NormalizeArray(move.Capacities, CapacityBudget.NormalizeBasis);
            var blocker = capacity.Include(Normalize(target.LocationRef), capacities);
            if (blocker != null) return new(analysis, null, blocker);

            var selected = NormalizeSpans(move.Spans);
            var available = NormalizeSpans(move.Stock.Available);
            var quantity = BigInteger.Zero;
            foreach (var span in selected)
            {
                var (lo, hi) = Bounds(span);
                if (!available.Any(a => Covers(a, span.RootRef, lo, hi)))
                    throw Invalid("SLOT_SPAN_OUTSIDE_SOURCE");
                ranges.Add(new(span.RootRef, Normalize(source.LocationRef), row.Frequency.Dimension, lo, hi));
                quantity += hi - lo;
            }
            // 汇总展示可以有 30 位整数，单次拟移量仍最多 13 位整数、8 位小数。
            if (quantity >= BigInteger.Pow(10, 21)) throw Invalid("SLOT_QUANTITY_INVALID");
            var frozen = move with
            {
                Stock = move.Stock with { Available = available, Source = Place(source),
                    Dimension = row.Frequency.Dimension, Observation = Normalize(move.Stock.Observation!) },
                Target = Place(target), Spans = selected,
                Capacities = capacities
            };
            moves.Add(new(frozen, StockDirectMoveValuesV1.Text(quantity)));
        }

        if (remaining.Count != 0) throw Invalid();
        CheckDisjoint(ranges);
        var draft = new SlottingDraftV1(basis.Scope, basis.AnalysisId, basis.PlanId, basis.SourceCut,
            analysis.Digest, (previous?.Version ?? 0) + 1, previous?.Digest, moves.MoveToImmutable(),
            [.. selection.Omitted.OrderBy(o => o.LineKey, StringComparer.Ordinal)], "");
        return new(analysis, draft with { Digest = Digest(draft) }, null);
    }

    private static string Digest(SlottingDraftV1 draft) =>
        StockPlanContractV1.Digest("SLOT-PROPOSAL-DRAFT/1", draft with { Digest = "" });

    private static (string Owner, string Id) Identity(StockRefV1 r) => (r.Owner, Normalize(r).Id);

    private static SlottingPlaceV1 Place(SlottingPlaceV1 place) => place with
    {
        LocationRef = Normalize(place.LocationRef), KindRef = Normalize(place.KindRef!),
        ConditionRef = Normalize(place.ConditionRef!)
    };

    private static ImmutableArray<StockSpanV1> NormalizeSpans(ImmutableArray<StockSpanV1> spans)
    {
        if (spans.Any(s => !CompleteReferences(s.RootRef))) throw Invalid("SLOT_SPAN_INVALID");
        return NormalizeArray(spans, s => s with { RootRef = Normalize(s.RootRef) });
    }

    private static ImmutableArray<T> NormalizeArray<T>(ImmutableArray<T> values, Func<T, T> normalize)
    {
        ImmutableArray<T>.Builder? changed = null;
        for (var i = 0; i < values.Length; i++)
        {
            var value = normalize(values[i]);
            if (EqualityComparer<T>.Default.Equals(values[i], value)) continue;
            changed ??= values.ToBuilder();
            changed[i] = value;
        }
        return changed == null ? values : changed.ToImmutable();
    }

    private static (BigInteger From, BigInteger To) Bounds(StockSpanV1 span)
    {
        if (!TryTotal(span.From, out var from) || !TryTotal(span.To, out var to)
            || to <= from || to >= BigInteger.Pow(10, 21)) throw Invalid("SLOT_SPAN_INVALID");
        return (from, to);
    }

    private static bool Covers(StockSpanV1 available, StockRefV1 root, BigInteger from, BigInteger to)
    {
        if (available.RootRef != root) return false;
        var bounds = Bounds(available);
        return bounds.From <= from && to <= bounds.To;
    }

    private sealed record ChosenSpan(StockRefV1 Root, StockRefV1 Source, SlottingDimensionV1 Dimension,
        BigInteger From, BigInteger To);

    private static void CheckDisjoint(IEnumerable<ChosenSpan> ranges)
    {
        // 同一原根跨行一起核对。不同版本或来源不能把同一份额拆成两个独立桶。
        foreach (var group in ranges.GroupBy(s => Identity(s.Root)))
        {
            var first = group.First();
            var end = BigInteger.Zero;
            foreach (var span in group.OrderBy(s => s.From))
            {
                if (span.From < end) throw Invalid("SLOT_SPAN_OVERLAP");
                if (span.Root != first.Root || span.Source != first.Source
                    || span.Dimension != first.Dimension) throw Invalid("SLOT_ROOT_CONFLICT");
                end = span.To;
            }
        }
    }

    private sealed class CapacityBudget
    {
        private readonly record struct Key((string, string) Domain, (string, string) Metric);
        private readonly Dictionary<Key, (SlottingCapacityV1 Basis, BigInteger Used)> totals = [];

        internal static SlottingCapacityV1 NormalizeBasis(SlottingCapacityV1 value) => value with
        {
            TargetRef = Normalize(value.TargetRef), Domain = Normalize(value.Domain), Metric = Normalize(value.Metric),
            Unit = Normalize(value.Unit), Observation = Normalize(value.Observation)
        };

        // 同域同指标共享一次可用量。目标可以不同，版本、计量单位和观察原件必须一致。
        internal string? Include(StockRefV1 target, ImmutableArray<SlottingCapacityV1> capacities)
        {
            var seen = new HashSet<Key>();
            foreach (var c in capacities)
            {
                if (c.TargetRef != target || !TryTotal(c.Required, out var required) || c.Mode is not ("LIMITED" or "UNLIMITED")
                    || c.Mode == "UNLIMITED" && c.Free != null) return "UNKNOWN";
                var key = new Key(Identity(c.Domain), Identity(c.Metric));
                if (!seen.Add(key)) return "UNKNOWN";
                var used = required;
                if (totals.TryGetValue(key, out var prior))
                {
                    if ((prior.Basis with { TargetRef = c.TargetRef, Required = c.Required }) != c)
                        return "UNKNOWN";
                    used += prior.Used;
                }
                if (c.Mode == "LIMITED")
                {
                    if (!TryTotal(c.Free, out var free)) return "UNKNOWN";
                    if (used > free) return "NO_ELIGIBLE_TARGET";
                }
                totals[key] = (c, used);
            }
            return null;
        }
    }
}
