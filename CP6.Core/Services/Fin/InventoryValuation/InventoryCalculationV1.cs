using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryMathV1;
using static CP6.Core.Services.Fin.InventoryValuation.MeasureAuthorityV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

internal static class InventoryCalculationV1
{
    private sealed record Slice(MeasureLayerV1 Layer, Fraction Before, Fraction Take, MeasureRangeV1[] Ranges, Fraction Actual);
    private readonly record struct Span(Fraction Start, Fraction End)
    {
        internal Fraction Length => End - Start;
        internal MeasureRangeV1 Wire => new(Start.Wire(), End.Wire());
    }

    private static Span[] Intervals(MeasureRangeV1[] ranges, Fraction limit)
    {
        var result = ranges.Select(r => r == null ? throw Stale("INV_GATE_ALLOCATION_INVALID") :
            new Span(Qty(r.From), Qty(r.To))).OrderBy(x => x.Start).ToArray();
        var cursor = Fraction.Zero;
        foreach (var r in result)
        {
            if (r.Start.CompareTo(cursor) < 0 || r.Length.N.Sign <= 0 || r.End.CompareTo(limit) > 0)
                throw Stale("INV_GATE_ALLOCATION_OVERLAP");
            cursor = r.End;
        }
        return result;
    }

    private static Span[] Free(MeasureLayerV1 layer)
    {
        var limit = Qty(layer.OriginalQty);
        var start = Fraction.Zero;
        var free = new List<Span>();
        foreach (var used in Intervals(layer.Used, limit))
        {
            if (start != used.Start) free.Add(new(start, used.Start));
            start = used.End;
        }
        if (start != limit) free.Add(new(start, limit));
        return free.ToArray();
    }

    private static Fraction Sum(IEnumerable<Fraction> values) => values.Aggregate(Fraction.Zero, (a, b) => a + b);
    private static Fraction Min(Fraction a, Fraction b) => a.CompareTo(b) <= 0 ? a : b;

    private static Span[] Prefix(Span[] free, Fraction take)
    {
        var result = new List<Span>();
        foreach (var range in free)
        {
            if (take == Fraction.Zero) break;
            var size = Min(take, range.Length);
            result.Add(new(range.Start, range.Start + size));
            take -= size;
        }
        if (take != Fraction.Zero) throw Stale("INV_GATE_ALLOCATION_INVALID");
        return result.ToArray();
    }

    private static Span[] Specified(LayerAllocationV1 allocation, MeasureLayerV1 layer, Span[] free)
    {
        if (!SameReference(allocation.LayerRef, layer.LayerRef) || !SameReference(allocation.SourcePortionRef, layer.SourcePortionRef) ||
            allocation.ExpectedLayerVersion != layer.Version || allocation.Currency != layer.Currency || allocation.Uom != layer.Uom)
            throw Stale("INV_GATE_ALLOCATION_INVALID");
        var spans = Intervals(allocation.Ranges, Qty(layer.OriginalQty));
        if (Sum(spans.Select(x => x.Length)) != Qty(allocation.Quantity) ||
            spans.Any(r => !free.Any(f => f.Start.CompareTo(r.Start) <= 0 && r.End.CompareTo(f.End) <= 0)))
            throw Stale("INV_GATE_ALLOCATION_OVERLAP");
        return spans;
    }

    private static MeasureLayerV1[] Ordered(MeasureLayerV1[] input) => input.OrderBy(x => x.AvailableAt)
        .ThenBy(x => x.OccurredAt).ThenBy(x => x.SourceOwner, StringComparer.Ordinal)
        .ThenBy(x => x.SourceType, StringComparer.Ordinal).ThenBy(x => x.SourceId, StringComparer.Ordinal)
        .ThenBy(x => x.SourceLineId, StringComparer.Ordinal).ThenBy(x => x.SourceVersion, StringComparer.Ordinal)
        .ThenBy(x => Id(x.LayerId), StringComparer.Ordinal).ToArray();

    internal static CalculationV1 Calculate(MeasureInputV1 input, MeasureLayerV1[] layers, Balance before,
        long version, DateTimeOffset at)
    {
        Require(input, at);
        var moving = input.Method == "MOVING_AVERAGE";
        var remaining = Qty(input.Quantity);
        var slices = new List<Slice>();
        var specific = new Dictionary<Guid, LayerAllocationV1>();
        if (input.Specific != null)
            foreach (var a in input.Specific.Allocations)
                if (!Guid.TryParse(a.LayerRef.Id, out var layerId) || !specific.TryAdd(layerId, a))
                    throw Stale("INV_GATE_ALLOCATION_OVERLAP");

        var available = Fraction.Zero;
        var actualPool = Fraction.Zero;
        if (layers.Select(x => x.LayerId).Distinct().Count() != layers.Length) throw Stale("INV_GATE_BALANCE_UNKNOWN");
        foreach (var layer in Ordered(layers))
        {
            if (layer.Currency != input.Currency || layer.Uom != input.Uom || Qty(layer.OriginalQty).N.Sign <= 0)
                throw Stale("INV_GATE_LAYER_MISMATCH");
            var free = Free(layer);
            var quantity = Sum(free.Select(x => x.Length));
            available += quantity;
            var raw = Money(layer.OriginalRaw);
            var original = Qty(layer.OriginalQty);
            var balance = raw * quantity / original;
            actualPool += balance;
            if (quantity == Fraction.Zero) continue;
            if (layer.AvailableAt > input.OccurredAt || layer.OccurredAt > input.OccurredAt)
            {
                // 不能用未来交易形成的均价回算历史出库。
                if (moving) return Wait("BLOCKED", "FUTURE_LAYER");
                continue;
            }
            if (remaining == Fraction.Zero) continue;
            Span[] selected;
            if (input.Specific != null)
            {
                if (!specific.Remove(layer.LayerId, out var allocation)) continue;
                selected = Specified(allocation, layer, free);
                // 外币单价必须按已提交的当前汇率还原原层本币金额，不能在计量时重复换汇。
                if (allocation.Fx is { } fx && SpecificUnit(input, allocation, fx, at) * original != raw)
                    throw Stale("INV_GATE_FX_INVALID");
            }
            else selected = Prefix(free, Min(quantity, remaining));
            var take = Sum(selected.Select(x => x.Length));
            if (take.N.Sign <= 0 || take.CompareTo(remaining) > 0) throw Stale("INV_GATE_ALLOCATION_INVALID");
            // 以两次余额之差计算，任意精度的最后一个份额都能带走全部计算尾数。
            var actual = balance.Quantize() - (raw * (quantity - take) / original).Quantize();
            slices.Add(new(layer, quantity, take, selected.Select(x => x.Wire).ToArray(), actual));
            remaining -= take;
        }
        if (available != before.Quantity || !moving && actualPool != before.Value) throw Stale("INV_GATE_BALANCE_UNKNOWN");
        if (input.Specific != null && (specific.Count != 0 || remaining != Fraction.Zero))
            throw Stale("INV_GATE_ALLOCATION_INVALID");
        var actualTake = Qty(input.Quantity) - remaining;
        var after = actualTake == Fraction.Zero ? before : moving ? before.Issue(actualTake) :
            before.Move(-actualTake, -Sum(slices.Select(s => Money(s.Layer.OriginalRaw) * s.Take / Qty(s.Layer.OriginalQty))));
        var values = moving && slices.Count != 0
            ? Allocate(before.Value.Quantize() - after.Value.Quantize(), slices.Select(s => s.Take).ToArray()).ToList()
            : slices.Select(s => s.Actual).ToList();

        if (remaining.N.Sign > 0)
        {
            if (input.NegativeRule == "BLOCK") return Wait("BLOCKED", "MISSING_LAYERS");
            if (input.NegativeRule == "PENDING_MISSING_LAYERS") return Wait("PENDING", "PENDING_MISSING_LAYERS");
            var advance = input.Advance!;
            if (!advance.Valid(input.Uom, input.Currency, remaining, at)) throw Stale("INV_GATE_PROVISIONAL_UNPROVEN");
            var amount = Money(advance.Cost.UnitValue) * remaining;
            if (amount != amount.Quantize()) throw Stale("INV_GATE_PRECISION_INVALID");
            var temporary = new MeasureLayerV1(input.WorkId, Ref(Owner, Id(input.WorkId), "1", new { input.WorkId, advance }),
                Ref("MAIN-FINANCE", advance.Approval.Id, advance.Approval.Version, advance), Guid.Empty, Guid.Empty,
                input.OccurredAt, input.OccurredAt, "MAIN-FINANCE", "PROVISIONAL", Id(input.WorkId), Id(input.WorkId), "1",
                1, remaining.Wire(), amount.Wire(), input.Currency, input.Uom, [], true);
            slices.Add(new(temporary, remaining, remaining, [new("0", remaining.Wire())], amount));
            values.Add(amount);
        }
        if (slices.Count is < 1 or > 500) throw Stale("INV_GATE_LAYER_COUNT");
        // 仅移动平均按整池前后余额结转。逐层计价只舍入本次份额合计，未选层不参加尾差分配。
        var target = moving
            ? before.Value.Units(input.Scale, input.Rounding) - after.Value.Units(input.Scale, input.Rounding)
            : Sum(values).Units(input.Scale, input.Rounding);
        if (moving && remaining.N.Sign > 0) target += values[^1].Units(input.Scale, input.Rounding);
        var costs = Round(values.ToArray(), input.Scale, input.Rounding, target);
        var uses = slices.Select((s, i) => new MeasureUseV1(s.Layer.LayerId, s.Layer.LayerRef, s.Layer.SourcePortionRef,
            s.Layer.ReceiptId, s.Layer.PartId, s.Layer.Version, s.Before.Wire(), s.Take.Wire(), (s.Before - s.Take).Wire(),
            s.Ranges, costs[i], s.Layer.Provisional)).ToArray();
        var lines = new List<MeasureLineV1>();
        var inventory = input.Standard == null ? values.ToArray() :
            slices.Select(s => s.Take * Money(input.Standard.Cost.UnitValue)).ToArray();
        if (inventory.Any(x => x.Quantize() != x)) throw Stale("INV_GATE_PRECISION_INVALID");
        var total = Add("INVENTORY", inventory, input.Standard == null ? target : null);
        var variance = input.Standard == null ? Fraction.Zero : Add("VARIANCE", values.Zip(inventory, (a, b) => a - b).ToArray(), target - total.Units(input.Scale));
        var extra = Fraction.Zero;
        foreach (var charge in input.Charges.OrderBy(c => c.Kind, StringComparer.Ordinal))
        {
            var weights = charge.Basis switch
            {
                "QUANTITY" => slices.Select(s => s.Take).ToArray(),
                "VALUE" => values.ToArray(),
                _ => Explicit(charge.Weights, slices)
            };
            var chargeValue = Charge(input, charge, at);
            var amounts = Allocate(chargeValue, weights);
            var weightSum = Sum(weights);
            extra += Add(charge.Kind, amounts, exact: weights.Select(w => chargeValue * w / weightSum).ToArray());
        }
        var state = uses.Any(x => x.Provisional) ? "PROVISIONAL" : "APPLIED";
        return new(new(state, null, input.Method, input.Item, input.Currency, input.Uom, input.Quantity, input.PoolKey,
            version, after.Snapshot(input.PoolKey, version + 1, before), uses, lines.ToArray(),
            total.Fixed(input.Scale), variance.Fixed(input.Scale), extra.Fixed(input.Scale),
            (total + variance + extra).Fixed(input.Scale)), after);

        Fraction Add(string kind, Fraction[] amounts, System.Numerics.BigInteger? targetUnits = null, Fraction[]? exact = null)
        {
            var rounded = Round(amounts, input.Scale, input.Rounding, targetUnits, exact);
            lines.AddRange(rounded.Select((r, i) => new MeasureLineV1(kind, slices[i].Layer.LayerId, r)));
            return Sum(rounded.Select(r => Money(r.Final)));
        }
        CalculationV1 Wait(string state, string reason) => new(new(state, reason, input.Method, input.Item,
            input.Currency, input.Uom, input.Quantity, input.PoolKey, version, null, [], [], null, null, null, null), before);
    }

    private static Fraction[] Explicit(MeasureWeightV1[] weights, List<Slice> slices)
    {
        var byLayer = new Dictionary<Guid, Fraction>();
        foreach (var row in weights)
            if (row == null || !byLayer.TryAdd(row.LayerId, Money(row.Weight))) throw Stale("INV_GATE_CHARGE_INVALID");
        if (byLayer.Count != slices.Count) throw Stale("INV_GATE_CHARGE_INVALID");
        return slices.Select(s => byLayer.TryGetValue(s.Layer.LayerId, out var value)
            ? value : throw Stale("INV_GATE_CHARGE_INVALID")).ToArray();
    }
}
