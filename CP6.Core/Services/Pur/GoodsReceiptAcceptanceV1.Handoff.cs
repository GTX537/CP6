using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;
using static CP6.Core.Services.Pur.GoodsReceiptReductionV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed record GrStockSubjectV1(ReturnStockWireSourceV1 ReceiptSource, string ReceiptLineKey, string PartKey,
    FulfilmentRangeV1 Range);
public sealed record GrHandoffSliceV1(FulfilmentRefV1 ReceiptSliceRef, FulfilmentRefV1 EffectiveScopeRef,
    Guid ReceiptLineId, GrStockSubjectV1 StockSubject, Guid SourcePortionId, string SourceQuantity,
    string SourceUom, FulfilmentRefV1? ConversionRef, Guid RootId, ReturnStockCodeV1 CoordinateUnit);
public sealed record GrAcceptedRangeV1(string From, string To, string State, FulfilmentRefV1 BasisRef);
public sealed record GrValuationComponentV1(string Amount, string CurrencyCode, string Kind);
public sealed record GrValuationSnapshotV1(string State, FulfilmentRefV1 PoCommercialRef, string SourcePayloadHash,
    FulfilmentRefV1? ValuationPolicyRef, GrValuationComponentV1[] Components, bool RequiredBeforePhysical, string[] Reasons);
public sealed record GrHandoffBasisV1(FulfilmentRefV1 ScopeSetRef, FulfilmentRefV1 EffectiveScopeRef, Guid OperationId,
    Guid ReceiptLineId, string BasisRevision, FulfilmentRefV1 ReceiptFactRef, FulfilmentRefV1 AcceptanceRef,
    Guid PoId, Guid PoRevisionId, Guid PoLineId, Guid ScheduleId, GrHandoffSliceV1[] ReceiptSlices,
    GrAcceptedRangeV1[] AcceptedRanges, FulfilmentRefV1 OriginalCommercialRef, string CurrencyCode,
    GrValuationSnapshotV1 Valuation, FulfilmentRefV1[] RelatedOwnerReceipts)
{
    public bool CreatesMatchOrReturnPermission => false;
}

public sealed partial class GoodsReceiptAcceptanceV1
{
    // 商业当前读门在版本判断之前。范围、验收、PO 及原币均在这一次快照中读取。
    public Task<GrHandoffBasisV1> HandoffAsync(Guid id, Guid lineId, string? scopeVersion, string? basisRevision,
        CancellationToken ct) => Execute(t => Visit(null, async (reader, cut, token) =>
    {
        var status = await Inspect(reader, id, cut, token);
        var receipt = status.Receipt;
        var part = receipt.Parts.SingleOrDefault(p => p.Id == lineId) ?? throw Missing();
        var fact = status.Projected;
        if (!status.Applied || !status.Complete || status.Order?.State != "APPLIED" || fact == null ||
            fact.ScopeVersion != receipt.ScopeVersion || fact.ScopeTag != receipt.ScopeTag ||
            fact.PoId != receipt.PoId || fact.PoRevisionId != receipt.PoRevisionId || fact.StockOperation != receipt.StockOperation ||
            scopeVersion != null && scopeVersion != receipt.ScopeVersion ||
            basisRevision != null && basisRevision != fact.Revision.ToString(CultureInfo.InvariantCulture) ||
            fact.Lines.Length != receipt.Parts.Length || !fact.Lines.Select(l => l.PartId).ToHashSet().SetEquals(receipt.Parts.Select(p => p.Id)))
            throw ScopeConflict();
        foreach (var current in fact.Lines)
        {
            var required = receipt.Scope.Single(s => s.PartId == current.PartId);
            var leaf = receipt.Parts.Single(p => p.Id == current.PartId);
            var amount = receipt.Amounts.Single(a => a.PartId == current.PartId);
            if (Hash(current.Scope) != Hash(required) || current.RootId != amount.PhysicalRoot ||
                current.Unit != amount.CoordinateUnit || current.OriginalQuantity != amount.OriginalPhysicalQuantity ||
                current.OrderUnit != leaf.Unit || current.OrderQuantity != leaf.Quantity || current.LineId != leaf.PoLineId ||
                current.ScheduleId != leaf.ScheduleId || current.PortionId != leaf.PortionId || current.ArrivalRange != leaf.ArrivalRange ||
                current.Source != status.Sources.SingleOrDefault(s => s.PartId == current.PartId)) throw ScopeConflict();
            try { ValidatePartition(required, current.Segments, current.OriginalQuantity, false); }
            catch (OrderPriceCorrectionException e) when (e.Message == "GR_QUALITY_SCOPE_MISMATCH") { throw ScopeConflict(); }
        }

        var inventory = await purchase.HandoffLine(reader, receipt, lineId, cut, token);
        var commercial = inventory.Commercial;
        var line = fact.Lines.Single(l => l.PartId == lineId);
        var scopeSet = new GrScopeSetV1(id, receipt.ScopeVersion, receipt.ScopeTag, receipt.Scope);
        var scopeRef = Original(id, receipt.ScopeVersion, scopeSet);
        var effective = line.Source?.Proof.EffectiveScopeRef ?? IqcQualityNoticeV1.EffectiveScope(
            id, receipt.ScopeTag, line.Scope, inventory.Leaf.Amount.Domain, part.Domain.Version);
        var received = ReceiptManifest(receipt, long.Parse(receipt.ScopeVersion, CultureInfo.InvariantCulture));
        var slices = received.Slices.Where(s => s.PartId == lineId).Select(slice =>
        {
            decimal At(string value) => Rescale(Quantity(value), Quantity(line.OriginalQuantity), Quantity(line.OrderQuantity))
                ?? throw ScopeConflict();
            var sourceQuantity = Fixed(At(slice.Range.To) - At(slice.Range.From));
            var key = part.Id.ToString("D");
            return new GrHandoffSliceV1(Original(StableId(new { received.Fact, slice }), "1", slice), effective, lineId,
                new(part.Source, key, key, slice.Range), part.PortionId, sourceQuantity, part.Unit.Id,
                inventory.Input.SourceUse.ConversionRef, line.RootId, line.Unit);
        }).ToArray();
        var ranges = line.Segments.Where(s => s.Quality == "ACCEPTED").Select(s =>
            new GrAcceptedRangeV1(s.From, s.To, s.Quality, line.Source?.Proof.DecisionRef ?? throw ScopeConflict())).ToArray();
        var original = new FulfilmentRefV1("PUR-PO-01", commercial.Revision.ToString("D"), "1", commercial.OriginalDigest);
        // 目前只有原订单商业内容及行条款，计价方尚未提供估价政策或金额分量。
        var valuation = new GrValuationSnapshotV1("PENDING", original, commercial.TermsDigest, null, [], false,
            ["VALUATION_SOURCE_PENDING"]);
        return new GrHandoffBasisV1(scopeRef, effective, id, lineId, fact.Revision.ToString(CultureInfo.InvariantCulture),
            received.Fact, Original(fact.Id, "1", fact), receipt.PoId, receipt.PoRevisionId, part.PoLineId, part.ScheduleId,
            slices, ranges, original, commercial.Currency, valuation,
            line.Source == null ? [] : [line.Source.Proof.DecisionRef]);
    }, t), ct);

    private static OrderPriceCorrectionException ScopeConflict() => Error("GR_ACCEPTANCE_SCOPE_CONFLICT", 409);
}
