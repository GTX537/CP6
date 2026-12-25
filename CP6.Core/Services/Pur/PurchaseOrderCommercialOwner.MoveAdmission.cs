using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    // 单张订单的原件图保持独立，只有实际取锁时才合并。不能用别张订单的可读叶补齐本单。
    internal async Task<Dictionary<Guid, PurchaseReceiptOrderLocksV1>> HoldMoveOrdersAsync(
        IEnumerable<Guid> orders, Guid actor, GoodsReceiptStoreV1 store, CancellationToken ct)
    {
        var ids = orders.Distinct().Order().ToArray();
        foreach (var id in ids) await HoldReceiptOrder(id, store, ct);
        var plans = new Dictionary<Guid, PurchaseReceiptOrderLocksV1>();
        var groups = new HashSet<Guid>();
        foreach (var id in ids)
        {
            var order = await Headers(committedOnly: true).SingleOrDefaultAsync(o => o.Id == id, ct) ?? throw Missing();
            if (order.Origin == "RFQ")
            {
                var graph = await rfq.LocatePoGroupAsync(id, order.CreationKey, order.Mode, ct);
                plans.Add(id, graph.Order);
                groups.UnionWith(graph.Groups);
            }
            else plans.Add(id, new(id, new HashSet<Guid>(), await DirectReceiptGrants(order, ct)));
        }
        if (groups.Count != 0)
            await rfq.HoldPoReferencesAsync(plans.Values.SelectMany(p => p.RfqDocuments), groups, store, ct);
        var grants = plans.Values.SelectMany(p => p.PrGrants).Distinct().ToArray();
        if (grants.Length != 0) await pr.HoldRfqLeavesForAdmissionAsync(grants, actor, store, ct);
        return plans;
    }

    internal async Task DiscloseMoveOrdersAsync(IEnumerable<PurchaseReceiptOrderLocksV1> orders, Guid actor,
        Action<Func<CancellationToken, Task>> atCommit, CancellationToken ct)
    {
        var batch = new List<(PurchaseReceiptDisclosureV1 Reads, Func<CancellationToken, Task> Finish)>();
        foreach (var order in orders.DistinctBy(o => o.Order).OrderBy(o => o.Order))
            batch.Add(await PrepareReceiptDisclosure(order, actor, atCommit, ct));
        foreach (var check in batch.SelectMany(x => x.Reads.Fx)) await check(ct);
        foreach (var check in batch.SelectMany(x => x.Reads.Tax)) await check(ct);
        foreach (var item in batch) await item.Finish(ct);
    }
}
