using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

// 仅指定待核对的原叶和半开区间。数量、分区和商业原件只能从本次交接取得。
internal sealed record MatchReceiptRequest(Guid OperationId, Guid ReceiptLineId, FulfilmentRefV1 ScopeSetRef,
    string BasisRevision, FulfilmentRefV1 AcceptanceRef, FulfilmentRefV1 EffectiveScopeRef,
    FulfilmentRefV1 ReceiptSliceRef, Guid SourcePortionId, Guid RootId, ReturnStockCodeV1 CoordinateUnit,
    string SourceUom, FulfilmentRefV1? ConversionRef, string CurrencyCode, FulfilmentRangeV1 Range);

internal sealed record MatchAcceptedSegment(FulfilmentRangeV1 Range, FulfilmentRefV1 DecisionRef,
    decimal BaseQuantity, decimal SourceQuantity);

internal enum MatchReceiptGap { DomainCoverage, InvoiceLine, Price, MatchAuthority, FinanceInput }

// 交接只证明原段验收。即使申请段全部命中，仍缺全域保护、票行、价格、匹配授权和已发布财务输入。
internal sealed record MatchReceiptObservation(Guid OperationId, FulfilmentRefV1 ScopeSetRef, string BasisRevision,
    FulfilmentRefV1 ReceiptFactRef, FulfilmentRefV1 AcceptanceRef, Guid PoId, Guid PoRevisionId, Guid PoLineId,
    Guid ScheduleId, FulfilmentRefV1 OriginalCommercialRef, string CurrencyCode, GrHandoffSliceV1 Slice,
    MatchAcceptedSegment[] Intersections, FulfilmentRangeV1[] UnverifiedRanges)
{
    internal IReadOnlyList<MatchReceiptGap> Missing { get; } = Array.AsReadOnly(new[]
    {
        MatchReceiptGap.DomainCoverage, MatchReceiptGap.InvoiceLine, MatchReceiptGap.Price,
        MatchReceiptGap.MatchAuthority, MatchReceiptGap.FinanceInput
    });
}

internal sealed class MatchFinanceSourceParticipant(GoodsReceiptAcceptanceV1 receipts)
{
    // 每次核一片。原读门先于版本和区间错误，交接返回时读事务已经回滚，不能用于最终准入。
    internal async Task<MatchReceiptObservation> ReadReceiptAsync(MatchReceiptRequest request, CancellationToken ct)
    {
        GrHandoffBasisV1 basis;
        try
        {
            basis = await receipts.HandoffAsync(request.OperationId, request.ReceiptLineId,
                request.ScopeSetRef?.Version, request.BasisRevision, ct);
        }
        catch (OrderPriceCorrectionException e) when (e is { Status: 409, Message: "GR_ACCEPTANCE_SCOPE_CONFLICT" })
        {
            throw new OrderPriceCorrectionException("MATCH_SOURCE_SCOPE_CONFLICT", 409, e);
        }

        if (basis.OperationId != request.OperationId || basis.ReceiptLineId != request.ReceiptLineId ||
            basis.BasisRevision != request.BasisRevision || !Matches(basis.ScopeSetRef, request.ScopeSetRef) ||
            !Matches(basis.AcceptanceRef, request.AcceptanceRef) || !Matches(basis.EffectiveScopeRef, request.EffectiveScopeRef))
            throw Error("MATCH_SOURCE_CHANGED", 409);
        var slice = basis.ReceiptSlices.SingleOrDefault(s => Matches(s.ReceiptSliceRef, request.ReceiptSliceRef))
            ?? throw Error("MATCH_SOURCE_CHANGED", 409);
        if (slice.ReceiptLineId != basis.ReceiptLineId || slice.EffectiveScopeRef != basis.EffectiveScopeRef ||
            slice.SourcePortionId != request.SourcePortionId || slice.RootId != request.RootId ||
            slice.CoordinateUnit != request.CoordinateUnit || slice.SourceUom != request.SourceUom ||
            (slice.ConversionRef == null ? request.ConversionRef != null : !Matches(slice.ConversionRef, request.ConversionRef)))
            throw Error("MATCH_DOMAIN_IDENTITY_CONFLICT", 409);
        if (basis.CurrencyCode != request.CurrencyCode) throw Error("MATCH_CURRENCY_MISMATCH", 422);

        var original = slice.StockSubject.Range;
        var start = Quantity(original.From);
        var end = Quantity(original.To);
        var from = Boundary(request.Range?.From);
        var to = Boundary(request.Range?.To);
        // 申请必须落在指定实收片内，不能跨过作废空档再拼接两侧。
        if (from < start || to > end || from >= to) throw Error("MATCH_RANGE_INVALID", 422);
        var source = Quantity(slice.SourceQuantity);
        decimal At(decimal position)
        {
            // PO 已核定切片起点。按片内原始比例逐端点无损换算，禁止先求差抵消尾数。
            var value = GoodsReceiptReductionV1.Rescale(position - start, end - start, source);
            return value is decimal n && decimal.Round(n, 6) == n ? n : throw Error("MATCH_UOM_PRECISION", 422);
        }

        At(from);
        At(to);
        var accepted = new List<MatchAcceptedSegment>();
        var gaps = new List<FulfilmentRangeV1>();
        var cursor = from;
        // GR 已逐叶验证完整有序分区，交集保留每一段对应的质量决定。
        foreach (var segment in basis.AcceptedRanges)
        {
            var left = Math.Max(from, Quantity(segment.From));
            var right = Math.Min(to, Quantity(segment.To));
            if (left >= right) continue;
            if (left > cursor) gaps.Add(GoodsReceiptWireV1.Range(cursor, left));
            accepted.Add(new(GoodsReceiptWireV1.Range(left, right), segment.BasisRef, right - left, At(right) - At(left)));
            cursor = right;
        }
        if (accepted.Count == 0) throw Error("MATCH_RANGE_INVALID", 422);
        if (cursor < to) gaps.Add(GoodsReceiptWireV1.Range(cursor, to));
        return new(basis.OperationId, basis.ScopeSetRef, basis.BasisRevision, basis.ReceiptFactRef,
            basis.AcceptanceRef, basis.PoId, basis.PoRevisionId, basis.PoLineId, basis.ScheduleId,
            basis.OriginalCommercialRef, basis.CurrencyCode, slice, accepted.ToArray(), gaps.ToArray());
    }

    private static bool Matches(FulfilmentRefV1 actual, FulfilmentRefV1? expected) =>
        expected != null && SameReference(actual, expected);

    private static decimal Boundary(string? text)
    {
        try { return Quantity(text); }
        catch (OrderPriceCorrectionException e) when (e.Message == "IN_QUANTITY_INVALID")
        {
            throw new OrderPriceCorrectionException("MATCH_RANGE_INVALID", 422, e);
        }
    }
}
