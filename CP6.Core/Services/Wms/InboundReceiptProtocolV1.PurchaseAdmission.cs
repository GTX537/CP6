using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms;

public sealed partial class InboundReceiptProtocolV1
{
    // 预留必须在第一次取库存来源锁时覆盖候选收货和本次动作。后续各叶只消费已持集合。
    internal async Task HoldReservationPrefixAsync(Integration.OperationsAccessV1 reader,
        GoodsReceiptProviderV1.ReceiptAdmission[] admissions, StockPostingSourceCutV1? action, CancellationToken ct)
    {
        RequireAccess(reader);
        var addresses = new List<StockPostingSourceCutV1>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var requests = new HashSet<Guid>();
        var snapshot = await store.Capture(ct);
        foreach (var held in admissions)
        {
            var request = await store.ByPurchase(held.Receipt, ct) ?? throw Hidden();
            if (!ReferenceEquals(held.Provider, PurchaseSource()) || request.SourceKind != "PURCHASE" ||
                request.EnvironmentId != held.Lease.Snapshot.EnvironmentId || !requests.Add(request.Id)) throw Hidden();
            var plan = Fact(await store.Committed(request.Id, snapshot, ct), StockPlan)?.Read<InboundFrozenPlanV1>()
                ?? throw Hidden();
            addresses.Add(await held.Provider.LocateStockForAdmissionAsync(held, reader, plan.StockPlanRef, ct) ?? throw Hidden());
            keys.UnionWith(plan.Ranges.Select(r => SourceKey(request.EnvironmentId, request.SourceKind, r)));
        }
        if (action != null) addresses.Add(action);
        if (addresses.Count != 0) await StockPostingSourceLedgerV1.Precollect(db, addresses, ct);
        if (keys.Count == 0) return;
        if (!await store.HasSources(keys.ToArray(), ct)) throw Hidden();
        await store.HoldSources(keys.ToArray(), ct, existingOnly: true);
        foreach (var id in requests.Order()) await store.HoldRequest(id, ct);
    }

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
