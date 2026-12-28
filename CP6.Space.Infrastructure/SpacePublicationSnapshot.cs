using System.Text.Json;
using CP6.Core.Services.Space;
using CP6.Space.Application;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.Infrastructure;

internal static class SpacePublicationSnapshot
{
    internal static async Task<PublicationDesign> ReadAsync(SpaceContext space, SpaceValidationSnapshot draft,
        SpaceModel model, SpaceModelVersion version, SpaceValidationProfile profile, string hash, string? planHash,
        string kind, IReadOnlyList<SpacePublishPlanItem> changes, CancellationToken ct)
    {
        // 与验证、差异共用同一个事务快照。MaxLoad 未进入旧验证投影，按原列精度单独保留。
        var loads = await space.LocationRevisions.AsNoTracking()
            .Where(x => x.TenantId == draft.TenantId && x.ModelVersionId == draft.ModelVersionId)
            .Select(x => new { x.LogicalId, x.MaxLoad }).ToDictionaryAsync(x => x.LogicalId, x => x.MaxLoad, ct);
        var locations = draft.Locations.ToDictionary(x => x.Revision.LogicalId);
        var floors = draft.Floors.Where(x => Active(x.Revision) && x.SiteLogicalId == draft.SiteId)
            .Select(x => x.Revision.LogicalId).ToHashSet();
        var zones = draft.Zones.Where(x => Active(x.Revision)).ToDictionary(x => x.Revision.LogicalId);
        var aisles = draft.Aisles.Where(x => Active(x.Revision)).ToDictionary(x => x.Revision.LogicalId);
        var racks = draft.Racks.Where(x => Active(x.Revision)).ToDictionary(x => x.Revision.LogicalId);
        var levels = draft.RackLevels.Where(x => Active(x.Revision)).ToLookup(x => (x.RackLogicalId, x.LevelNo));
        var attributes = (draft.DesignAttributes ?? []).Where(x => x.ObjectType == SpaceDesignAttributeObjectTypes.Location)
            .OrderBy(x => x.Namespace, StringComparer.Ordinal).ThenBy(x => x.Key, StringComparer.Ordinal)
            .ToLookup(x => x.ObjectLogicalId);
        var aliases = (draft.LocationBindings ?? []).Select(x => new PublicationAlias(x.LocationLogicalId,
            x.AdapterId, x.WarehouseCode, x.ExternalLocationId, x.BindingMode.ToString()))
            .OrderBy(x => x.LogicalId).ThenBy(x => x.Mode, StringComparer.Ordinal)
            .ThenBy(x => x.ExternalId, StringComparer.Ordinal).ToArray();
        var rows = new List<PublicationLocation>();
        foreach (var change in changes.Where(x => x.ObjectType == SpacePublishObjectTypes.Location))
        {
            var id = change.LogicalId;
            if (!locations.TryGetValue(id, out var location))
            {
                // 旧项仅供检查遗漏。绝不以空路径或 KEEP 构造线操作。
                var floor = change.FloorLogicalId ?? Guid.Empty;
                rows.Add(new(id, floor, change.BeforeCode, change.BeforeHash, null, true, "", "", [floor]));
                continue;
            }
            var dependencies = new List<Guid> { location.FloorLogicalId };
            var complete = floors.Contains(location.FloorLogicalId) && loads.ContainsKey(id);
            SpaceValidationRack? rack = null;
            if (location.RackLogicalId is { } rackId)
            {
                var matchingLevels = levels[(rackId, location.LevelNo)].ToArray();
                if (!racks.TryGetValue(rackId, out rack) || rack.FloorLogicalId != location.FloorLogicalId ||
                    !zones.TryGetValue(rack.ZoneLogicalId, out var zone) || zone.FloorLogicalId != rack.FloorLogicalId ||
                    matchingLevels.Length != 1) complete = false;
                else
                {
                    dependencies.AddRange([rack.ZoneLogicalId, rackId, matchingLevels[0].Revision.LogicalId]);
                    if (rack.AisleLogicalId is { } aisle)
                    {
                        if (!aisles.TryGetValue(aisle, out var lane) || lane.ZoneLogicalId != rack.ZoneLogicalId) complete = false;
                        dependencies.Add(aisle);
                    }
                }
            }
            var path = JsonSerializer.Serialize(new
            {
                draft.SiteId, location.FloorLogicalId, zoneLogicalId = rack?.ZoneLogicalId,
                aisleLogicalId = rack?.AisleLogicalId, location.RackLogicalId,
                location.ColumnNo, location.LevelNo, location.DepthNo
            }, JsonSerializerOptions.Web);
            var values = JsonSerializer.Serialize(new
            {
                location.Width, location.Height, location.Depth, maxLoad = loads.GetValueOrDefault(id),
                location.LocationType, attributes = attributes[id].Select(x => new { x.Namespace, x.Key, x.Value, x.Unit })
            }, JsonSerializerOptions.Web);
            rows.Add(new(id, location.FloorLogicalId, location.LocationCode, change.BeforeHash, change.AfterHash,
                Active(location.Revision), path, values, complete ? dependencies.ToArray() : []));
        }
        return new(draft.TenantId, draft.SiteId, draft.ModelId, draft.ModelVersionId, draft.ContentRevision,
            model.CurrentPublishedVersionId, version.BasedOnVersionId, kind, hash, planHash, SpaceValidationRuleSet.Version,
            profile.AdapterId, profile.CapabilityHash, rows.ToArray(), aliases, SpaceValidationEngine.EncodeContent(draft),
            SpacePublishPlanRuleSet.Version);
    }

    private static bool Active(SpaceValidationRevisionRef revision) => revision.LifecycleState == SpaceLifecycleState.Active;
}
