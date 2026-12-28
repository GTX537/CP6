using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.StockKernel.StockProfileRegistryV1;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed partial class StockMoveBatchV1
{
    private string? locationStamp;

    private async Task HoldLocationsAsync(CancellationToken ct)
    {
        var supplied = warehouses.Evidence.Document.Members;
        Exact(Places(plan, Capacity.Proof), supplied.Select(w => w.Place));
        var required = supplied.Where(w => w.KindPolicy == "REGISTERED").OrderBy(w => w.Place.Location).ToArray();
        await new LocationKindStoreV1(db).Fence(required.Length != 0, ct);
        if (required.Length != 0)
        {
            var kinds = owner.LocationKinds ?? throw StockMoveAdmissionV1.Hidden();
            var views = await kinds.ResolveOwnedAsync(access, [.. required.Select(w => Address(w.Place))], ct);
            if (views.Length != required.Length || views.Where((v, i) =>
                v.State != "CURRENT" || v.Current == null || v.Current.Reference != required[i].Kind).Any())
                throw Unproven();
        }
        await CheckLocationsAsync(null, ct);
    }

    private LocationKindAddressV1 Address(StockMovePlaceV1 p) =>
        new(key.Tenant, key.Environment, null, p.Warehouse, p.Site, p.Location);

    // 旧仓允许由已签发的仓站映射补足空位，不能覆盖主数据中已有的相反结论。
    private async Task CheckLocationsAsync(StockCommittedCutV1? cut, CancellationToken ct)
    {
        var supplied = warehouses.Evidence.Document.Members;
        var ids = supplied.Select(w => w.Place.Location).ToArray();
        var warehouseIds = supplied.Select(w => w.Place.Warehouse).Distinct().Order().ToArray();
        var rows = await db.Warehouses.AsNoTracking().Where(w => warehouseIds.Contains(w.Id) && !w.IsDeleted)
            .ToDictionaryAsync(w => w.Id, ct);
        var locations = await access.TransferLocations().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        if (rows.Count != warehouseIds.Length || locations.Count != ids.Length) throw StockMoveAdmissionV1.Hidden();
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_warehouse_draft_v1.warehouses
                WHERE tenant_id={key.Tenant} AND id=ANY({warehouseIds}) AND lifecycle<>'ACTIVE')
            OR EXISTS(SELECT FROM cp6_location_draft_v1.locations
                WHERE tenant_id={key.Tenant} AND id=ANY({ids}) AND lifecycle<>'ACTIVE')
            OR EXISTS(SELECT FROM cp6_location_control_v1.controls
                WHERE tenant_id={key.Tenant} AND location_id=ANY({ids}) AND other_blocked)
            OR EXISTS(SELECT FROM unnest({ids}) l WHERE cp6_location_control_v1.open_blocks({key.Tenant},l))
            AS "Value"
            """).SingleAsync(ct)) throw Error("STOCK_RANGE_RESTRICTED");
        var stamps = new List<string>();
        var hierarchy = new LocationHierarchyStoreV1(db);
        foreach (var warehouseId in warehouseIds)
        {
            var warehouse = rows[warehouseId];
            var expected = supplied.First(x => x.Place.Warehouse == warehouseId).Place.Site;
            var linked = await db.Database.SqlQuery<Guid>($"""
                SELECT site_id AS "Value" FROM cp6_warehouse_draft_v1.warehouses
                WHERE tenant_id={key.Tenant} AND id={warehouseId}
                """).SingleOrDefaultAsync(ct);
            if (linked != Guid.Empty ? linked != expected : await db.Space_Sites.AsNoTracking().AnyAsync(s =>
                !s.IsDeleted && s.WarehouseCd == warehouse.WarehouseCd && s.Id != expected, ct))
                throw StockMoveAdmissionV1.Hidden();
            var policy = await hierarchy.Read(warehouseId, null, ct);
            if (policy != null && (!policy.Original.Enabled ||
                !await hierarchy.Compatible(warehouse, policy.Original.RootLevels, policy.Original.Edges, ct)))
                throw Unproven();
            stamps.Add(Digest(new { warehouseId, warehouse.WarehouseCd, linked, policy = policy?.Reference }));
        }
        var kinds = new LocationKindStoreV1(db);
        foreach (var suppliedPlace in supplied.OrderBy(w => w.Place.Location))
        {
            var p = suppliedPlace.Place;
            var location = locations[p.Location];
            if (location.WarehouseCd != rows[p.Warehouse].WarehouseCd || location.IsBlocked ||
                location.IsInitializationQuarantined) throw Error("STOCK_RANGE_RESTRICTED");
            var address = Address(p);
            var current = await kinds.Load(address, null, ct);
            if (current == null)
            {
                if (suppliedPlace.KindPolicy != "NOT_APPLICABLE" || suppliedPlace.Kind != null ||
                    await kinds.Load(address, null, ct, staged: true) != null) throw Unproven();
            }
            else
            {
                if (suppliedPlace.KindPolicy != "REGISTERED" || current.Reference != suppliedPlace.Kind ||
                    current.Change.Address != address || current.Change.Action != "REGISTER" ||
                    cut != null && (cut.ObservedAt < current.Change.From || cut.ObservedAt >= current.Change.Until))
                    throw Unproven();
                access.RequireLocationKindWindow(current.Change);
            }
            stamps.Add(Digest(new { p, location.LocationCd, location.ParentLocationCd, location.LocationLevel, current }));
        }
        var stamp = Digest(stamps);
        if (cut == null) locationStamp = stamp;
        else if (stamp != locationStamp) throw Unproven();
    }
}
