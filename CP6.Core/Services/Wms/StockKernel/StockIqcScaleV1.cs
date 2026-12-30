using System.Numerics;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms.StockKernel;

// 检验坐标取原叶采购上界，库存坐标取同一根原始实收。更正只挖掉区间，不改变换算比例。
internal sealed record StockIqcScaleV1(decimal Purchased, decimal Received, bool DifferentUnits)
{
    internal static StockIqcScaleV1 For(IqcFrozenTaskV1 task, GoodsReceiptLineAmountsV1 amount)
    {
        var purchased = Quantity(task.Context.Mapping.LocalExtent);
        if (task.Part != amount.PartId || task.StockRoot != amount.PhysicalRoot ||
            amount.OriginalPhysicalQuantity == null || purchased <= 0)
            throw StockIqcChainV1.Conflict();
        var received = Quantity(amount.OriginalPhysicalQuantity);
        if (received <= 0 || task.Unit == amount.CoordinateUnit && purchased != received)
            throw StockIqcChainV1.Conflict();
        return new(purchased, received, task.Unit != amount.CoordinateUnit);
    }

    private static decimal Exact(decimal position, decimal from, decimal to) =>
        GoodsReceiptReductionV1.Rescale(position, from, to) ?? throw new OrderPriceCorrectionException("UNIT_NOT_EXACT", 422);

    internal decimal Stock(decimal position) => Exact(position, Purchased, Received);
    internal decimal Inspection(decimal position) => Exact(position, Received, Purchased);

    internal bool CanPartition(IqcFrozenTaskV1 task, IqcDecisionV1 decision)
    {
        if (Purchased == Received) return true;
        try { _ = Partition(task, decision); return true; }
        catch (OrderPriceCorrectionException error) when (error.Message == "UNIT_NOT_EXACT") { return false; }
    }

    // QAP 只给离散总体签发 FULL_COUNT，IQC 也只允许全数检验签出合格段。
    // 用冻结方案核对历史，不用今天的单位设置推断过去的用途。
    internal bool WholeUnits(IqcFrozenTaskV1 task) => DifferentUnits &&
        task.Policy.Sampling is { Length: > 0 } rules && rules.All(r => r.Kind == "FULL_COUNT");

    internal QualityRangeV1[] InspectionForUse(IqcFrozenTaskV1 task, QualityRangeV1[] ranges)
    {
        if (!WholeUnits(task))
        {
            if (Purchased == Received) return ranges;
            string At(string value) => QualityEffectCoordinatesV1.Text(Inspection(Quantity(value)));
            return ranges.Select(r => new QualityRangeV1(At(r.From), At(r.To))).ToArray();
        }

        // 半开区间左端向下、右端向上。整数刻度保留余数，恰在箱界结束不会多查下一箱。
        if (Purchased != decimal.Truncate(Purchased)) throw StockIqcChainV1.Conflict();
        static BigInteger Ticks(decimal value) => new(value * 100000000m);
        var denominator = Ticks(Received);
        var units = new BigInteger(Purchased);
        var covered = new List<(decimal From, decimal To)>();
        foreach (var span in QualityPolicyRules.Ranges(ranges))
        {
            if (span.To > Received) throw StockIqcChainV1.Conflict();
            var from = (decimal)(Ticks(span.From) * units / denominator);
            var end = BigInteger.DivRem(Ticks(span.To) * units, denominator, out var remainder);
            var to = (decimal)(remainder.IsZero ? end : end + 1);
            // 同一命令的不同实物段可能碰到同一箱，只在检验坐标求并集。
            if (covered.Count == 0 || covered[^1].To < from) covered.Add((from, to));
            else covered[^1] = (covered[^1].From, Math.Max(covered[^1].To, to));
        }
        return covered.Select(r => new QualityRangeV1(QualityEffectCoordinatesV1.Text(r.From),
            QualityEffectCoordinatesV1.Text(r.To))).ToArray();
    }

    internal IqcSegmentV1[] Partition(IqcFrozenTaskV1 task, IqcDecisionV1 decision)
    {
        var segments = decision.Partition.SelectMany(s => IqcQualityNoticeV1.Local(task.Context.Mapping, s)
            .Select(r => new IqcSegmentV1(r.From, r.To, s.Quality))).OrderBy(s => Quantity(s.From)).ToArray();
        return Purchased == Received ? segments : GoodsReceiptReductionV1.InStockUnit(segments, Fixed(Purchased), Fixed(Received));
    }
}
