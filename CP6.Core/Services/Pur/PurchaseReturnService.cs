using System.Collections.Immutable;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

// 申请只指定预期身份、版本与原坐标。实收量、换算比例和质量决定均取本次交接。
internal sealed record ReturnSourceSelection(FulfilmentRefV1 ReceiptSliceRef, Guid SourcePortionId,
    string SourceUom, FulfilmentRangeV1 Range);

internal sealed record ReturnSourceRequest(Guid OperationId, Guid ReceiptLineId, FulfilmentRefV1 ScopeSetRef,
    FulfilmentRefV1 EffectiveScopeRef, FulfilmentRefV1 ReceiptFactRef, string BasisRevision,
    FulfilmentRefV1 AcceptanceRef, Guid PoId, Guid PoRevisionId, Guid PoLineId, Guid ScheduleId,
    FulfilmentRefV1 OriginalCommercialRef, string CurrencyCode, Guid RootId, ReturnStockCodeV1 CoordinateUnit,
    FulfilmentRefV1? ConversionRef, ImmutableArray<ReturnSourceSelection> Selections);

internal sealed record ReturnSourcePiece(GrHandoffSliceV1 Slice, FulfilmentRangeV1 Range,
    decimal BaseQuantity, decimal SourceQuantity, bool HasFullAcceptanceEvidence);

internal enum ReturnSourceGap
{
    SupplierApplication, SupplierAgreement, IndependentApproval, DomainProtection,
    QualityReturnPurpose, StockReturnPurpose, PhysicalPosition
}

// 所选量只描述原段。即使整段已有验收依据，也不能推定现时可退量或领取执行额度。
internal sealed record ReturnSourceObservation(GrHandoffBasisV1 Basis, ImmutableArray<ReturnSourcePiece> Pieces)
{
    internal decimal SelectedBaseQuantity => Pieces.Sum(p => p.BaseQuantity);
    internal decimal SelectedSourceQuantity => Pieces.Sum(p => p.SourceQuantity);
    internal ImmutableArray<ReturnSourceGap> Missing { get; } =
    [
        ReturnSourceGap.SupplierApplication, ReturnSourceGap.SupplierAgreement,
        ReturnSourceGap.IndependentApproval, ReturnSourceGap.DomainProtection,
        ReturnSourceGap.QualityReturnPurpose, ReturnSourceGap.StockReturnPurpose, ReturnSourceGap.PhysicalPosition
    ];
}

internal sealed class PurchaseReturnService(GoodsReceiptAcceptanceV1 receipts)
{
    internal async Task<ReturnSourceObservation> ReadSourceAsync(ReturnSourceRequest request, CancellationToken ct)
    {
        // GR 先核现权，再检查整单与投影版本。缺完整交接或版本冲突时原样返回错误，不回退到历史片。
        var basis = await receipts.HandoffAsync(request.OperationId, request.ReceiptLineId,
            request.ScopeSetRef?.Version, request.BasisRevision, ct);
        if (basis.OperationId != request.OperationId || basis.ReceiptLineId != request.ReceiptLineId ||
            basis.BasisRevision != request.BasisRevision || !Matches(basis.ScopeSetRef, request.ScopeSetRef) ||
            !Matches(basis.EffectiveScopeRef, request.EffectiveScopeRef) || !Matches(basis.ReceiptFactRef, request.ReceiptFactRef) ||
            !Matches(basis.AcceptanceRef, request.AcceptanceRef) || basis.PoId != request.PoId ||
            basis.PoRevisionId != request.PoRevisionId || basis.PoLineId != request.PoLineId ||
            basis.ScheduleId != request.ScheduleId || !Matches(basis.OriginalCommercialRef, request.OriginalCommercialRef) ||
            basis.CurrencyCode != request.CurrencyCode)
            throw IdentityConflict();

        if (request.Selections.IsDefaultOrEmpty) throw Ineffective();
        var first = request.Selections[0] ?? throw Ineffective();
        // 混用份额或源单位是整行错误，不能因第一段先与原件不符而改变错误码。
        foreach (var selection in request.Selections)
        {
            if (selection?.ReceiptSliceRef == null) throw IdentityConflict();
            if (selection.SourcePortionId != first.SourcePortionId || selection.SourceUom != first.SourceUom)
                throw Error("RET_PART_MULTI_PORTION", 422);
        }

        var slices = basis.ReceiptSlices.ToDictionary(s => GoodsReceiptWireV1.CanonicalReference(s.ReceiptSliceRef));
        var pieces = ImmutableArray.CreateBuilder<ReturnSourcePiece>(request.Selections.Length);
        decimal previousFrom = 0, previousTo = 0;
        var qualityIndex = 0;
        foreach (var selection in request.Selections)
        {
            if (!slices.TryGetValue(GoodsReceiptWireV1.CanonicalReference(selection.ReceiptSliceRef), out var slice) ||
                slice.ReceiptLineId != basis.ReceiptLineId || !Matches(slice.EffectiveScopeRef, basis.EffectiveScopeRef) ||
                slice.RootId != request.RootId || slice.CoordinateUnit != request.CoordinateUnit ||
                slice.SourcePortionId != selection.SourcePortionId || slice.SourceUom != selection.SourceUom ||
                (slice.ConversionRef == null ? request.ConversionRef != null : !Matches(slice.ConversionRef, request.ConversionRef)))
                throw IdentityConflict();

            var from = Boundary(selection.Range?.From);
            var to = Boundary(selection.Range?.To);
            var start = Quantity(slice.StockSubject.Range.From);
            var end = Quantity(slice.StockSubject.Range.To);
            if (from >= to || from < start || to > end) throw Ineffective();
            if (from < previousTo) throw to > previousFrom ? Error("RET_RANGE_OVERLAP", 409) : Ineffective();

            // PO 已逐端点核过整片。按原片比例换算片内端点，先求差会掩盖两端相同的尾数。
            var source = Quantity(slice.SourceQuantity);
            decimal At(decimal position)
            {
                var value = GoodsReceiptReductionV1.Rescale(position - start, end - start, source);
                return value is decimal n && decimal.Round(n, 6) == n ? n : throw Error("RET_QUANTITY_PRECISION", 422);
            }
            pieces.Add(new(slice, GoodsReceiptWireV1.Range(from, to), to - from, At(to) - At(from),
                HasFullAcceptance(basis.AcceptedRanges, ref qualityIndex, from, to)));
            (previousFrom, previousTo) = (from, to);
        }
        return new(basis, pieces.MoveToImmutable());
    }

    // 两组区间均已升序。只标明整段有无验收依据，绝不截短选段或推断未覆盖部分的质量状态。
    private static bool HasFullAcceptance(GrAcceptedRangeV1[] accepted, ref int index, decimal from, decimal to)
    {
        while (index < accepted.Length)
        {
            var range = accepted[index];
            if (Quantity(range.From) > from) return false;
            var end = Quantity(range.To);
            if (end >= to) return true;
            from = Math.Max(from, end);
            index++;
        }
        return false;
    }

    private static bool Matches(FulfilmentRefV1 actual, FulfilmentRefV1? expected) =>
        expected != null && SameReference(actual, expected);

    private static decimal Boundary(string? text)
    {
        try { return Quantity(text); }
        catch (OrderPriceCorrectionException e) when (e.Message == "IN_QUANTITY_INVALID")
        {
            throw new OrderPriceCorrectionException("RET_QUANTITY_PRECISION", 422, e);
        }
    }

    private static OrderPriceCorrectionException IdentityConflict() => Error("RET_SOURCE_IDENTITY_CONFLICT", 409);
    private static OrderPriceCorrectionException Ineffective() => Error("RET_SCOPE_NOT_EFFECTIVE", 409);
}
