using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.MobileWorkProtocolV3;

namespace CP6.Core.Services.Integration;

internal sealed partial class OperationsAccessV1
{
    internal void WorkFields(bool write)
    {
        foreach (var field in new[] { "AssignedTo", "Instruction", "Remarks", "ExceptionDescription" })
            if (!authority.Fields.Fields.TryGetValue(field, out var grant) || !grant.CanRead || write && !grant.CanWrite)
                throw Hidden();
    }

    internal IQueryable<MobileWorkRowV3> VisibleWork(IQueryable<MobileWorkRowV3> rows)
    {
        WorkFields(false);
        if (authority.Scope == 1) rows = rows.Where(row => row.Creator == ActorId);
        else if (authority.Scope != 5)
        {
            var ids = StandaloneDepartmentScopeV1.Objects(db, authority, "mobile-task");
            rows = rows.Where(row => ids.Contains(row.TaskId));
        }
        var locations = MobileLocations();
        return rows.Where(row => locations.Any(l => l.WarehouseCd == row.Warehouse && l.LocationCd == row.FromCd)
            && locations.Any(l => l.WarehouseCd == row.Warehouse && l.LocationCd == row.ToCd));
    }

    internal async Task RequireWorkLocation(MobileWorkSourceV3 source, bool creating, string? deviceArea, CancellationToken ct)
    {
        if (creating && authority.Scope is not (1 or 5)) throw Hidden();
        var locations = MobileLocations().Where(l => l.WarehouseCd == source.WarehouseCd
            && (l.LocationCd == source.From || l.LocationCd == source.To));
        var rows = await locations.Select(l => new { l.LocationCd, l.AreaCd, l.IsBlocked }).ToArrayAsync(ct);
        if (!rows.Any(l => l.LocationCd == source.From) || !rows.Any(l => l.LocationCd == source.To)
            || !string.IsNullOrEmpty(deviceArea) && rows.Any(l => l.AreaCd != deviceArea)) throw Hidden();
        if (rows.Any(l => l.IsBlocked)) throw Conflict("LOCATION_OPERATION_BLOCKED");
    }
}
