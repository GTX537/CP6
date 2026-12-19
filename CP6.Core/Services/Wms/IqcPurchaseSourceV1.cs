using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;

namespace CP6.Core.Services.Wms;

internal static class IqcPurchaseSourceV1
{
    internal sealed record Held(GoodsReceiptProviderV1.ReceiptAdmission Admission, GoodsReceiptPolicyLeafV1 Basis,
        GoodsReceiptDiscoveryLeafV1 Leaf, FulfilmentRefV1 InboundRequest, Guid StockOperation, ReturnStockRootV1 StockRoot);

    internal static async Task<Held> HoldAsync(CP6Context db, OperationsAccessV1 reader, ScopeAuthorizationFenceV1 fence,
        ScopeAuthorizationLeaseV1 lease, GoodsReceiptProviderV1 purchase, InboundReceiptProtocolV1 inbound,
        Guid receipt, Guid part, CancellationToken ct, StockKernel.StockPostingSourceCutV1? participant = null)
    {
        if (!reader.OwnsContext(db)) throw Hidden();
        try
        {
            var admission = await purchase.HoldReceiptForAdmissionAsync(reader, fence, lease, receipt, ct);
            var result = await inbound.HoldPostedPurchaseForAdmissionAsync(reader, purchase, admission, ct, participant);
            if (result is not { Status: "POSTED", RequestRef: { } original,
                StockResult: { Status: "SUCCEEDED", CommitKnowledge: "COMMITTED", Simulation: false, Result.Roots: { } roots } stock })
                throw Hidden();
            var stockRoot = roots.SingleOrDefault(r => Guid.TryParse(r.LineKey, out var id) && id == part) ?? throw Hidden();
            var leaf = await purchase.ReadPostedLeafForAdmissionAsync(admission, reader, part, ct);
            var basis = await purchase.HoldActualQualityBasisForAdmissionAsync(admission, reader, part, ct) ?? throw Hidden();
            if (stockRoot.RootId == Guid.Empty || stock.OperationId == Guid.Empty || leaf.StockOperation != stock.OperationId ||
                leaf.Amount.PhysicalRoot != stockRoot.RootId ||
                InboundReceiptContractV1.Quantity(leaf.Amount.OriginalPhysicalQuantity!) != InboundReceiptContractV1.Quantity(stockRoot.Quantity))
                throw Hidden();
            return new(admission, basis, leaf, original, stock.OperationId, stockRoot);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404)
        {
            throw Hidden();
        }
    }

    private static OrderPriceCorrectionException Hidden() => new("NOT_FOUND_OR_NOT_VISIBLE", 404);
}
