using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms;

public partial class StockMovementService
{
    private sealed record MovePosition(Guid? Row, string Warehouse, string Location, string Product, string Lot,
        MoveStockMetadata Metadata, string Dimension, decimal Physical, decimal Allocated);

    private async Task RecheckMoveBeforeWriteAsync(StockMoveBatchV1 move, OperationsAccessV1 access,
        IStockQuantitySourceV1 owner, StockPostingAuthorityV1 plan, StockPostingSourceCutV1 address,
        StockPostingLineEffectV1[] effects, string? roster, StockPostingSourceLedgerV1 participant,
        Guid posting, CancellationToken ct)
    {
        var held = await move.Purchase.CaptureAsync(plan.Request.ExpectedPools.Select(p => p.PoolId).ToArray(), ct);
        var committed = held.Committed;
        await move.VerifyAsync(committed, false, ct);
        await participant.RecheckMoveBudgetAsync(ct);
        var group = await ReservationUseGateV1.Posting(_db, access, owner, address.Canonical, plan.Manifest.PostingKind,
            plan.Authority, plan.Manifest.Scope, plan.Lines.SelectMany(l => l.Claims).ToArray(), ct,
            effects: effects, transport: address.Transport, managed: true, committed: committed);
        if (group != roster) throw StockProfileRegistryV1.Unproven();
        await move.Capacity.CheckMoveAsync(effects, committed, posting, ct);
        await RequirePostingPoolVersions(plan, effects, ct);
        var lines = plan.Lines.ToDictionary(l => l.LineKey, StringComparer.Ordinal);
        await held.Check(effects.Select(e => (e, lines[e.LineKey].Claims)).ToArray(), ct);
        foreach (var effect in effects)
        {
            var line = lines[effect.LineKey];
            if (effect.From.Kind != "TRANSIT") await StockPostingLegsV1.RequireHeld(_db, effect, ct, committed);
            await StockPostingLegsV1.Identity(_db, new(QuantityOwner, posting, plan.Intent.Digest), effect,
                effect.Spans, line.Dimensions, line.Allowance, false, ct);
        }

        // 先投影所有腿，包含同一空位的多次入账。不能用第一笔写入替代对后一笔的资格判断。
        var positions = new Dictionary<(Guid Warehouse, Guid Location, string Product, string Lot), MovePosition>();
        var initial = held.Pools.ToDictionary(p => p.Id);
        foreach (var effect in effects)
        {
            var item = lines[effect.LineKey];
            var claimed = item.Claims.SelectMany(c => c.Spans).Sum(s => StockRmaPostingV1.Number(s.To) - StockRmaPostingV1.Number(s.From));
            var metadata = move.ArrivalMetadata(effect) ?? new MoveStockMetadata(item.Dimensions.Owner.Kind, item.OwnerCode, item.Unit.Id,
                null, null, null, null, StockQcStatus.Passed, false);
            foreach (var leg in new[] { effect.From, effect.To }.Where(l => l.Kind == "LOCATION"))
            {
                var place = item.Places.Single(p => p.Warehouse == leg.Warehouse && p.Location == leg.Location);
                var id = (place.Warehouse, place.Location, item.ProductCode, item.LotCode);
                var dimension = StockPostingPoolWriterV1.DimensionKey(item.Dimensions with { SiteId = place.Site });
                if (!positions.TryGetValue(id, out var position))
                {
                    var warehouse = await _db.Warehouses.AsNoTracking().Where(w => w.Id == place.Warehouse && !w.IsDeleted)
                        .Select(w => w.WarehouseCd).SingleOrDefaultAsync(ct) ?? throw StockMoveAdmissionV1.Hidden();
                    var location = await access.TransferLocations().SingleOrDefaultAsync(l =>
                        l.Id == place.Location && l.WarehouseCd == warehouse, ct) ?? throw StockMoveAdmissionV1.Hidden();
                    await access.RequireStockKey(warehouse, location.LocationCd, item.ProductCode, item.LotCode, leg.Delta > 0, ct);
                    await access.GuardNewLocationUse(warehouse, location.LocationCd, ct);
                    if (await IsLocationFrozenAsync(warehouse, location.LocationCd, ct)) throw Error("STOCK_RANGE_RESTRICTED");
                    var row = await _db.Stocks.AsNoTracking().SingleOrDefaultAsync(s => !s.IsDeleted &&
                        s.WarehouseCd == warehouse && s.LocationCd == location.LocationCd &&
                        s.ProductCd == item.ProductCode && s.LotNo == item.LotCode, ct);
                    if (row != null && (!initial.Remove(row.Id, out var book) || book.Physical != row.PhysicalQty ||
                        book.Allocated != row.AllocatedQty || row.AvailableQty != book.Physical - book.Allocated ||
                        await _db.Database.SqlQuery<bool>($"""
                            SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.pool_writes
                                WHERE tenant_id={_db.CurrentTenantId} AND pool_id={row.Id}
                                AND dimension_digest<>{dimension}) AS "Value"
                            """).SingleAsync(ct))) throw Error("STOCK_POOL_DIMENSION_CONFLICT", 409);
                    position = new(row?.Id, warehouse, location.LocationCd, item.ProductCode, item.LotCode,
                        row == null ? metadata : MoveStockMetadata.From(row), dimension, row?.PhysicalQty ?? 0, row?.AllocatedQty ?? 0);
                }

                if (leg.Delta < 0)
                {
                    if (position.Row == null) throw StockMoveAdmissionV1.Hidden();
                    metadata = position.Metadata;
                    if (effect.To.Kind == "TRANSIT") move.RememberDispatch(effect, metadata);
                    if (metadata.OwnerType != item.Dimensions.Owner.Kind || metadata.OwnerCd != item.OwnerCode ||
                        metadata.UnitCd != item.Unit.Id || metadata.RecallFlag || metadata.QcStatus != StockQcStatus.Passed &&
                        !(metadata.QcStatus == StockQcStatus.Pending && move.Inspected(effect)))
                        throw Error("STOCK_POOL_DIMENSION_CONFLICT", 409);
                }
                if (metadata != position.Metadata || position.Dimension != dimension) throw Error("STOCK_POOL_DIMENSION_CONFLICT", 409);
                var next = position with
                {
                    Physical = position.Physical + leg.Delta,
                    Allocated = position.Allocated + (leg.Delta < 0 ? -claimed : claimed)
                };
                if (next.Allocated < 0 || next.Physical < next.Allocated) throw Error("STOCK_QUANTITY_UNAVAILABLE");
                positions[id] = next;
            }
        }
        if (initial.Count != 0) throw Error("STOCK_POOL_VERSION_CONFLICT", 409);
        access.AtCommit(async t =>
        {
            foreach (var p in positions.Values)
            {
                var row = await access.InventoryStocks().SingleOrDefaultAsync(s => s.WarehouseCd == p.Warehouse &&
                    s.LocationCd == p.Location && s.ProductCd == p.Product && s.LotNo == p.Lot, t);
                if (row == null || p.Row != null && p.Row != row.Id) throw StockMoveAdmissionV1.Hidden();
                if (row.PhysicalQty != p.Physical || row.AllocatedQty != p.Allocated ||
                    row.AvailableQty != p.Physical - p.Allocated || MoveStockMetadata.From(row) != p.Metadata ||
                    await IsLocationFrozenAsync(p.Warehouse, p.Location, t)) throw StockProfileRegistryV1.Unproven();
            }
        });
    }
}
