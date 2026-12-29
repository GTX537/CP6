using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms;

public sealed partial class InboundReceiptProtocolV1
{
    internal async Task<InboundOriginalResultV1?> ReadPostedPurchaseForStockAsync(
        Integration.OperationsAccessV1 reader, Guid receipt, Guid environment, CancellationToken ct)
    {
        RequireAccess(reader);
        var request = await store.ByPurchase(receipt, ct);
        if (request?.SourceKind != "PURCHASE" || request.EnvironmentId != environment) return null;
        return await QueryWithinOwnerAsync(reader, request.Id, PurchaseSource(), ct);
    }

    // IQC 已持采购前缀后，按原收货计划取得 Stock 和 IN 既有根。
    internal async Task<InboundOriginalResultV1> HoldPostedPurchaseForAdmissionAsync(
        CP6.Core.Services.Integration.OperationsAccessV1 reader, GoodsReceiptProviderV1 purchase,
        GoodsReceiptProviderV1.ReceiptAdmission admission, CancellationToken ct, StockPostingSourceCutV1? participant = null)
    {
        var (request, plan) = await HoldPurchasePrefix(reader, purchase, admission, participant, ct);
        var result = await QueryWithinOwnerAsync(reader, request.Id, purchase.ReadSourceForAdmission(admission), ct);
        if (result.Status != "POSTED" || result.StockPlanRef != plan.StockPlanRef) throw Hidden();
        return result;
    }

    internal async Task<(InboundOriginalResultV1 Posted, GoodsReceiptProviderV1.CommercialGrant Grant)>
        HoldCommercialPurchaseAsync(GoodsReceiptProviderV1.ReceiptAdmission admission, GoodsReceiptViewV1 view,
            CancellationToken ct)
    {
        var reader = admission.Reader;
        var (request, plan) = await HoldPurchasePrefix(reader, admission.Provider, admission, null, ct);
        var grant = await admission.Provider.HoldCommercialGrant(admission, view, ct);
        var result = await QueryWithinOwnerAsync(reader, request.Id, grant.Inbound, ct);
        if (result.Status != "POSTED" || result.StockPlanRef != plan.StockPlanRef) throw Hidden();
        return (result, grant);
    }

    private async Task<(InboundRequestRowV1, InboundFrozenPlanV1)> HoldPurchasePrefix(
        CP6.Core.Services.Integration.OperationsAccessV1 reader, GoodsReceiptProviderV1 purchase,
        GoodsReceiptProviderV1.ReceiptAdmission admission, StockPostingSourceCutV1? participant, CancellationToken ct)
    {
        RequireAccess(reader);
        var request = await store.ByPurchase(admission.Receipt, ct) ?? throw Hidden();
        if (request.SourceKind != "PURCHASE" || request.EnvironmentId != admission.Lease.Snapshot.EnvironmentId)
            throw Hidden();
        var facts = await Facts(request, ct);
        var plan = Fact(facts, StockPlan)?.Read<InboundFrozenPlanV1>() ?? throw Hidden();
        var stockAddress = await purchase.LocateStockForAdmissionAsync(admission, reader, plan.StockPlanRef, ct)
            ?? throw Hidden();
        await StockPostingSourceLedgerV1.Precollect(db, participant == null ? [stockAddress] : [stockAddress, participant], ct);
        await store.HoldSources(plan.Ranges.Select(r => InboundReceiptContractV1.SourceKey(
            request.EnvironmentId, request.SourceKind, r)).ToArray(), ct);
        await store.HoldRequest(request.Id, ct);
        return (request, plan);
    }
}
