using System.Globalization;
using System.Numerics;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms.StockKernel;

namespace CP6.Core.Services.Wms;

internal static class ReportAnalyticsProjectionV1
{
    internal const string Definition = "STOCK_POSITION/1";
    internal const string MissingValue = "FINANCE_VALUATION_CUT_UNAVAILABLE";
    private const string MissingHistory = "STOCK_EFFECTIVE_CONTROLS_UNPROVEN";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly BigInteger Scale = 100_000_000;

    internal sealed record Projection(AnalyticsRowV1[] Rows, AnalyticsTotalV1[] Totals,
        AnalyticsEvidenceV1[] Evidence, string[] Reasons);

    private static OrderPriceCorrectionException Invalid(string message = "INCONSISTENT_CUT") => new(message, 409);
    private static OrderPriceCorrectionException Overflow() => new("METRIC_OVERFLOW", 422);

    internal static BigInteger Units(string value)
    {
        if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                Invariant, out var number) || number.ToString("0.00000000", Invariant) != value && RmaRangeSetV1.Text(number) != value ||
            number is <= -10000000000000m or >= 10000000000000m) throw Overflow();
        return new BigInteger(number * 100000000m);
    }

    internal static string Format(BigInteger units, int precision = 21)
    {
        var magnitude = BigInteger.Abs(units);
        if (magnitude >= BigInteger.Pow(10, precision)) throw Overflow();
        return (units.Sign < 0 ? "-" : "") + (magnitude / Scale).ToString(Invariant) + "." +
            (magnitude % Scale).ToString("D8", Invariant);
    }

    internal static AnalyticsTotalV1[] Totals(IEnumerable<AnalyticsRowV1> rows) =>
        rows.Where(r => r.Unit != null && r.UnitVersion != null && r.Owner != "UNKNOWN")
            .GroupBy(r => (r.Owner, r.OwnerCode, r.Unit, r.UnitVersion, r.Position))
            .Select(g =>
            {
                var missing = g.FirstOrDefault(r => r.Quantity == null);
                return new AnalyticsTotalV1(g.Key.Owner, g.Key.OwnerCode, g.Key.Unit!, g.Key.UnitVersion!, g.Key.Position,
                    missing == null ? Format(g.Aggregate(BigInteger.Zero, (sum,r) => sum + Units(r.Quantity!)), 38) : null,
                    missing?.QuantityReason);
            }).ToArray();

    internal static Projection Build(AnalyticsRequestV1 request, StockSourceManifestV1 manifest, StockSourceFactV1[] facts)
    {
        if (manifest.Schema != StockSourcePageV1.Schema || manifest.DigestDomain != StockSourcePageV1.DigestDomain)
            throw Invalid("SCHEMA_UNSUPPORTED");
        if (manifest.FactCount != facts.Length || !request.PoolIds.SequenceEqual(manifest.PoolIds) ||
            !manifest.NativeFrontier.Select(v => v.PoolId).SequenceEqual(request.PoolIds) ||
            facts.Any(f => !request.PoolIds.Contains(f.PoolId)) || manifest.RequestedUse != request.Context?.RequestedUse ||
            manifest.ContentDigest != StockSourcePageV1.Content(manifest, facts)) throw Invalid();
        var history = request.Mode != "CURRENT";
        var asOf = request.AsOf ?? manifest.ObservedAt;
        if (asOf > manifest.ObservedAt) throw Invalid("REPORT_TIME_OUTSIDE_CUT");
        var rows = new List<AnalyticsRowV1>();
        var evidence = new List<AnalyticsEvidenceV1>();
        var reasons = new SortedSet<string>(StringComparer.Ordinal) { MissingValue };
        var legs = new Dictionary<string, StockSourceMovementV1>(StringComparer.Ordinal);
        var groups = facts.ToLookup(f => f.PoolId);
        var counters = new List<(AnalyticsRowV1 Row, StockSourceMovementV1 Leg)>();
        var ranges = new List<(Guid Pool, ReturnStockSpanV1 Span)>();
        foreach (var id in request.PoolIds)
        {
            var group = groups[id].ToArray();
            var books = group.Where(f => f.Pool != null).ToArray();
            if (books.Length != 1 || books[0].Pool is not { } pool || pool.Availability.PoolId != id) throw Invalid();
            var roots = group.Where(f => f.Root != null).Select(f => f.Root!).ToArray();
            var movements = group.Where(f => f.Movement?.SignedQuantity != null).Select(f => f.Movement!).ToArray();
            var selected = movements.Where(m => !history || m.EffectiveAt <= asOf).ToArray();
            var includedRoots = selected.SelectMany(m => m.RootRanges).Select(r => r.RootId).ToHashSet();
            var relevant = roots.Where(r => !history || includedRoots.Contains(r.RootId)).ToArray();
            var owner = pool.OwnerType switch
            {
                "SELF" when string.IsNullOrEmpty(pool.OwnerCode) => "SELF",
                "CUSTOMER" or "VMI" or "SUPPLIER" when !string.IsNullOrWhiteSpace(pool.OwnerCode) => pool.OwnerType,
                _ => "UNKNOWN"
            };
            if (relevant.Any(r => r.Dimensions.Owner.Kind != pool.OwnerType)) owner = "UNKNOWN";
            if (owner == "UNKNOWN") reasons.Add("OWNER_UNKNOWN");
            var unit = pool.BaseUomRef;
            if (unit == null || string.IsNullOrWhiteSpace(unit.Id) || string.IsNullOrWhiteSpace(unit.Version) ||
                relevant.Any(r => r.Dimensions.BaseUomRef != unit)) { unit = null; reasons.Add("BASE_UOM_UNKNOWN"); }
            string? gap = pool.BookCoverage == "COMPLETE" && pool.BookPhysical != null ? null :
                pool.BookCoverage == "UNEXPLAINED" ? "UNEXPLAINED" :
                pool.Availability.Reason is null or "STOCK_USE_REQUIRED" ? "STOCK_BOOK_UNPROVEN" : pool.Availability.Reason;
            if (history && movements.Any(m => m.EffectiveCoverage != "COMPLETE" || !m.EffectiveAt.HasValue))
                gap = "STOCK_EFFECTIVE_CUT_UNPROVEN";
            if (movements.Any(m => m.LegId == null || m.OppositeLegId == null || m.AccountDigest == null) ||
                !includedRoots.IsSubsetOf(relevant.Select(r => r.RootId))) gap = "STOCK_NATIVE_HISTORY_UNPROVEN";
            var signed = selected.Where(m => m.LegKind == "LOCATION")
                .Aggregate(BigInteger.Zero, (sum,m) => sum + Units(m.SignedQuantity!));
            if (gap == null && (signed < 0 || movements.Where(m => m.LegKind == "LOCATION")
                .Aggregate(BigInteger.Zero, (sum,m) => sum + Units(m.SignedQuantity!)) != Units(pool.BookPhysical!)))
                gap = "UNEXPLAINED";
            if (gap != null) reasons.Add(gap);
            var freeState = request.Context == null ? "NOT_EVALUATED" :
                !history && gap == null && manifest.Coverage == "COMPLETE" &&
                pool.Availability is { Status: "COMPLETE", FreeForNewClaim: not null } ? "KNOWN" : "UNKNOWN";
            var control = history ? MissingHistory : gap ?? pool.Availability.Reason ?? manifest.Reason;
            if (control != null) reasons.Add(control);
            var location = new AnalyticsRowV1(id, pool.Warehouse, pool.Location, pool.Product, pool.Lot, owner,
                owner == "UNKNOWN" ? null : pool.OwnerCode, unit?.Id ?? pool.BaseUnit, unit?.Version, "LOCATION", null,
                gap == null ? Format(signed) : null, history || gap != null ? null : pool.BookAllocated,
                freeState == "KNOWN" ? pool.Availability.FreeForNewClaim : null, freeState, gap, control, null, null, MissingValue);
            rows.Add(location);
            if (!history || manifest.Evaluation == "EFFECTIVE_RESTATED")
                ranges.AddRange(group.Where(f => f.Slice != null).Select(f => (id, f.Slice!.Span)));
            foreach (var root in relevant)
                evidence.Add(new(id, "ROOT", root.Source.Owner, root.Source.Id, root.Source.Version, root.Source.Digest,
                    manifest.Schema, manifest.DigestDomain, null, null, null, null, null, null,
                    group.Where(f => f.Slice?.Span.RootId == root.RootId && (!history || manifest.Evaluation != "CURRENT"))
                        .Select(f => f.Slice!.Span).ToArray(), RootId: root.RootId));
            foreach (var movement in selected)
            {
                if (movement.LegId == null) continue;
                if (!legs.TryAdd(movement.LegId, movement)) throw Invalid();
                if (movement.LegKind is "TRANSIT" or "EXTERNAL" or "CONSUMED" or "VOID")
                    counters.Add((location, movement));
                evidence.Add(new(id, "MOVEMENT", movement.OriginalOwner, movement.OriginalId.ToString("D"),
                    movement.Sequence ?? movement.LegId, movement.ResultDigest, manifest.Schema, manifest.DigestDomain,
                    movement.LegId, movement.OppositeLegId, movement.ReversesLegId, movement.LegKind,
                    movement.SignedQuantity, movement.EffectiveAt, movement.RootRanges, Account: movement.AccountDigest,
                    LineKey: movement.LineKey, MovementId: movement.MovementId, ExecutionKey: movement.ExecutionKey));
            }
            if (history) continue;
            foreach (var fact in group)
            {
                if (fact.Restriction is { } restriction)
                {
                    var head = restriction.Head;
                    var source = head.NativeRef;
                    evidence.Add(new(id, restriction.Kind, source.Owner, source.Id, source.Version, source.Digest,
                        head.Schema, head.DigestDomain, null, null, null, null, null, null, restriction.Spans, NativeHead: head));
                }
                if (fact.Claim is { } claim)
                    evidence.Add(new(id, "CLAIM", "WMS-STOCK-01", claim.ClaimId.ToString("D"), claim.Revision,
                        manifest.ContentDigest, manifest.Schema, manifest.DigestDomain, null, null, null, null, null, null,
                        group.Where(f => f.Slice?.Controls.Any(c => c.SubjectId == claim.ClaimId) == true)
                            .Select(f => f.Slice!.Span).ToArray(), Claim: claim));
            }
        }
        foreach (var leg in legs.Values)
        {
            if (leg.OppositeLegId != null && legs.TryGetValue(leg.OppositeLegId, out var other) &&
                (other.OppositeLegId != leg.LegId || other.OriginalId != leg.OriginalId ||
                 Units(other.SignedQuantity!) != -Units(leg.SignedQuantity!) || !leg.RootRanges.SequenceEqual(other.RootRanges)))
                throw Invalid();
        }
        // 同一根在跨池移动后不能同时占据两处。以连续区间端点核对，不按行数计量。
        var invalid = new HashSet<Guid>();
        foreach (var root in ranges.GroupBy(r => r.Span.RootId))
        {
            BigInteger end = -1;
            foreach (var (_, span) in root.OrderBy(r => Units(r.Span.From)))
            {
                if (Units(span.From) < end || Units(span.From) >= Units(span.To))
                {
                    invalid.UnionWith(root.Select(r => r.Pool));
                    break;
                }
                end = Units(span.To);
            }
        }
        foreach (var group in counters.GroupBy(item => (item.Row.Product, item.Row.Lot, item.Row.Owner, item.Row.OwnerCode,
                     item.Row.Unit, item.Row.UnitVersion, item.Leg.LegKind, item.Leg.AccountDigest)))
        {
            var anchor = group.First().Row;
            var sum = group.Aggregate(BigInteger.Zero, (n,x) => n + Units(x.Leg.SignedQuantity!));
            var gap = sum < 0 || group.Any(i => i.Row.Quantity == null || invalid.Contains(i.Row.PoolId))
                ? "COUNTERPART_COVERAGE_UNKNOWN" : null;
            if (gap != null) reasons.Add(gap);
            rows.Add(anchor with { Position = group.Key.LegKind!, Location = null, Account = group.Key.AccountDigest,
                Quantity = gap == null ? Format(sum) : null, QuantityReason = gap, Allocated = null, Free = null,
                FreeState = "NOT_EVALUATED", ControlReason = "NON_LOCATION" });
        }
        if (invalid.Count != 0)
        {
            const string reason = "STOCK_ROOT_POSITION_MISMATCH";
            reasons.Add(reason);
            for (var i = 0; i < rows.Count; i++)
                if (invalid.Contains(rows[i].PoolId))
                    rows[i] = rows[i] with { Quantity = null, QuantityReason = reason, Allocated = null, Free = null,
                        FreeState = "UNKNOWN", ControlReason = reason };
        }
        return new(rows.ToArray(), Totals(rows), evidence.ToArray(), reasons.ToArray());
    }
}
