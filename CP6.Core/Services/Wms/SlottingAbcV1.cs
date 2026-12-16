using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms.StockKernel;

namespace CP6.Core.Services.Wms;

internal static class SlottingAbcV1
{
    private const string Algorithm = "SLOT_PREFIX_LT_V1";
    private static readonly SlottingAnalysisV1 Unknown = new("UNKNOWN", Algorithm, null, [], null, null);

    // 输入是已按发生政策汇总的同一窗口。缺失或部分来源不能当作已知空集。
    internal static SlottingAnalysisV1 Classify(SlottingInputV1 input)
    {
        if (input.Cut is not { Coverage: "COMPLETE", Rows.IsDefault: false } cut
            || cut.Scope != input.Scope || cut.From != input.From || cut.To != input.To
            || !SlottingValuesV1.CompleteReferences(cut.SourceCut, cut.OccurrencePolicy, cut.CorrectionPolicy))
            return Unknown;

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var totals = new Dictionary<SlottingDimensionV1, BigInteger>();
        var originals = new Dictionary<(string Owner, string Id, string Version), StockRefV1>();
        var rows = new List<SlottingFrequencyV1>(cut.Rows.Length);
        Int128 total = 0;
        foreach (var row in cut.Rows)
        {
            var d = row.Dimension;
            if (string.IsNullOrWhiteSpace(row.LineKey) || !keys.Add(row.LineKey) || row.OutCount < 0
                || !SlottingValuesV1.CompleteReferences(d.Product, d.Technical, d.Owner, d.BaseUom)
                || !SlottingValuesV1.TryTotal(row.OutQuantity, out var quantity)
                || (row.OutCount == 0) != quantity.IsZero)
                return Unknown;

            d = SlottingValuesV1.Normalize(d);
            // 相同身份版本出现两个原件时，不能按摘要另开一组继续排名。
            foreach (var reference in new[] { d.Product, d.Technical, d.Owner, d.BaseUom })
            {
                var key = (reference.Owner, reference.Id, reference.Version);
                if (!originals.TryAdd(key, reference) && originals[key] != reference) return Unknown;
            }
            var sum = totals.GetValueOrDefault(d) + quantity;
            if (sum >= BigInteger.Pow(10, 38)) return Unknown;
            totals[d] = sum;
            total += row.OutCount;
            rows.Add(row with { Dimension = d });
        }

        var ordered = rows.OrderByDescending(r => r.OutCount)
            .ThenBy(r => r.Dimension.Product, ReferenceOrder)
            .ThenBy(r => r.Dimension.Technical, ReferenceOrder)
            .ThenBy(r => r.Dimension.Owner, ReferenceOrder)
            .ThenBy(r => r.Dimension.BaseUom, ReferenceOrder)
            .ThenBy(r => r.LineKey, StringComparer.Ordinal);

        Int128 prefix = 0;
        var ranked = ImmutableArray.CreateBuilder<SlottingRankV1>(rows.Count);
        foreach (var row in ordered)
        {
            // 加入本行前比较精确整数。行数上限为 Int32，次数为 Int64，乘 100 仍在 Int128 内。
            var rank = row.OutCount == 0 ? "C" : prefix * 100 < total * 80 ? "A"
                : prefix * 100 < total * 95 ? "B" : "C";
            ranked.Add(new(row, prefix.ToString(CultureInfo.InvariantCulture), rank,
                StockDirectMoveValuesV1.Text(totals[row.Dimension])));
            prefix += row.OutCount;
        }

        var result = ranked.MoveToImmutable();
        var count = total.ToString(CultureInfo.InvariantCulture);
        var basis = new SlottingBasisV1(input.Scope, input.AnalysisId, input.PlanId, input.From, input.To,
            SlottingValuesV1.Normalize(cut.SourceCut!), SlottingValuesV1.Normalize(cut.OccurrencePolicy!),
            SlottingValuesV1.Normalize(cut.CorrectionPolicy!));
        var digest = StockPlanContractV1.Digest("SLOT-ANALYSIS/1", new { Basis = basis, Algorithm, TotalCount = count, Rows = result });
        return new(total == 0 ? "NO_SAMPLE" : "COMPLETE", Algorithm, count, result, basis, digest);
    }

    private static readonly IComparer<StockRefV1> ReferenceOrder = Comparer<StockRefV1>.Create((x, y) =>
    {
        var order = string.CompareOrdinal(x.Owner, y.Owner);
        if (order == 0) order = string.CompareOrdinal(x.Id, y.Id);
        return order != 0 ? order : string.CompareOrdinal(x.Version, y.Version);
    });
}

internal static class SlottingValuesV1
{
    // 只校验原件引用的结构，来源真伪和完整范围由上游读取方负责。
    internal static bool CompleteReferences(params StockRefV1?[] references) => references.All(r =>
        r is { Digest.Length: 64 } && r.Digest.All(Uri.IsHexDigit) && r.Digest.Any(c => c != '0')
        && !string.IsNullOrWhiteSpace(r.Owner) && !string.IsNullOrWhiteSpace(r.Id)
        && !string.IsNullOrWhiteSpace(r.Version) && !string.IsNullOrWhiteSpace(r.DigestDomain)
        && !string.IsNullOrWhiteSpace(r.CodecVersion) && (!Guid.TryParse(r.Id, out var id) || id != Guid.Empty));

    internal static StockRefV1 Normalize(StockRefV1 r) =>
        Guid.TryParse(r.Id, out var id) ? r with { Id = id.ToString("D") } : r;

    internal static SlottingDimensionV1 Normalize(SlottingDimensionV1 d) =>
        new(Normalize(d.Product), Normalize(d.Technical), Normalize(d.Owner), Normalize(d.BaseUom));

    internal static bool TryTotal(string? value, out BigInteger number)
    {
        try
        {
            number = StockDirectMoveValuesV1.Number(value, total: true);
            return true;
        }
        catch (OrderPriceCorrectionException error) when (error.Message == "STOCK_QUANTITY_INVALID")
        {
            number = default;
            return false;
        }
    }
}
