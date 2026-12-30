using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms.StockKernel;

// 检验坐标取原叶采购上界，库存坐标取同一根原始实收。更正只挖掉区间，不改变换算比例。
internal sealed record StockIqcScaleV1(decimal Purchased, decimal Received)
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
        return new(purchased, received);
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

    internal QualityRangeV1[] Inspection(QualityRangeV1[] ranges)
    {
        if (Purchased == Received) return ranges;
        string At(string value) => QualityEffectCoordinatesV1.Text(Inspection(Quantity(value)));
        return ranges.Select(r => new QualityRangeV1(At(r.From), At(r.To))).ToArray();
    }

    internal IqcSegmentV1[] Partition(IqcFrozenTaskV1 task, IqcDecisionV1 decision)
    {
        var segments = decision.Partition.SelectMany(s => IqcQualityNoticeV1.Local(task.Context.Mapping, s)
            .Select(r => new IqcSegmentV1(r.From, r.To, s.Quality))).OrderBy(s => Quantity(s.From)).ToArray();
        return Purchased == Received ? segments : GoodsReceiptReductionV1.InStockUnit(segments, Fixed(Purchased), Fixed(Received));
    }
}
