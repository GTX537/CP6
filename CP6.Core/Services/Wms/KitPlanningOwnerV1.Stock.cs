using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.KitCompositionV1;

namespace CP6.Core.Services.Wms;

public sealed partial class KitPlanningOwnerV1
{
    private async Task<KitPlaceV1[]> Places(OperationsAccessV1 a, bool current, CancellationToken ct)
    {
        var configured = sites.WarehouseSites.ToArray();
        if (configured.Any(m => m == null || m.SiteId == Guid.Empty || m.WarehouseId == Guid.Empty) ||
            configured.Select(m => m.WarehouseId).Distinct().Count() != configured.Length)
            throw Fail("KIT_SITE_CONFIGURATION_INVALID");
        var mapping = configured.ToDictionary(m => m.WarehouseId, m => m.SiteId);
        var ids = mapping.Keys.ToArray();
        var locations = a.ReplenishPlanningLocations();
        if (current) locations = locations.Where(l => !l.IsBlocked && !l.IsInitializationQuarantined);
        var rows = await (from l in locations join w in db.Warehouses.AsNoTracking() on l.WarehouseCd equals w.WarehouseCd
            where !w.IsDeleted && ids.Contains(w.Id) orderby w.WarehouseCd, l.LocationCd
            select new { l.Id, Warehouse = w.Id, w.WarehouseCd, l.LocationCd }).ToArrayAsync(ct);
        a.AtCommit(_ => configured.SequenceEqual(sites.WarehouseSites) ? Task.CompletedTask : throw Hidden());
        return rows.Select(x => new KitPlaceV1(x.Id, x.Warehouse, x.WarehouseCd, x.LocationCd, mapping[x.Warehouse])).ToArray();
    }

    private async Task<KitStockV1> Eligible(OperationsAccessV1 a, KitSelectionV1 selection, KitRecipeV1 recipe,
        KitBirthV1? birth, KitPlaceV1[] places, CancellationToken ct)
    {
        if (selection.OrderId == Guid.Empty || selection.PoolIds is not { Length: > 0 and <= 200 } ||
            selection.PoolIds.Distinct().Count() != selection.PoolIds.Length) throw Fail("KIT_SELECTION_INVALID", 400);
        var assemble = selection.Direction == "ASSEMBLE";
        var demand = new FulfilmentRefV1(Owner, selection.OrderId.ToString("D"), selection.Definition.Version,
            Hash(new { selection.OrderId, selection.Definition, selection.Direction, selection.Predecessor }));
        var use = new StockRequestedUseV1("CONSUME", recipe.Output.Item.Purpose, demand, StockRef(recipe.Baseline));
        var access = await a.SourceAsync(OperationsOwnerV1.Stock, ct);
        var capture = await stock.KitCut(access, selection.PoolIds, use, ct);
        var ranges = new List<KitRangeV1>();
        foreach (var poolId in selection.PoolIds)
        {
            var facts = capture.Facts.Where(x => x.PoolId == poolId).ToArray();
            var pool = facts.Single(x => x.Pool != null).Pool!;
            var place = places.SingleOrDefault(p => p.Warehouse == pool.Warehouse && p.Location == pool.Location)
                ?? throw Hidden();
            if (place.SiteId != recipe.Site.Id || pool.BookCoverage != "COMPLETE" || pool.Availability.Status != "COMPLETE")
                throw Fail("KIT_POOL_UNPROVEN");
            var roots = facts.Where(x => x.Root != null).ToDictionary(x => x.Root!.RootId, x => x.Root!);
            var blocked = facts.Where(x => x.Restriction != null).SelectMany(x => x.Restriction!.Spans).ToLookup(x => x.RootId);
            foreach (var slice in facts.Where(x => x.Slice != null).Select(x => x.Slice!))
            {
                // 本卡没有领取、转移或解除 Claim 的权限。带保护的区间不作为自由份额。
                if (slice.Controls.Length != 0 || slice.ControlCoverage is not (null or "COMPLETE")) continue;
                var span = slice.Span;
                if (!roots.TryGetValue(span.RootId, out var root) || root.OriginalId == Guid.Empty ||
                    !Text(root.LineKey, 256) || !Digest(root.Source.Digest)) throw Fail("KIT_ROOT_UNPROVEN");
                var dimensions = root.Dimensions;
                if (dimensions.Lot.Kind == "TRACKED" && dimensions.Lot.LotCode != pool.Lot ||
                    dimensions.Lot.Kind == "NOT_TRACKED" && pool.Lot != "") continue;
                var occurrence = assemble
                    ? recipe.Inputs.SingleOrDefault(x => Matches(x.Item, dimensions, recipe.Site.Id))?.OccurrenceId
                    : birth?.RootId == root.RootId && birth.Lot == dimensions.Lot && Matches(recipe.Output.Item, dimensions, recipe.Site.Id)
                        ? recipe.Output.OccurrenceId : (Guid?)null;
                if (occurrence == null) continue;
                var left = Number(span.From, true);
                var end = Number(span.To);
                foreach (var stop in blocked[span.RootId].OrderBy(x => Number(x.From, true)))
                {
                    var start = Number(stop.From, true);
                    if (start >= end) break;
                    if (left < start) ranges.Add(new(occurrence.Value, poolId, place, root, Amount(left), Amount(start)));
                    left = System.Numerics.BigInteger.Max(left, Number(stop.To));
                }
                if (left < end) ranges.Add(new(occurrence.Value, poolId, place, root, Amount(left), Amount(end)));
            }
        }
        return new(a.ActorId, capture.Manifest, ranges.ToArray());
    }
}
