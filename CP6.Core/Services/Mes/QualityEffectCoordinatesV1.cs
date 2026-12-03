using System.Globalization;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Mes;

internal static class QualityEffectCoordinatesV1
{
    internal static string Text(decimal value)
    {
        var text=value.ToString("0.############################",CultureInfo.InvariantCulture);
        _=Quantity(text);
        return text;
    }

    internal static QualityRangeV1[] Normalize(QualityRangeV1[] ranges) =>
        Ranges(ranges).Select(r => new QualityRangeV1(Text(r.From), Text(r.To))).ToArray();

    internal static bool Covers(QualityRangeV1[] authority, QualityRangeV1[] requested)
    {
        var allowed = Ranges(authority);
        return Ranges(requested).All(r => allowed.Any(a => a.From <= r.From && r.To <= a.To));
    }

    internal static bool Intersects(QualityRangeV1[] first, QualityRangeV1[] second)
    {
        var right = Ranges(second);
        return Ranges(first).Any(l => right.Any(r => l.From < r.To && r.From < l.To));
    }

    // 多个接收义务可以同时覆盖同一物理段。先求并集，再逐段核对原义务。
    internal static bool CoversTransferred(IEnumerable<QualityRangeV1[]> receivers,QualityRangeV1[] original)
    {
        var union=new List<(decimal From,decimal To)>();
        foreach(var r in receivers.SelectMany(r=>Ranges(r)).OrderBy(r=>r.From))
        {
            if (union.Count==0 || union[^1].To<r.From) union.Add(r);
            else union[^1]=(union[^1].From,Math.Max(union[^1].To,r.To));
        }
        return Ranges(original).All(r=>union.Any(a=>a.From<=r.From && a.To>=r.To));
    }

    // 转换由已批准单位 Owner 提供；只变换局部增量，然后加上该段永久起点。
    internal static QualityRangeV1[] Image(QualityEffectMappingV1 map, QualityRangeV1[] local,
        Func<decimal, decimal> convert, bool discrete)
    {
        if (map.Segments is not { Length: > 0 } || map.Segments.Any(s => s?.Local == null || s.Canonical == null))
            throw Error("EFFECT_MAPPING_UNAVAILABLE");
        var extent = Quantity(map.LocalExtent);
        var covered = Ranges(map.Segments.Select(s => s.Local).ToArray());
        if (covered.Length != 1 || covered[0] != (0m, extent)) throw Error("EFFECT_MAPPING_INCOMPLETE");
        _ = Ranges(map.Segments.Select(s => s.Canonical).ToArray());
        var requested = Ranges(local);
        if (requested[^1].To > extent) throw Error("COORDINATE_NOT_AUTHORIZED");
        var image = new List<QualityRangeV1>();
        foreach (var segment in map.Segments)
        {
            var (start, end) = Ranges([segment.Local])[0];
            var (origin, limit) = Ranges([segment.Canonical])[0];
            if (convert(end - start) != limit - origin) throw Error("UNIT_NOT_EXACT");
            foreach (var r in requested)
            {
                var left = Math.Max(r.From, start);
                var right = Math.Min(r.To, end);
                if (left >= right) continue;
                var from = origin + convert(left - start);
                var to = origin + convert(right - start);
                if (discrete && (from != decimal.Truncate(from) || to != decimal.Truncate(to))) throw Error("UNIT_NOT_EXACT");
                image.Add(new(Text(from), Text(to)));
            }
        }
        return Normalize(image.ToArray());
    }

    internal static QualityPopulationV1 Population(QualityPopulationV1 original, QualityEffectMappingV1 map,
        Func<decimal, decimal> convert)
    {
        if (original.Domain != map.Domain || original.Binding.Scope.Stage != map.Stage ||
            original.Binding.Scope.PopulationUnit != map.CanonicalUnit ||
            Ranges(original.Ranges).Sum(r => r.To - r.From) != Quantity(original.PopulationQuantity))
            throw Error("QAP_SOURCE_MISMATCH");
        var leaf = Image(map, [new("0", map.LocalExtent)], convert, original.UnitKind == "DISCRETE");
        if (original.Binding.Scope.SourceKind != "PURCHASE_RECEIPT") return original;
        if (!Covers(original.Ranges, leaf)) throw Error("SCOPE_NOT_COVERED");
        var count = Ranges(leaf).Sum(r => r.To - r.From);
        // 成员完整性证明保持原签发方的全集。抽样器在验证全集后按 P 选取实际成员。
        return original with { Ranges = leaf, PopulationQuantity = Text(count) };
    }
}
