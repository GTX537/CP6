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
            if (participant is { WriteKind: "SOURCE_APPLICATION", RootIds: [var root] } && root != Guid.Empty)
                admission = new GoodsReceiptProviderV1.StockLeafAdmission(admission, part);
            var result = await inbound.HoldPostedPurchaseForAdmissionAsync(reader, purchase, admission, ct, participant);
            var posted = Posted(result, part) ?? throw Hidden();
            var leaf = await purchase.ReadPostedLeafForAdmissionAsync(admission, reader, part, ct);
            var basis = await purchase.HoldActualQualityBasisForAdmissionAsync(admission, reader, part, ct) ?? throw Hidden();
            if (!posted.Matches(leaf.StockOperation, leaf.Amount)) throw Hidden();
            return new(admission, basis, leaf, posted.Request, posted.Operation, posted.Root);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404)
        {
            throw Hidden();
        }
    }

    internal sealed record PostedLeaf(FulfilmentRefV1 Request, Guid Operation, ReturnStockRootV1 Root)
    {
        internal bool Matches(Guid? operation, GoodsReceiptLineAmountsV1 amount) =>
            Root.RootId != Guid.Empty && Operation != Guid.Empty && operation == Operation && amount.PhysicalRoot == Root.RootId &&
            InboundReceiptContractV1.Quantity(amount.OriginalPhysicalQuantity!) == InboundReceiptContractV1.Quantity(Root.Quantity);
    }

    internal static PostedLeaf? Posted(InboundOriginalResultV1? result, Guid part)
    {
        if (result is not { Status: "POSTED", RequestRef: { } original,
            StockResult: { Status: "SUCCEEDED", CommitKnowledge: "COMMITTED", Simulation: false, Result.Roots: { } roots } stock })
            return null;
        var root = roots.SingleOrDefault(r => Guid.TryParse(r.LineKey, out var id) && id == part);
        return root == null ? null : new(original, stock.OperationId, root);
    }

    private static OrderPriceCorrectionException Hidden() => new("NOT_FOUND_OR_NOT_VISIBLE", 404);
}
