using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockMoveQualityUseV1(Guid Command, StockPostingAliasProofV1? Alias,
    CapacityOccupancyStoreV1.Evidence? CapacityGroup, StockMoveQualityUseV1.Conversion[] Conversions)
{
    internal sealed record Conversion(FulfilmentRefV1 Key, ReturnStockCodeV1 From, ReturnStockCodeV1 To,
        string Numerator, string Denominator);
}

internal sealed partial class StockMoveBatchV1
{
    private Guid command;
    private readonly Dictionary<Guid, IqcInspectionOwnerV1.StockGuard> inspections = [];
    private OperationsAccessV1? results;
    internal OperationsAccessV1 Results => results ??= access.ForStockRead(db);
    internal string BusinessDigest => address.BusinessDigest;
    internal bool OrdinaryMove => key.Registration is { Kind: "MOVE", Operation: "MOVE" } &&
        plan.Request.Use.Action == "MOVE" && command != Guid.Empty;

    internal void BindCommand(Guid id)
    {
        if (command != Guid.Empty || id == Guid.Empty) throw StockProfileRegistryV1.Unproven();
        command = id;
    }

    internal (QualityEffectIdentityV1 Effect, QualityRangeV1[] Local) SelectUse(IqcFrozenTaskV1 task, IqcDecisionV1 decision,
        GoodsReceiptLineAmountsV1 amount)
    {
        var selected = effects.Where(e => e.Spans.Any(s => s.RootId == task.StockRoot)).ToArray();
        var wire = IqcQualityNoticeV1.Wire(decision.Reference);
        var lines = plan.Lines.ToDictionary(l => l.LineKey, StringComparer.Ordinal);
        if (!OrdinaryMove || selected.Length == 0 || selected.Any(e =>
            e.From.Kind != "LOCATION" || e.To.Kind != "LOCATION" || e.From.Delta >= 0 || e.To.Delta != -e.From.Delta ||
            lines[e.LineKey].QualityState != "RELEASED" || lines[e.LineKey].Use != plan.Request.Use ||
            !InboundReceiptContractV1.SameReference(wire, lines[e.LineKey].QualityDecision)))
            throw Error("STOCK_MOVE_QUALITY_UNPROVEN", 409);
        var spans = selected.SelectMany(e => e.Spans).Where(s => s.RootId == task.StockRoot);
        var effect = StockIqcUseV1.Ordinary(task, decision, command, "MOVE_OUT") with
        {
            Source = GoodsReceiptProviderV1.CanonicalPurchaseSource(task.Source) ?? throw StockMoveAdmissionV1.Hidden()
        };
        var scale = StockIqcScaleV1.For(task, amount);
        var physical = StockIqcUseV1.Local(spans);
        if (scale.WholeUnits(task))
        {
            var accepted = scale.Partition(task, decision).Where(s => s.Quality == "ACCEPTED")
                .Select(s => new QualityRangeV1(QualityEffectCoordinatesV1.Text(InboundReceiptContractV1.Quantity(s.From)),
                    QualityEffectCoordinatesV1.Text(InboundReceiptContractV1.Quantity(s.To)))).ToArray();
            if (accepted.Length == 0 || !QualityEffectCoordinatesV1.Covers(accepted, physical))
                throw Error("STOCK_MOVE_QUALITY_UNPROVEN", 409);
        }
        return (effect, scale.InspectionForUse(task, physical));
    }

    internal void AddInspection(Guid root, IqcInspectionOwnerV1.StockGuard guard)
    {
        if (!inspections.TryAdd(root, guard)) throw StockProfileRegistryV1.Unproven();
    }

    internal bool Inspected(StockPostingLineEffectV1 effect) =>
        effect.Spans.Length > 0 && effect.Spans.All(s => inspections.ContainsKey(s.RootId));

    internal void HoldQualityWindow(QualityPolicyOwnerV1.EnlistedPurchaseAdmission[] policies, bool[] inspected)
    {
        var from = warehouses.Evidence.Document.From;
        var until = warehouses.Evidence.Document.Until;
        Include(routes.Evidence.Document.From, routes.Evidence.Document.Until);
        Include(isolation.Evidence.Document.From, isolation.Evidence.Document.Until);
        Include(releases.Evidence.Document.From, releases.Evidence.Document.Until);
        for (var i = 0; i < policies.Length; ++i)
        {
            var policy = policies[i];
            var scope = policy.Selection.Context!.Binding.Scope;
            Include(scope.From, scope.Until);
            Include(policy.Evidence.Commercial.ValidFrom, inspected[i] ? DateTimeOffset.MaxValue : policy.Evidence.Commercial.ValidTo);
        }
        if (parent.StockMoveWindow is { } prior) Include(prior.From, prior.Until);
        parent.StockMoveWindow = (from, until);

        void Include(DateTimeOffset start, DateTimeOffset end)
        {
            if (start > from) from = start;
            if (end < until) until = end;
        }
    }

    private object WithQualityUse(object original)
    {
        if (inspections.Count == 0) return original;
        var node = JsonSerializer.SerializeToNode(original, RmaFormalStoreV1.Json)!;
        var frozen = new StockMoveQualityUseV1(command, plan.Alias, plan.CapacityGroup,
            plan.Conversions.Select(c => new StockMoveQualityUseV1.Conversion(c.Key, c.Value.From, c.Value.To,
                c.Value.Numerator.ToString(CultureInfo.InvariantCulture), c.Value.Denominator.ToString(CultureInfo.InvariantCulture))).ToArray());
        node["qualityUse"] = JsonSerializer.SerializeToNode(frozen, RmaFormalStoreV1.Json);
        return node;
    }

    internal async Task RecordQualityAsync(CancellationToken ct)
    {
        foreach (var guard in inspections.Values)
            await owner.Purchase.RecordEffectUseAsync(db, Results, guard, ct);
    }

    // 取批复核在首写之前也会执行。只有外层库存终检可以要求已写入两级使用原件。
    internal Task VerifyQualityAsync(CancellationToken ct) => results?.ValidateFinalAsync(ct) ?? Task.CompletedTask;
}
