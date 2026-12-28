using CP6.Core.Services.Erp;
using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Space;
using CP6.WebApi.Localization;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Space;

public partial class SpaceMasterService
{
    // 只有显式停用或带重新发布的改挂可以接手已发布库位。其他入口保留各自的原错误码。
    internal static async Task<List<Guid>> CheckTopologyAsync(CP6Context db, IQueryable<Space_Location> affected,
        string? publishedError, CancellationToken ct)
    {
        var rows = await affected.Select(x => new { x.Id, x.Status }).ToArrayAsync(ct);
        var published = rows.Where(x => x.Status == 1).Select(x => x.Id).ToList();
        if (publishedError != null && published.Count != 0) throw new BizException(publishedError);
        await SpaceSourceIdentityService.RequireUnreferencedAsync(db, rows.Select(x => x.Id).ToArray(), true, ct);
        return published;
    }

    private async Task DeactivateAndDeleteTopologyAsync(Guid id, bool rack, string? user)
    {
        var publisher = _topologyPublisher ?? throw new OrderPriceCorrectionException("SPACE_TOPOLOGY_AUTHORITY_UNAVAILABLE", 503);
        var locks = rack ? DeleteRackLocks : DeleteAisleLocks;
        var selected = await ExecuteTopologyMutationAsync<Guid[]?>("space-floor:edit", locks, async token =>
        {
            var children = (await CheckTopologyAsync(_db, TopologyChildren(id, rack), null, token)).Order().ToArray();
            if (children.Length != 0) return children;
            var exists = rack
                ? await _db.Space_Racks.AnyAsync(x => x.Id == id, token)
                : await _db.Space_Aisles.AnyAsync(x => x.Id == id, token);
            return exists ? children : null;
        }, checkReferences: true);
        if (selected is null) return;

        // These are separate accepted decisions. A later refusal does not undo a successful stop.
        foreach (var location in selected)
        {
            await publisher.DeactivateForTopologyAsync(
                token => TopologyChildren(id, rack).SingleOrDefaultAsync(x => x.Status == 1 && x.Id == location, token), user);
        }

        // A newly published or reattached child is checked by the existing default guard.
        await ExecuteTopologyMutationAsync("space-floor:edit", locks, token => rack
            ? DeleteRackCoreAsync(id, null, null, user, withinParent: true, token)
            : DeleteAisleCoreAsync(id, null, null, user, withinParent: true, token), checkReferences: true);
    }

    private IQueryable<Space_Location> TopologyChildren(Guid id, bool rack)
    {
        var sourceRacks = rack
            ? _db.Space_Racks.Where(r => r.Id == id)
            : _db.Space_Racks.Where(r => r.AisleId == id && _db.Space_Aisles.Any(a => a.Id == id));
        return _db.Space_Locations.Where(x => sourceRacks.Any(r => r.Id == x.RackId));
    }
}
