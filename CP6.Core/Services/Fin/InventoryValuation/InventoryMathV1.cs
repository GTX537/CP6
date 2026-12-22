using System.Globalization;
using System.Numerics;
using CP6.Entity.Contracts.FinInventory;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

internal static class InventoryMathV1
{
    internal static string Digits(BigInteger x) => x.ToString(CultureInfo.InvariantCulture);
    internal static Fraction Qty(string wire) => ParseNumber(wire, InventoryDecimalProfile.NonNegativeQty12);
    internal static Fraction Money(string wire) => ParseNumber(wire, InventoryDecimalProfile.Decimal18);
    private static Fraction ParseNumber(string wire, InventoryDecimalProfile profile)
    {
        try
        {
            var parsed = InventoryDecimal.Parse(wire, profile).Value;
            return new(parsed.Coefficient, BigInteger.Pow(10, parsed.Scale));
        }
        catch (FormatException) { throw Stale("INV_GATE_PRECISION_INVALID"); }
    }

    // 只在计算边界和币种边界量化。池继续使用约分后的真值，显示值不能回流为下一笔成本。
    internal readonly record struct Fraction : IComparable<Fraction>
    {
        internal BigInteger N { get; }
        internal BigInteger D { get; }
        internal static Fraction Zero => new(0, 1);
        internal Fraction(BigInteger numerator, BigInteger denominator)
        {
            if (denominator <= 0) throw Stale("INV_GATE_ZERO_DENOMINATOR");
            var gcd = BigInteger.GreatestCommonDivisor(numerator, denominator);
            N = numerator / gcd;
            D = denominator / gcd;
        }
        public static Fraction operator +(Fraction a, Fraction b) => new(a.N * b.D + b.N * a.D, a.D * b.D);
        public static Fraction operator -(Fraction a, Fraction b) => a + -b;
        public static Fraction operator -(Fraction a) => new(-a.N, a.D);
        public static Fraction operator *(Fraction a, Fraction b) => new(a.N * b.N, a.D * b.D);
        public static Fraction operator /(Fraction a, Fraction b) => new(a.N * b.D, a.D * b.N);
        public int CompareTo(Fraction other) => (N * other.D).CompareTo(other.N * D);
        internal Fraction Abs() => new(BigInteger.Abs(N), D);
        internal BigInteger Units(int scale, string mode = "HALF_EVEN")
        {
            if (scale is < 0 or > 18 || mode is not ("HALF_EVEN" or "HALF_UP")) throw Stale("INV_GATE_ROUNDING_INVALID");
            var units = BigInteger.DivRem(BigInteger.Abs(N) * BigInteger.Pow(10, scale), D, out var rest);
            if (2 * rest > D || 2 * rest == D && (mode == "HALF_UP" || !units.IsEven)) units++;
            return N.Sign * units;
        }
        internal Fraction Quantize() => new(Units(18), BigInteger.Pow(10, 18));
        internal string Wire() => InventoryDecimalValue.FromParts(Units(18), 18).ToString();
        internal string Fixed(int scale) => Format(Units(scale), scale);
    }

    private static string Format(BigInteger value, int scale)
    {
        var text = Digits(BigInteger.Abs(value)).PadLeft(scale + 1, '0');
        return (value.Sign < 0 ? "-" : "") + (scale == 0 ? text : text.Insert(text.Length - scale, "."));
    }

    internal sealed record Revision(string PoolId, [property: System.Text.Json.Serialization.JsonPropertyName("revision")] long RevisionNumber, long PreviousRevision,
        string BeforeQty, string BeforeUnroundedValue, string DeltaQty, string DeltaUnroundedValue,
        string AfterQty, string AfterUnroundedValue, string State, string? ExactAverageNumerator,
        string? ExactAverageDenominator, string? DisplayAverage18, string? DiscardedRemainderNumerator,
        string? DiscardedRemainderDenominator, string RowVersion);

    internal readonly record struct Balance(Fraction Quantity, Fraction Value)
    {
        internal static Balance Empty => new(Fraction.Zero, Fraction.Zero);
        internal Balance Move(Fraction quantity, Fraction value)
        {
            var after = new Balance(Quantity + quantity, Value + value);
            if (after.Quantity.N.Sign < 0 || after.Value.N.Sign < 0) throw Stale("INV_GATE_POOL_UNDERFLOW");
            if (after.Quantity == Fraction.Zero && after.Value != Fraction.Zero) throw Stale("MAVG_EMPTY_NONZERO_VALUE");
            return after;
        }
        internal Balance Issue(Fraction take)
        {
            if (take.N.Sign <= 0 || take.CompareTo(Quantity) > 0) throw Stale("INV_GATE_POOL_UNDERFLOW");
            return Move(-take, -(Value * take / Quantity));
        }
        internal Revision Snapshot(string pool, long number, Balance before)
        {
            var empty = Quantity == Fraction.Zero;
            if (empty && Value != Fraction.Zero) throw Stale("MAVG_EMPTY_NONZERO_VALUE");
            Fraction? average = empty ? null : Value / Quantity;
            var remainder = average - average?.Quantize();
            return new(pool, number, number - 1, before.Quantity.Wire(), before.Value.Wire(),
                (Quantity - before.Quantity).Wire(), (Value.Quantize() - before.Value.Quantize()).Wire(),
                Quantity.Wire(), Value.Wire(), empty ? "EMPTY" : "ACTIVE",
                average is { } avg ? Digits(avg.N) : null, average is { } a ? Digits(a.D) : null,
                average?.Fixed(18), remainder is { } r ? Digits(r.N) : null, remainder is { } rem ? Digits(rem.D) : null,
                Hash(new { pool, number, quantity = Quantity.Wire(), numerator = Digits(Value.N), denominator = Digits(Value.D) }));
        }
    }

    internal sealed record Rounded(string Raw, string RoundedBefore, string Residue, string Final, int Rank);

    // 调用方按完整层序和行键提供输入。相同绝对余数保持该次序。
    internal static Rounded[] Round(Fraction[] raw, int scale, string mode, BigInteger? targetUnits = null,
        Fraction[]? exact = null)
    {
        if (scale is < 0 or > 8 || raw.Length is < 1 or > 500) throw Stale("INV_GATE_ROUNDING_INVALID");
        var units = raw.Select(x => x.Units(scale, mode)).ToArray();
        var total = targetUnits ?? raw.Aggregate(Fraction.Zero, (a, b) => a + b).Units(scale, mode);
        var diff = total - units.Aggregate(BigInteger.Zero, (a, b) => a + b);
        var result = new Rounded[raw.Length];
        var place = BigInteger.Pow(10, scale);
        var order = Enumerable.Range(0, raw.Length)
            .OrderByDescending(i => ((exact ?? raw)[i] - new Fraction(units[i], place)).Abs());
        if (BigInteger.Abs(diff) > raw.Length) throw Stale("INV_GATE_ROUNDING_INVALID");
        var rank = 0;
        foreach (var i in order)
        {
            rank++;
            var canAdjust = raw[i].N.Sign != 0 && !(diff.Sign < 0 && raw[i].N.Sign > 0 && units[i].IsZero);
            var delta = canAdjust ? diff.Sign : 0;
            diff -= delta;
            result[i] = new(raw[i].Wire(), Format(units[i], scale), Format(delta, scale), Format(units[i] + delta, scale), rank);
        }
        if (!diff.IsZero) throw Stale("INV_GATE_ROUNDING_INVALID");
        return result;
    }

    internal static Fraction[] Allocate(Fraction total, Fraction[] weights)
    {
        var sum = weights.Aggregate(Fraction.Zero, (a, b) => a + b);
        if (sum.N.Sign <= 0 || weights.Any(w => w.N.Sign < 0)) throw Stale("INV_GATE_ZERO_DENOMINATOR");
        var last = Array.FindLastIndex(weights, w => w.N.Sign > 0);
        var remaining = total.Quantize();
        var values = new Fraction[weights.Length];
        for (var i = 0; i < weights.Length; i++)
        {
            var next = (total * weights[i] / sum).Quantize();
            values[i] = i == last || next.Abs().CompareTo(remaining.Abs()) > 0 ? remaining : next;
            remaining -= values[i];
        }
        return values;
    }
}
