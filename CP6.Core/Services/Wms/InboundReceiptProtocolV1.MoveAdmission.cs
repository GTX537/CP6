using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms;

public sealed partial class InboundReceiptProtocolV1
{
    private sealed record MovePlan(GoodsReceiptProviderV1.ReceiptAdmission Admission, InboundRequestRowV1 Request,
        InboundFrozenPlanV1 Plan, StockPostingSourceCutV1 Address);

    internal sealed record MoveOriginals(StockMoveLockPlanV1 Locks, Dictionary<Guid, InboundOriginalResultV1> Results,
        Func<string, CancellationToken, Task> Verify);

    internal async Task<MoveOriginals> HoldMoveOriginalsAsync(OperationsAccessV1 reader, GoodsReceiptProviderV1 purchase,
        GoodsReceiptProviderV1.ReceiptAdmission[] receipts, Func<CancellationToken, Task<StockPostingSourceCutV1>> execution,
        CancellationToken ct)
    {
        RequireAccess(reader);
        if (!ReferenceEquals(purchase, PurchaseSource())) throw Hidden();
        var plans = new List<MovePlan>();
        var snapshot = await store.Capture(ct);
        foreach (var admission in receipts)
        {
            var request = await store.ByPurchase(admission.Receipt, ct) ?? throw Hidden();
            if (request.SourceKind != "PURCHASE" || request.EnvironmentId != admission.Lease.Snapshot.EnvironmentId)
                throw Hidden();
            var plan = await Plan(request, snapshot, ct);
            var address = await purchase.LocateStockForAdmissionAsync(admission, reader, plan.StockPlanRef, ct) ?? throw Hidden();
            plans.Add(new(admission, request, plan, address));
        }

        var locks = await StockMoveLockPlanV1.Hold(db, Locate, ct);
        var keys = plans.SelectMany(p => p.Plan.Ranges.Select(r =>
            SourceKey(p.Request.EnvironmentId, p.Request.SourceKind, r))).Distinct(StringComparer.Ordinal).ToArray();
        // 旧请求的来源根只能查证和持有，不能靠 INSERT 修补缺失的登记。
        if (!await store.HasSources(keys, ct)) throw Hidden();
        await store.HoldSources(keys, ct, existingOnly: true);
        foreach (var id in plans.Select(p => p.Request.Id).Distinct().Order()) await store.HoldRequest(id, ct);

        var disclose = await purchase.DiscloseMoveReceiptsAsync(reader, receipts, ct);
        var results = new Dictionary<Guid, InboundOriginalResultV1>();
        foreach (var item in plans)
        {
            var source = purchase.ReadSourceForAdmission(item.Admission);
            var result = await QueryWithinOwnerAsync(reader, item.Request.Id, source, ct);
            var grant = await source.ReadCommittedGrantAsync(db, reader, item.Request, ct) ?? throw Hidden();
            if (result.Status != "POSTED" || result.StockPlanRef != item.Plan.StockPlanRef ||
                grant.OriginalGrant != item.Plan.GrantRef || grant.GrIntentHash != item.Plan.GrIntentHash ||
                !grant.Ranges.OrderBy(r => r.LineKey, StringComparer.Ordinal).SequenceEqual(item.Plan.Ranges))
                throw Hidden();
            RequireFrozenStockPlan(item.Request, item.Plan, source, reader, grant.Stock);
            results.Add(item.Admission.Receipt, result);
        }
        return new(locks, results, Verify);

        async Task<StockMoveAddressesV1> Locate(CancellationToken t)
        {
            var current = await execution(t);
            var addresses = new List<StockPostingSourceCutV1>();
            foreach (var item in plans)
            {
                var address = await purchase.LocateStockForAdmissionAsync(item.Admission, reader, item.Plan.StockPlanRef, t)
                    ?? throw Hidden();
                if (Hash(address) != Hash(item.Address)) throw Hidden();
                addresses.Add(address);
            }
            return new(current, addresses.ToArray());
        }

        async Task Verify(string cut, CancellationToken t)
        {
            await disclose(cut, t);
            foreach (var item in plans)
            {
                var request = await store.ByPurchase(item.Admission.Receipt, t) ?? throw Hidden();
                var facts = await store.Committed(request.Id, cut, t);
                var terminal = Fact(facts, Terminal)?.Read<OriginalTerminal>() ?? throw Hidden();
                if (request.Id != item.Request.Id || request.Digest != item.Request.Digest ||
                    Fact(facts, StockPlan)?.Read<InboundFrozenPlanV1>() is not { } frozen || Hash(frozen) != Hash(item.Plan) ||
                    terminal.Status != "POSTED" || terminal.Stock == null ||
                    Hash(terminal.Stock) != Hash(results[item.Admission.Receipt].StockResult!))
                    throw Hidden();
            }
        }

        async Task<InboundFrozenPlanV1> Plan(InboundRequestRowV1 row, string cut, CancellationToken t) =>
            Fact(await store.Committed(row.Id, cut, t), StockPlan)?.Read<InboundFrozenPlanV1>() ?? throw Hidden();
    }
}
