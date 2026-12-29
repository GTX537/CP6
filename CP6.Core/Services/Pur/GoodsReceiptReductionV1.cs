using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;

namespace CP6.Core.Services.Pur;

internal static class GoodsReceiptReductionV1
{
    private static OrderPriceCorrectionException Invalid() => Error("GR_QUALITY_SCOPE_MISMATCH", 409);

    internal static bool Matches(GoodsReceiptViewV1 receipt, GrAcceptanceSourceV1 source,
        IqcFrozenTaskV1? task = null, GoodsReceiptProviderV1.StockScope? trace = null)
    {
        var part = receipt.Parts.SingleOrDefault(p => p.Id == source.PartId);
        if (part == null || !GoodsReceiptProviderV1.MatchesPurchaseSource(part.Source, source.Source)) return false;
        var scope = receipt.Scope.Single(s => s.PartId == part.Id);
        var amount = receipt.Amounts.Single(a => a.PartId == part.Id);
        var proof = source.Proof;
        var inspection = proof.InspectionSourceRef;
        // 来源版固定在原叶。签发标签只随本叶改变，整单标签仍约束应用和并发。
        var tag = receipt.ScopeTag;
        if (receipt.Commercial == "VOID_SUCCESSOR")
        {
            if (task == null || trace == null || trace.Leaf.Part.Id != part.Id ||
                trace.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) != receipt.ScopeVersion ||
                trace.Leaf.ReceiptId != receipt.Id || trace.Leaf.StockOperation != receipt.StockOperation ||
                trace.Leaf.Amount.Domain != amount.Domain || trace.Leaf.Amount.PhysicalRoot != amount.PhysicalRoot ||
                Hash(trace.Last?.Current ?? trace.Leaf.Scope) != Hash(scope) ||
                (trace.Last == null) != (task.Cycle == null) ||
                trace.Last != null && Hash(trace.Last) != Hash(task.Cycle!.Range)) return false;
            tag = trace.Last?.ScopeTag ?? trace.Leaf.ScopeTag;
            if (task.Id != source.TaskId || task.Receipt != receipt.Id || task.Part != part.Id || task.ScopeTag != tag ||
                task.StockOperation != receipt.StockOperation || task.StockRoot != amount.PhysicalRoot ||
                !GoodsReceiptProviderV1.MatchesPurchaseSource(task.Source, part.Source)) return false;
        }
        var expected = IqcQualityNoticeV1.EffectiveScope(receipt.Id, tag, scope, amount.Domain, part.Domain.Version);
        return inspection.Owner == Producer && Guid.TryParse(inspection.Id, out var leaf) && leaf == part.Id &&
            inspection.Version == part.Domain.Version && Version(inspection.Version) && proof.Coverage == "FULL_SCOPE" &&
            proof.DecisionRef.Owner == IqcQualityNoticeV1.Owner && Reference(proof.DecisionRef) &&
            proof.DomainRef == amount.Domain && proof.EffectiveScopeRef == expected &&
            proof.Ref.Owner == IqcQualityNoticeV1.Owner && Reference(proof.Ref) && Reference(proof.DecisionFamilyRef) &&
            proof.DecisionFamilyRef.Owner == "MAIN_QUALITY" && Digest(source.SemanticDigest) && Digest(source.EnvelopeDigest);
    }

    internal static string Heads(IEnumerable<GrAcceptanceSourceV1> sources) =>
        Hash(sources.OrderBy(s => s.PartId).ToArray());

    internal static Guid ApplicationId(GoodsReceiptViewV1 receipt, string heads) =>
        StableId(new { receipt.Id, receipt.ScopeTag, heads });

    internal static string Tag(GoodsReceiptViewV1 receipt, string heads, Guid? projected) =>
        $"\"GRA1:{receipt.Id:D}:{receipt.ScopeVersion}:{Hash(new { receipt.ScopeTag, heads, projected })}\"";

    internal static GrAcceptanceFactV1 Reduce(GoodsReceiptViewV1 receipt, GrVerifiedDecisionV1[] verified,
        GrAcceptanceFactV1? previous)
    {
        var needed = receipt.Scope.Where(l => l.Effective.Length != 0).Select(l => l.PartId).ToHashSet();
        if (receipt.StockOperation == null || receipt.Physical != "RECEIVED" ||
            verified.Length != needed.Count || !needed.SetEquals(verified.Select(d => d.Source.PartId)) ||
            verified.Any(d => !Matches(receipt, d.Source, d.Task, d.Trace))) throw Invalid();
        var lines = new List<GrAcceptancePartV1>();
        foreach (var part in receipt.Parts.OrderBy(p => p.Id))
        {
            var scope = receipt.Scope.Single(s => s.PartId == part.Id);
            var amount = receipt.Amounts.Single(a => a.PartId == part.Id);
            var decision = verified.SingleOrDefault(d => d.Source.PartId == part.Id);
            var segments = decision?.Segments ?? [];
            if (amount.OriginalPhysicalQuantity == null || amount.PhysicalRoot == null ||
                decision == null && scope.Excluded.Length == 0) throw Invalid();
            ValidatePartition(scope, segments, amount.OriginalPhysicalQuantity, decision?.Discrete == true);
            string Total(string quality) => Fixed(segments.Where(s => s.Quality == quality)
                .Sum(s => Quantity(s.To) - Quantity(s.From)));
            lines.Add(new(part.Id, part.PoLineId, part.ScheduleId, part.PortionId, part.ArrivalRange,
                amount.CoordinateUnit, part.Unit, amount.OriginalPhysicalQuantity, part.Quantity, amount.PhysicalRoot.Value,
                scope, decision?.Source, segments, Total("ACCEPTED"), Total("REJECTED"), Total("HOLD"), Total("PENDING")));
        }
        var heads = Heads(verified.Select(d => d.Source));
        var id = ApplicationId(receipt, heads);
        return new(id, receipt.Id, receipt.PoId, receipt.PoRevisionId, receipt.StockOperation.Value,
            checked((previous?.Revision ?? 0) + 1), previous?.Id, receipt.ScopeVersion, receipt.ScopeTag, heads, lines.ToArray());
    }

    internal static void ValidatePartition(GoodsReceiptLineScopeV1 scope, IqcSegmentV1[] segments, string original, bool discrete)
    {
        var cursor = 0m;
        var index = 0;
        foreach (var range in scope.Effective.Select(r => (Range: r, Active: true))
            .Concat(scope.Excluded.Select(r => (Range: r, Active: false))).OrderBy(r => Quantity(r.Range.From)))
        {
            var end = Quantity(range.Range.To);
            if (cursor != Quantity(range.Range.From) || end <= cursor || discrete && end != decimal.Truncate(end))
                throw Invalid();
            if (!range.Active) { cursor = end; continue; }
            while (cursor < end)
            {
                if (index == segments.Length) throw Invalid();
                var segment = segments[index++];
                var to = Quantity(segment.To);
                if (segment.Quality is not ("ACCEPTED" or "REJECTED" or "HOLD" or "PENDING") ||
                    Quantity(segment.From) != cursor || to <= cursor || to > end || discrete && to != decimal.Truncate(to))
                    throw Invalid();
                cursor = to;
            }
        }
        if (cursor != Quantity(original) || index != segments.Length) throw Invalid();
    }
}
