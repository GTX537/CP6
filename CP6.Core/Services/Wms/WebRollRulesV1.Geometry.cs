using System.Numerics;
using static CP6.Core.Services.Wms.RmaRangeSetV1;

namespace CP6.Core.Services.Wms;

internal static partial class WebRollRulesV1
{
    private const int Scale = 100_000_000;
    private static readonly decimal[] Quantum = [1m, .1m, .01m, .001m, .0001m, .00001m, .000001m, .0000001m, .00000001m];

    private static bool Fits(decimal value, int digits = 8) =>
        digits is >= 0 and <= 8 && value >= 0 && value % Quantum[digits] == 0;

    private static bool IsQuantity(decimal value) => value < 10_000_000_000_000m && Fits(value);

    // 只对已核精度的非负量调用。分开处理整数和小数，避免大数放大时 decimal 先溢出或丢位。
    private static BigInteger Units(decimal value) =>
        (BigInteger)value * Scale + (BigInteger)(value % 1m * Scale);

    // 分子已按八位小数放大。先做整数除法并验余数，最后才构造可精确表示的 decimal。
    private static decimal? ExactQuotient(BigInteger numerator, BigInteger denominator)
    {
        var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
        if (!remainder.IsZero) return null;
        var scale = Scale;
        while (quotient > (BigInteger)decimal.MaxValue && scale > 1 && quotient % 10 == 0)
        {
            quotient /= 10;
            scale /= 10;
        }
        return quotient > (BigInteger)decimal.MaxValue ? null : (decimal)quotient / scale;
    }

    private static int Millimetres(string unit) => unit switch { "M" => 1000, "MM" => 1, _ => 0 };

    private static decimal? ConvertMeasure(Measure? measure, string target)
    {
        if (measure == null || !Fits(measure.Value) || Millimetres(measure.Unit) == 0 || Millimetres(target) == 0)
            return null;
        return ExactQuotient(Units(measure.Value) * Millimetres(measure.Unit), Millimetres(target));
    }

    internal static decimal? AreaM2(Measure width, Measure length)
    {
        if (width is not { Value: > 0 } || length is not { Value: > 0 } ||
            !Fits(width.Value) || !Fits(length.Value) || Millimetres(width.Unit) == 0 || Millimetres(length.Unit) == 0)
            return null;
        var product = Units(width.Value) * Millimetres(width.Unit) * Units(length.Value) * Millimetres(length.Unit);
        return ExactQuotient(product, (BigInteger)Scale * 1_000_000);
    }

    private static decimal? LengthM(decimal quantity, LengthMap map)
    {
        var length = ExactQuotient(Units(quantity) * Units(map.Numerator), Units(map.Denominator));
        if (length is not decimal value || !Fits(value, map.Subject.Profile.LengthScale)) return null;
        return ConvertMeasure(new(value, map.LengthUom), "M");
    }

    private static bool ValidShares(Stock? stock, decimal capacity)
    {
        if (stock == null || stock.Spans.IsDefault || !IsQuantity(stock.Quantity) || stock.Quantity > capacity)
            return false;
        decimal end = 0, sum = 0;
        foreach (var part in stock.Spans.OrderBy(s => s.From))
        {
            if (!IsQuantity(part.From) || !IsQuantity(part.To) || part.From < end ||
                part.To <= part.From || part.To > capacity) return false;
            sum += part.To - part.From;
            end = part.To;
        }
        return sum == stock.Quantity;
    }

    private static bool ValidMapping(Identity identity, LengthMap? map)
    {
        var source = identity.Source;
        var profile = identity.Profile;
        if (map is not { Distribution: "UNIFORM_OVER_DECLARED_SPANS", Coverage: "COMPLETE",
                Numerator: > 0, Denominator: > 0 } ||
            map.Subject != identity || map.BaseUom != source.Dimensions.BaseUom || map.LengthUom != profile.LengthUom ||
            !Fits(map.Numerator) || !Fits(map.Denominator)) return false;

        // 份额互斥、界内且合计等于整根数量，三者同时成立才证明没有断档。
        if (!ValidShares(new(source.Quantity, map.Spans), source.Quantity)) return false;
        var original = ConvertMeasure(identity.OriginalLength, "M");
        if (original is not > 0 || LengthM(source.Quantity, map) != original) return false;
        return identity.Threshold == null || identity.Threshold.Unit == profile.LengthUom &&
            Fits(identity.Threshold.Value, profile.LengthScale) && identity.Threshold.Value <= identity.OriginalLength.Value &&
            ConvertMeasure(identity.Threshold, "M") != null;
    }

    private static Balance? CurrentBalance(Identity identity, LengthMap map, Stock? physical, Stock? free)
    {
        var capacity = identity.Source.Quantity;
        if (physical == null || free == null || !ValidShares(physical, capacity) || !ValidShares(free, capacity) ||
            !Subset(free.Spans, physical.Spans) || LengthM(physical.Quantity, map) is not decimal remaining ||
            LengthM(free.Quantity, map) is not decimal available) return null;

        var original = ConvertMeasure(identity.OriginalLength, "M")!.Value;
        var state = remaining == 0 ? "EXHAUSTED"
            : remaining <= ConvertMeasure(identity.Threshold, "M") ? "REMNANT_CANDIDATE"
            : remaining == original ? "ACTIVE" : "IN_USE";
        return new(original, physical.Quantity, remaining, free.Quantity, available, state);
    }
}
