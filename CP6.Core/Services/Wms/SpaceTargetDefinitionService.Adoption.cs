using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

public sealed partial class SpaceTargetDefinitionService
{
    // 先过普通目录读门，再定位操作或 Canonical。当前读权和历史业务版本分别核对。
    internal sealed record AdoptionReader(string WarehouseCode,
        Func<EngineeringSourceRefV1, CancellationToken, Task<SpaceTargetDefinitionV1>> Definition,
        Func<SpaceTargetPrecheckV1, CancellationToken, Task<bool>> Current,
        Func<Guid[], CancellationToken, Task> Locations);

    internal async Task<AdoptionReader> OpenAdoptionReader(OperationsAccessV1 access, Guid warehouse, CancellationToken ct)
    {
        // 只读复查走原前检的共享锁。只有正式写事务才能请求采用专用的层级写保护。
        var scope = await ReadScope(access, warehouse, ct, forAdoption: access.HoldsWriteFence);
        return new(scope.Warehouse.WarehouseCd,
            (reference, t) => ExactDefinition(access, scope, reference, t),
            (cut, t) => IsCurrent(access, scope, cut, t),
            async (ids, t) =>
            {
                var rows = await scope.Locations.MasterLocations(t, includeInitialization: true);
                if (await rows.CountAsync(l => l.WarehouseCd == scope.Warehouse.WarehouseCd && ids.Contains(l.Id), t) != ids.Length)
                    throw Hidden();
            });
    }
}
