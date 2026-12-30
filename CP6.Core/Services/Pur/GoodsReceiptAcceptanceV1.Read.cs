using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Pur.GoodsReceiptReductionV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptAcceptanceV1
{
    internal IStockNonQualityRestrictionsV1? Controls { get; init; }

    private sealed record Inspection(GoodsReceiptViewV1 Receipt, GrInspectionOriginalV1[] Originals,
        GrAcceptanceSourceV1[] Sources, string Heads, string Ingress, string State, GrAcceptanceFactV1? Projected,
        PoAcceptanceSnapshotV1? Order, bool Complete, HashSet<Guid> Inexact)
    {
        internal bool Applied => State == "APPLIED";
    }

    private async Task<(GoodsReceiptViewV1 Receipt, GrInspectionOriginalV1[] Originals)> Disclose(
        OperationsAccessV1 reader, Guid id, CancellationToken ct)
    {
        var receipt = await purchase.ReadReceiptHistoryWithinOwnerAsync(reader, id, ct);
        var originals = await iqc.CommercialHeads(reader, id, ct);
        return (receipt, originals);
    }

    private async Task<Inspection> Inspect(OperationsAccessV1 reader, Guid id, string cut, CancellationToken ct)
    {
        var (receipt, originals) = await Disclose(reader, id, ct);
        var projected = await Store.Fact(id, null, cut, ct);
        var order = await Orders.ReadHead(id, cut, ct);
        var required = receipt.Scope.Where(s => s.Effective.Length > 0).Select(s => s.PartId).ToHashSet();
        var active = originals.Where(o => required.Contains(o.Task.Part)).ToArray();
        var sources = active.Select(o => o.Source).ToArray();
        var heads = Heads(sources);
        var ingress = await IngressState(id, active, cut, ct);
        var traces = receipt.StockOperation == null ? null : await purchase.ReadCommercialScopes(reader, receipt, cut, ct);
        var complete = sources.Length == required.Count && active.All(o => o.State == "DECIDED" &&
            Matches(receipt, o.Source, o.Task, traces?.GetValueOrDefault(o.Task.Part)));
        var aligned = order?.ApplicationId == projected?.Id && (projected == null ||
            order!.Digest == Hash(projected) && Hash(order) == Hash(PurchaseOrderAcceptanceV1.Project(projected)));
        var state = !aligned ? "CONFLICT" : receipt.StockOperation == null ? "PENDING" :
            !complete ? receipt.Commercial == "VOID_SUCCESSOR" || projected != null || active.Any(o => o.State != "DECIDED")
                ? "REASSESS" : "PENDING" :
            ingress != "RECEIVED" ? ingress :
            projected != null && projected.ScopeTag == receipt.ScopeTag && projected.Heads == heads
            ? "APPLIED" : required.Count == 0 ? "EMPTY_SCOPE" : "READY";
        // 商业可能先收到决定。按原叶保留换算失败的批次，不改写库存收件状态。
        HashSet<Guid> inexact = state == "READY" ? active.Where(o =>
                !StockIqcScaleV1.For(o.Task, receipt.Amounts.Single(a => a.PartId == o.Task.Part)).CanPartition(o.Task, o.Decision))
            .Select(o => o.Task.Part).ToHashSet() : [];
        if (inexact.Count > 0) state = "UNIT_NOT_EXACT";
        return new(receipt, active, sources, heads, ingress, state, projected, order, complete, inexact);
    }

    public Task<GrAcceptanceViewV1> ReadAsync(Guid id, CancellationToken ct) =>
        Execute(t => Visit(null, async (reader, cut, token) =>
            await Display(reader, await Inspect(reader, id, cut, token), token), t), ct);

    // 仅在展示和供给读取时区分缺证与未收到。授权错误照常隐藏，库存原件查询和写入仍须全部证明。
    private async Task<(string State, bool Applied)> StockAxis(OperationsAccessV1 reader,
        GrInspectionOriginalV1? original, CancellationToken ct)
    {
        if (original == null) return ("PENDING", false);
        try
        {
            var result = await StockResult(reader, original.Task, original.Decision, ct);
            return (result?.State ?? "PENDING", result?.ApplicationId != null);
        }
        catch (OrderPriceCorrectionException e) when (e.Message is "STOCK_QUALITY_INPUT_CONFLICT" or
            "STOCK_QUALITY_ORIGINAL_UNPROVEN" or "GR_QUALITY_SCOPE_MISMATCH" or "UNIT_NOT_EXACT")
        {
            return ("UNKNOWN", false);
        }
    }

    private async Task<GrAcceptanceViewV1> Display(OperationsAccessV1 reader, Inspection status, CancellationToken ct)
    {
        var receipt = status.Receipt;
        var lines = new List<GrAcceptanceLineV1>();
        var applications = new HashSet<Guid>();
        foreach (var part in receipt.Parts)
        {
            var amount = receipt.Amounts.Single(a => a.PartId == part.Id);
            var original = status.Originals.SingleOrDefault(o => o.Task.Part == part.Id);
            var line = status.Applied ? status.Projected!.Lines.Single(l => l.PartId == part.Id) : null;
            var stock = await StockAxis(reader, original, ct);
            if (stock.Applied) applications.Add(part.Id);
            var professional = original?.State ?? (Quantity(amount.EffectiveQuantity) == 0 ? "EMPTY_SCOPE" : "PENDING");
            lines.Add(new(part.Id, amount.EffectiveQuantity, amount.CoordinateUnit.Id, original?.Task.Id,
                original?.Decision.Reference.Id, professional, stock.State,
                line?.Accepted, line?.Rejected, line?.Hold, line?.Pending,
                status.Inexact.Contains(part.Id) ? "UNIT_NOT_EXACT" : null));
        }
        var accepted = status.Applied && receipt.Amounts.Select(a => a.CoordinateUnit).Distinct().Count() == 1
            ? Fixed(lines.Sum(l => Quantity(l.Accepted))) : null;
        var po = status.Applied ? status.Order!.State : status.State == "REASSESS" ? "REASSESS" : "PENDING";
        var poAccepted = po == "APPLIED" && receipt.Parts.Select(p => p.Unit).Distinct().Count() == 1
            ? status.Order!.Lines.Sum(l => Quantity(l.AcceptedQty)).ToString("0.000000", CultureInfo.InvariantCulture) : null;
        // 库存应用只能解释处理结果。没有同切点、同用途、可归属到叶的限制证明时不返回可用数量。
        return new(receipt.Id, receipt.ScopeVersion, status.Projected?.ScopeVersion, receipt.ScopeTag,
            Tag(receipt, status.Heads, status.Projected?.Id), status.Heads, status.Applied ? status.Projected!.Id : null,
            status.State is "READY" or "EMPTY_SCOPE" ? ApplicationId(receipt, status.Heads) : null,
            Axis(lines.Select(l => l.Professional)), status.State, Axis(lines.Select(l => l.Stock)), po,
            accepted, poAccepted, await Available(reader, status, ct, applications), lines.ToArray());

        static string Axis(IEnumerable<string> states) => states.Distinct().ToArray() is [var state] ? state : "MIXED";
    }

    public Task<GrScopeSetV1> ScopeAsync(Guid id, long version, CancellationToken ct) =>
        Execute(t => Visit(null, async (reader, _, token) =>
        {
            await Disclose(reader, id, token);
            var view = await purchase.ReadScopeVersion(reader, id, version, token);
            return new GrScopeSetV1(id, view.ScopeVersion, view.ScopeTag, view.Scope);
        }, t), ct);

    public Task<GrAcceptanceSourceV1[]> SourcesAsync(Guid id, CancellationToken ct) =>
        Execute(t => Visit(null, async (reader, cut, token) => (await Inspect(reader, id, cut, token)).Sources, t), ct);

    public Task<GrAcceptanceFactV1> FactAsync(Guid id, long version, CancellationToken ct) =>
        Execute(t => Visit(null, async (reader, cut, token) =>
        {
            await Disclose(reader, id, token);
            var fact = await Store.Fact(id, version, cut, token) ?? throw Missing();
            foreach (var source in fact.Lines.Select(l => l.Source).OfType<GrAcceptanceSourceV1>())
                if ((await iqc.CommercialOriginal(reader, source.TaskId, source.OriginalId, token)).Source != source)
                    throw Missing();
            return fact;
        }, t), ct);

    public Task<GrSupplyAcceptanceV1> SupplyAsync(Guid id, CancellationToken ct) =>
        Execute(t => Visit(null, async (reader, cut, token) =>
        {
            var status = await Inspect(reader, id, cut, token);
            var current = status.Applied && status.Order?.State == "APPLIED";
            return new GrSupplyAcceptanceV1(current ? "CURRENT" : "UNKNOWN", cut, current ? status.Projected : null,
                await Available(reader, status, token));
        }, t), ct);

    // 只采库存 Owner 在相同可串行化快照、明确用途下证明的数量。混池、跨池或缺任一限制均不猜分摊。
    private async Task<string?> Available(OperationsAccessV1 reader, Inspection status, CancellationToken ct,
        HashSet<Guid>? applications = null)
    {
        if (Controls == null || status.State is "CONFLICT" or "REASSESS" or "UNIT_NOT_EXACT" ||
            status.Receipt.Amounts.Select(a => a.CoordinateUnit).Distinct().Count() != 1 ||
            status.Originals.Length != status.Receipt.Parts.Length || !status.Complete) return null;
        var stock = await (await reader.SourceAsync(OperationsOwnerV1.Stock, ct)).ForStockQualitySnapshot(scope, ct);
        var store = new StockIqcStoreV1(db, scope.EnvironmentId);
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var restrictions = new StockIqcRestrictionsV1(iqc, Controls);
        var pools = new HashSet<Guid>();
        var total = 0m;
        foreach (var original in status.Originals)
        {
            if (applications == null
                ? !(await StockAxis(reader, original, ct)).Applied
                : !applications.Contains(original.Task.Part)) return null;
            var root = original.Task.StockRoot;
            if (await store.Pools(root, cut, ct) is not [var pool] || !pools.Add(pool)) return null;
            var physical = await StockAvailabilityProjectionV1.Physical(db, pool, cut, ct);
            if (physical.Length == 0 || physical.Any(p => p.Pool != pool || p.Root != root)) return null;
            var value = await stock.ReadStockAvailability(pool, restrictions, ct);
            if (value.Status != "COMPLETE" || value.FreeForNewClaim == null) return null;
            total += Quantity(value.FreeForNewClaim);
        }
        return Fixed(total);
    }
}
