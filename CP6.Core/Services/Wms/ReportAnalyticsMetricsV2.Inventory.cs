using System.Globalization;
using System.Numerics;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.ReportAnalyticsProjectionV1;

namespace CP6.Core.Services.Wms;

internal static partial class ReportAnalyticsMetricsV2
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static Product? Identity(StockSourceRootV1[] roots)
    {
        var refs = roots.Select(r => r.Dimensions.ProductRef).ToArray();
        if (refs.Length == 0 || refs.Any(r => string.IsNullOrWhiteSpace(r.Owner) || string.IsNullOrWhiteSpace(r.Id) ||
            string.IsNullOrWhiteSpace(r.Version) || r.Digest is not { Length:64 })) return null;
        var products = refs.Select(r => new Product(r.Owner,Guid.TryParse(r.Id,out var id) ? id.ToString("D") : r.Id))
            .Distinct().ToArray();
        return products.Length == 1 ? products[0] : null;
    }

    // 更正只抵销明确关联的原区间。重叠、越界及改换位置均不选边。
    internal static ReturnStockSpanV1[]? Remaining(AnalyticsEvidenceV1 leg,AnalyticsEvidenceV1[] reversed)
    {
        static RmaRangeSetV1.Segment Segment(ReturnStockSpanV1 span) =>
            new(decimal.Parse(span.From,Invariant),decimal.Parse(span.To,Invariant));
        if (reversed.Length == 0) return leg.Ranges;
        var cuts = reversed.SelectMany(c => c.Ranges).ToLookup(s => s.RootId);
        if (reversed.Any(c => c.PoolId != leg.PoolId || c.Account != leg.Account || c.EffectiveAt != leg.EffectiveAt ||
            Units(c.SignedQuantity!).Sign == Units(leg.SignedQuantity!).Sign) ||
            cuts.Any(c => !leg.Ranges.Any(s => s.RootId == c.Key))) return null;
        var result = new List<ReturnStockSpanV1>();
        foreach (var group in leg.Ranges.GroupBy(s => s.RootId))
        {
            var original = group.Select(Segment).ToArray();
            var removed = cuts[group.Key].Select(Segment).ToArray();
            if (!RmaRangeSetV1.Subset(removed,original) ||
                RmaRangeSetV1.Measure(removed) != removed.Sum(s => s.To-s.From)) return null;
            result.AddRange(RmaRangeSetV1.Except(original,removed).Select(s =>
                new ReturnStockSpanV1(group.Key,RmaRangeSetV1.Text(s.From),RmaRangeSetV1.Text(s.To))));
        }
        return result.ToArray();
    }

    internal static WarehouseAnalysisV2 Calculate(DateTimeOffset at,StockSourceManifestV1 manifest,StockSourceFactV1[] facts,
        Projection data,IReadOnlyDictionary<string,AnalyticsCalendarV1?> policies,bool complete,BridgeHealthV2 health)
    {
        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        var months = new List<ReportMonthV2>();
        var activity = new List<Activity>();
        var issues = new List<Issue>();
        var badRanges = new HashSet<Guid>();
        var rows = data.Rows.Where(r => r.Position == "LOCATION").ToArray();
        var sites = rows.ToDictionary(r => r.PoolId,r => policies[r.Warehouse]);
        var calendars = policies.Select(p => p.Value is { } site
            ? new ReportCalendarV2(p.Key,site.SiteId,site.TimeZone,site.Revision,
                TimeZoneInfo.ConvertTime(at,TimeZoneInfo.FindSystemTimeZoneById(site.TimeZone)).ToString("yyyy-MM-dd",Invariant),null)
            : new ReportCalendarV2(p.Key,null,null,null,null,"SITE_DATE_UNAVAILABLE")).ToArray();
        var roots = facts.Where(f => f.Root != null).ToLookup(f => f.PoolId,f => f.Root!);
        var all = data.Evidence.Where(e => e.Kind == "MOVEMENT").ToDictionary(e => e.LegId!,StringComparer.Ordinal);
        var movements = all.Values.ToLookup(e => e.PoolId);
        var reversals = all.Values.Where(e => e.ReversesLegId != null).ToLookup(e => e.ReversesLegId!);
        foreach (var row in rows)
        {
            var pool = row.PoolId;
            // 投影已按业务截止筛腿并核过账面。此时尚未发生的零池没有产品和单位依据，也不占分母。
            if (!movements.Contains(pool) && row.QuantityReason == null && row.Quantity is { } quantity && Units(quantity).IsZero)
            {
                var zero = Format(0,38);
                months.Add(new(pool,row.Warehouse,row.Product,row.Owner,row.OwnerCode,row.Unit,row.UnitVersion,
                    zero,zero,zero,zero,zero,zero,zero,null));
                continue;
            }
            var zone = sites[pool] is { } site ? TimeZoneInfo.FindSystemTimeZoneById(site.TimeZone) : null;
            var day = zone == null ? default : TimeZoneInfo.ConvertTime(at,zone);
            var origin = roots[pool].ToDictionary(r => r.RootId);
            var selected = movements[pool].Where(e => e.Position == "LOCATION").ToArray();
            var relevant = selected.SelectMany(e => e.Ranges).Select(s => s.RootId).ToHashSet();
            var product = Identity(origin.Values.Where(r => relevant.Contains(r.RootId)).ToArray());
            var group = row.Owner == "UNKNOWN" || row.Unit == null || row.UnitVersion == null ? null :
                new Partition(row.Owner,row.OwnerCode,row.Unit,row.UnitVersion);
            var reason = row.QuantityReason ?? (zone == null ? "SITE_DATE_UNAVAILABLE" : null);
            if (group == null || product == null || reason != null) complete = false;
            if (product != null && group != null) issues.Add(new(product,row.Product,group,"","",0));
            BigInteger opening = 0, inbound = 0, outbound = 0, adjustment = 0, transfer = 0, returns = 0;
            var returnsKnown = true;
            if (row.Quantity == null) badRanges.Add(pool);
            foreach (var leg in selected)
            {
                var signed = Units(leg.SignedQuantity!);
                var when = leg.EffectiveAt;
                var local = zone != null && when.HasValue ? TimeZoneInfo.ConvertTime(when.Value,zone) : default;
                var inMonth = zone != null && when.HasValue && when <= at && day.Year == local.Year && day.Month == local.Month;
                if (!when.HasValue || when > at) reason ??= "STOCK_EFFECTIVE_CUT_UNPROVEN";
                var opposite = all.GetValueOrDefault(leg.OppositeLegId!);
                var correction = leg.ReversesLegId != null;
                var source = leg.Occurrence;
                if (inMonth)
                {
                    if (correction || opposite?.Position == "DIFFERENCE") adjustment += signed;
                    else if (signed.Sign < 0) outbound -= signed;
                    else inbound += signed;
                    if (!correction && (opposite?.Position == "LOCATION" || source?.Kind == "MOVE")) transfer += signed;
                    if (!correction && signed > 0)
                    {
                        if (source == null) returnsKnown = false;
                        else if (source.Kind == "RETURN" ||
                            source is { Kind:"RECEIPT", Producer:"WMS-IN-01", SourceKind:"RMA_RECEIPT" }) returns += signed;
                    }
                }
                else if (when <= at) opening += signed;

                if (leg.ReversesLegId is { } target)
                {
                    if (!all.TryGetValue(target,out var prior) || prior.Position != "LOCATION" || prior.ReversesLegId != null)
                    {
                        reason = "UNRESOLVED";
                        badRanges.Add(pool);
                    }
                    continue;
                }
                var reversed = reversals[leg.LegId!].ToArray();
                var remaining = Remaining(leg,reversed);
                var net = reversed.Aggregate(signed,(total,r) => total+Units(r.SignedQuantity!));
                if (remaining == null || remaining.Aggregate(BigInteger.Zero,(n,s) => n+Units(s.To)-Units(s.From)) != net*signed.Sign)
                {
                    reason = "UNRESOLVED";
                    badRanges.Add(pool);
                    continue;
                }
                // 只有正式发生原件能把出库认作需求。特别是 TRANSIT 自身无法区分发货和内部调拨。
                var issue = source is { Mode:"REAL", Kind:"SHIP" or "CONSUME" };
                if (signed < 0 && source == null && opposite?.Position is not ("LOCATION" or "DIFFERENCE") && inMonth)
                    complete = false;
                if (issue && inMonth && product != null && group != null)
                    issues.Add(new(product,row.Product,group,source!.Producer,source.OccurrenceDigest,-net));
                foreach (var span in remaining)
                {
                    var birth = signed > 0 && origin.TryGetValue(span.RootId,out var root) &&
                        root.OriginalId.ToString("D") == leg.Id && root.OriginalOwner == leg.Owner && root.LineKey == leg.LineKey;
                    activity.Add(new(pool,span,signed.Sign,when,birth,issue));
                }
            }
            if (row.Quantity != null && reason == null && (opening < 0 || opening+inbound-outbound+adjustment != Units(row.Quantity)))
                reason = "UNEXPLAINED";
            if (reason != null)
            {
                complete = false;
                reasons.Add(reason);
            }
            string? Value(BigInteger n) => reason == null ? Format(n,38) : null;
            var returnsReason = returnsKnown ? null : "RETURN_SOURCE_UNKNOWN";
            if (returnsReason != null) reasons.Add(returnsReason);
            months.Add(new(pool,row.Warehouse,row.Product,row.Owner,row.OwnerCode,row.Unit,row.UnitVersion,
                Value(opening),Value(inbound),Value(outbound),Value(adjustment),row.Quantity,Value(transfer),
                returnsKnown ? Value(returns) : null,reason ?? returnsReason));
        }
        var ranges = Ranges(activity,sites,at,IdleDays,out var duplicates);
        badRanges.UnionWith(duplicates);
        var totals = ranges.GroupBy(r => r.PoolId).ToDictionary(g => g.Key,
            g => g.Aggregate(BigInteger.Zero,(sum,r) => sum+Units(r.Quantity)));
        foreach (var row in rows)
            if (row.Quantity != null && totals.GetValueOrDefault(row.PoolId) != Units(row.Quantity)) badRanges.Add(row.PoolId);
        if (badRanges.Count != 0)
        {
            reasons.Add("STOCK_ROOT_POSITION_MISMATCH");
            complete = false;
            ranges = ranges.Where(r => !badRanges.Contains(r.PoolId)).ToArray();
        }
        if (ranges.Any(r => r.Bucket == "UNKNOWN")) reasons.Add("ORIGINAL_RECEIPT_UNKNOWN");
        if (ranges.Any(r => r.Bucket == "FUTURE_ANOMALY")) reasons.Add("FUTURE_ANOMALY");
        if (ranges.Any(r => r.HandlingIdle == null || r.DemandIdle == null)) reasons.Add("ACTIVITY_UNKNOWN");
        if (!complete) reasons.Add("INCOMPLETE_DENOMINATOR");
        if (health.Transport.State == "UNKNOWN") reasons.Add("BRIDGE_CUT_UNAVAILABLE");
        else if (health.Business.State == "UNKNOWN") reasons.Add("BRIDGE_RESULT_UNAVAILABLE");
        var abc = Rank(issues.ToArray(),complete);
        if (abc.Any(a => a.State == "UNRESOLVED")) reasons.Add("UNRESOLVED");
        return new(DefinitionV2,manifest.CutId,manifest.ContentDigest,at,ReportAbcPolicyV1.Version,IdleDays,
            "SITE_MONTH_TO_DATE","REQUESTED_POOLS",calendars,months.ToArray(),abc,ranges.Length,ranges,health,reasons.ToArray());
    }
}
