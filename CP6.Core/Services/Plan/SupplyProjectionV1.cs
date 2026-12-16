using System.Globalization;
using static CP6.Core.Services.Plan.SupplyStoreV1;

namespace CP6.Core.Services.Plan;

internal static class SupplyProjectionV1
{
    private static readonly string[] Owners = ["PLAN", "PUR", "MES", "WMS"];

    internal static bool Valid(SupplySourcePageV1 page) =>
        Owners.Contains(page.Owner) && page.QueryId != Guid.Empty && page.Watermark is > 0 and <= 9007199254740991L
        && page.Ordinal > 0 && page.Ordinal <= page.Count && page.Count <= 10000
        && page.Facts is { Length: <= 10000 } && page.Facts.All(fact => fact?.Native is { } native
            && native.Owner == page.Owner && native.ObjectId != Guid.Empty && native.LineId != Guid.Empty);

    private sealed record Entry(SupplyFactV1 Fact, DateTimeOffset ReceivedAt);
    internal static SupplyCutV1 Create(SupplyCaptureV1 command, string item, int scale, SupplyObservationV1[] observations)
    {
        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        if (observations.Any(o => o.NativeConflict)) reasons.Add("NATIVE_CONFLICT");
        var marks = new List<SupplyWatermarkV1>();
        foreach (var owner in Owners)
        {
            var chain = observations.Where(o => o.Page.Owner == owner).Select(o => o.Page)
                .GroupBy(p => p.Watermark).OrderBy(group => group.Key).ToArray();
            if (chain.Length == 0)
            {
                marks.Add(new(owner, 0, 0, 0, null));
                reasons.Add("SOURCE_MISSING");
                continue;
            }
            long expected = 1;
            foreach (var batch in chain)
            {
                var first = batch.First();
                if (batch.Key != expected++) reasons.Add("WATERMARK_GAP");
                var ordinals = batch.Select(p => p.Ordinal).Distinct().Count();
                if (ordinals != first.Count) reasons.Add("PAGE_GAP");
                if (batch.Count() != ordinals || batch.Any(p => p.Count != first.Count || p.QueryId != first.QueryId))
                    reasons.Add("PAGE_CONFLICT");
            }
            var last = chain[^1];
            marks.Add(new(owner, last.Key, last.Select(p => p.Ordinal).Distinct().Count(), last.First().Count, last.First().QueryId));
        }

        var entries = observations.SelectMany(o => o.Page.Facts.Select(f => new Entry(f, o.ReceivedAt)));
        var current = new Dictionary<SupplyNativeV1, Entry>();
        foreach (var source in entries.GroupBy(e => (e.Fact.Native.Owner, e.Fact.Native.ObjectId, e.Fact.Native.LineId)))
        {
            Entry? previous = null;
            var version = 1;
            foreach (var revision in source.GroupBy(e => e.Fact.Native.Version).OrderBy(g => g.Key))
            {
                if (revision.Select(e => NativeDigest(e.Fact)).Distinct().Skip(1).Any()) reasons.Add("NATIVE_CONFLICT");
                var entry = revision.MinBy(e => e.ReceivedAt)!;
                var fact = entry.Fact;
                if (revision.Key != version++ || fact.Previous != previous?.Fact.Native) reasons.Add("VERSION_GAP");
                if (fact.Semantics is not ("SNAPSHOT" or "DELTA" or "CORRECTION")
                    || fact.Semantics == "DELTA" && previous != null || fact.Semantics == "CORRECTION" && previous == null)
                    reasons.Add("SEMANTICS_UNKNOWN");
                // 同一原生行不能靠换阶段退回旧义务。跨单据转换必须走准确关联。
                if (previous?.Fact is { } old && (old.Lineage != fact.Lineage || old.Offset != fact.Offset
                    || old.Stage != fact.Stage && (old.Stage, fact.Stage) != ("FIRM", "CONVERTED")
                    || old.UnitId != fact.UnitId || old.Parent != null && (fact.Quantity < old.Quantity || fact.Parent == null)))
                    reasons.Add("TRANSITION_UNRESOLVED");
                previous = entry;
            }
            if (previous != null) current.Add(previous.Fact.Native, previous);
        }

        var rows = new List<SupplyRowV1>();
        foreach (var lineage in current.Values.GroupBy(entry => entry.Fact.Lineage))
        {
            if (lineage.Key == Guid.Empty || lineage.Count(e => e.Fact.Parent == null) != 1)
                reasons.Add("TRANSITION_UNRESOLVED");
        }
        var children = current.Values.Where(e => e.Fact.Parent != null).ToLookup(e => e.Fact.Parent!);
        var proofs = new HashSet<Guid>();
        foreach (var (native, entry) in current.OrderBy(pair => pair.Value.Fact.Lineage)
                     .ThenBy(pair => pair.Value.Fact.Offset).ThenBy(pair => pair.Key.Owner, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Key.ObjectId).ThenBy(pair => pair.Key.LineId))
        {
            var fact = entry.Fact;
            if (!ValidStage(fact) || fact.Parent == null && fact.TransferProof != null)
                reasons.Add("STAGE_UNKNOWN");
            if (fact.Parent != null && (!current.TryGetValue(fact.Parent, out var parent)
                || !Replaces(parent.Fact, fact) || fact.TransferProof is not { } proof
                || proof == Guid.Empty || !proofs.Add(proof))) reasons.Add("TRANSITION_UNRESOLVED");
            if (fact.UnitId != command.Window.Scope.Unit.Id || !Exact(fact.Quantity) || !Exact(fact.Offset)
                || fact.Quantity == 0 || fact.OccurredAt == default || fact.RecordedAt == default || fact.AvailableAt == default)
            {
                reasons.Add("COORDINATE_UNKNOWN");
                continue;
            }
            var end = fact.Offset;
            var remaining = fact.Quantity;
            foreach (var child in children[native].Select(e => e.Fact).OrderBy(f => f.Offset))
            {
                if (!Exact(child.Offset) || !Exact(child.Quantity)) { reasons.Add("COORDINATE_UNKNOWN"); continue; }
                if (child.Offset < end || child.Offset + child.Quantity > fact.Offset + fact.Quantity)
                {
                    reasons.Add("SLICE_OVERLAP");
                    continue;
                }
                end = child.Offset + child.Quantity;
                remaining -= child.Quantity;
            }
            if (fact.Stage == "CONVERTED" && remaining != 0) reasons.Add("TRANSITION_UNRESOLVED");
            if (fact.Eligibility is not ("SATISFIED" or "HOLD" or "REJECT" or "EXIT")) reasons.Add("ELIGIBILITY_UNKNOWN");
            if (fact.Protected is not { } reserved || !Exact(reserved) || reserved > remaining)
                reasons.Add("PROTECTION_UNKNOWN");
            if (fact.Pegging is { } peg && (peg.RunId == Guid.Empty || peg.DemandId == Guid.Empty
                || !Exact(peg.Quantity) || peg.Quantity <= 0 || peg.Quantity > remaining)) reasons.Add("PEGGING_INVALID");
            if (remaining == 0) continue;
            var eligible = fact.Eligibility == "SATISFIED" && fact.Stage is not ("PR" or "CONVERTED")
                && fact.AvailableAt < command.Window.Until && fact.Protected is >= 0 && fact.Protected <= remaining
                ? remaining - fact.Protected.Value : 0m;
            rows.Add(new(fact, entry.ReceivedAt, remaining, eligible));
        }
        // 合法的跨阶段边严格向前，只有完整图才回溯。即使代表已全量退出也保留它的原始凭证。
        if (reasons.Count == 0)
        {
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                var path = new List<SupplyFactV1>();
                for (var parent = row.Fact.Parent; parent != null; parent = current[parent].Fact.Parent)
                    path.Add(current[parent].Fact);
                rows[index] = row with { Replaces = path.ToArray() };
            }
        }
        var inputs = observations.OrderBy(o => o.Page.Owner, StringComparer.Ordinal).ThenBy(o => o.Page.Watermark)
            .ThenBy(o => o.Page.Ordinal).ThenBy(o => o.Digest, StringComparer.Ordinal)
            .Select(o => new SupplyPageRefV1(o.Page.Owner, o.Page.Watermark, o.Page.QueryId, o.Page.Ordinal,
                o.Page.Count, o.Digest, o.ReceivedAt)).ToArray();
        // 来源原量始终留在事实账。代表不唯一时不输出任何可被误用的候选。
        return new(Guid.NewGuid(), command.Window, item, command.PageSize,
            Frontier(observations.Select(o => FrontierEntry(o.Digest, o.NativeConflict))),
            marks.ToArray(), inputs, reasons.Count == 0 ? rows.ToArray() : [], reasons.ToArray());

        bool Exact(decimal value) => value is >= 0 and <= 9999999999999999m && decimal.Round(value, Math.Min(8, scale)) == value;
    }

    private static bool ValidStage(SupplyFactV1 fact) => (fact.Native.Owner, fact.Stage) is
        ("PLAN", "FIRM" or "CONVERTED") or ("PUR", "PR" or "PO") or ("MES", "WO") or ("WMS", "STOCK");

    private static bool Replaces(SupplyFactV1 parent, SupplyFactV1 child) =>
        parent.Lineage == child.Lineage && (parent.Stage, child.Stage) is
            ("FIRM" or "CONVERTED", "PR" or "PO" or "WO") or ("PR", "PO") or ("PO" or "WO", "STOCK");

    internal static SupplyPageV1 Page(SupplyCutV1 cut, string view, int ordinal, bool current)
    {
        var pages = Math.Max(1, (cut.Rows.Length + cut.PageSize - 1) / cut.PageSize);
        if (ordinal < 1 || ordinal > pages) throw ItemPlanningPolicyRulesV1.Error(ItemPlanningPolicyRulesV1.NotVisible, 404);
        var rows = view == "MRP" ? cut.Rows : cut.Rows.Select(row =>
            row.Fact.Stage == "FIRM" ? row with { Eligible = 0 } : row).ToArray();
        var slice = rows.Skip((ordinal - 1) * cut.PageSize).Take(cut.PageSize).ToArray();
        var total = cut.State == "UNKNOWN" ? null : rows.Sum(row => row.Eligible).ToString("0.########", CultureInfo.InvariantCulture);
        var digest = Hash(cut);
        return new(cut.Id, view, cut.Window, cut.ItemCd, ordinal, pages, digest,
            Hash(new { digest, view, ordinal, pages, slice, total }), cut.State, current ? "CURRENT" : "STALE",
            total, cut.Watermarks, cut.SourcePages, slice, cut.Reasons);
    }
}
