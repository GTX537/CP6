using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

public sealed partial class SpaceSourceIdentityService
{
    internal static long PublicationRevision(string? raw) => Positive(raw) ?? throw Invalid();

    private sealed record PublicationHead(Guid Source, long Sequence, Guid Operation, long? Revision,
        string? NativeVersion, bool Committed);

    // 与 ReadCommittedAsync 共用 Originals、解码和披露门。先定位每个 S 的实际头，再按准确操作取原字节。
    // 最新头不能从“合法修订”子集里选，否则非法观察、未提交的后继或缺日志会使旧头重新生效。
    internal async Task<Dictionary<Guid, PublicationOriginal>> PublicationHeadsAsync(OperationsAccessV1 access,
        Guid site, IReadOnlyDictionary<Guid, long> expected, CancellationToken ct,
        IReadOnlyDictionary<Guid, SpaceSourceMappingV1>? visibleMappings = null)
    {
        access.RequirePhysicalSiteSourceAccess(db);
        if (expected.Count == 0) return [];
        var ids = expected.Keys.ToArray();
        var heads = await db.Database.SqlQuery<PublicationHead>($"""
            SELECT DISTINCT ON (source_id) source_id AS "Source", observation_no AS "Sequence",
                operation_id AS "Operation", source_revision AS "Revision", native_version AS "NativeVersion",
                recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Committed"
            FROM cp6_space_source_v1.observations
            WHERE tenant_id={Tenant} AND site_id={site} AND source_id=ANY({ids})
            ORDER BY source_id, observation_no DESC
            """).ToDictionaryAsync(x => x.Source, ct);
        var operations = heads.Values.Where(x => x.Committed && x.Revision == expected[x.Source])
            .Select(x => x.Operation).ToArray();
        var originals = await Originals(site).Where(x => operations.Contains(x.Operation)).ToArrayAsync(ct);
        var result = new Dictionary<Guid, PublicationOriginal>();
        foreach (var row in originals)
        {
            if (!heads.TryGetValue(row.Source, out var head) || head.Sequence != row.Sequence ||
                head.Operation != row.Operation || row.Revision != expected[row.Source]) continue;
            var item = Decode(row.Body, site, row.Source);
            if (item.Mapping != null && (visibleMappings == null ||
                !visibleMappings.TryGetValue(row.Source, out var visible) || visible != item.Mapping))
                await DiscloseAsync(access, item, ct, preview: true);
            if (PublicationRevision(item.SourceLocationRevision) != row.Revision ||
                item.NativeVersion != head.NativeVersion || item.InvalidNative != null) throw Invalid();
            _ = PublicationRevision(item.NativeVersion);
            result.Add(row.Source, new(row.Operation, row.Sequence, item, row.Body));
        }
        return result;
    }

    internal async Task<PublicationSource[]> PublicationSourcesAsync(OperationsAccessV1 access,
        PublicationDesign design, SpaceTargetPrecheckV1? visibleCut, CancellationToken ct)
    {
        access.RequirePhysicalSiteSourceAccess(db);
        if (design.TenantId != Tenant) throw Hidden();
        var site = design.SiteId;
        var reference = await SiteAsync(access, site, ct);
        var ids = design.Locations.Select(x => x.LogicalId).Distinct().ToArray();
        var rows = await Rows(db, Tenant, site, null, ids).ToArrayAsync(ct);
        var latest = await LatestAsync(site, ids, ct);
        var selected = new Dictionary<Guid, long>();
        foreach (var (id, item) in latest)
        {
            if (Positive(item.SourceLocationRevision) is not { } revision || Positive(item.NativeVersion) == null)
            {
                await DiscloseAsync(access, item, ct, preview: true);
                throw Invalid();
            }
            selected[id] = revision;
        }
        // 只有完整读门已核本次准确截点时，才复用这批已经披露的正式映射。
        var mappings = visibleCut?.Members.Where(m => m.MappingDecision != null)
            .GroupBy(m => m.SourceLocationId).Where(g => g.Count() == 1).Select(g => g.Single())
            .ToDictionary(m => m.SourceLocationId, m => new SpaceSourceMappingV1(visibleCut.WarehouseId,
                visibleCut.TargetId, m.SourceLocationId, m.BinId, m.OperationalLocationId, m.Mode, m.MappingDecision!));
        var originals = await PublicationHeadsAsync(access, site, selected, ct, mappings);
        var projections = await DesignRowsAsync(db, Tenant, site, design.VersionId, null, ids, "{}", ct);
        var current = projections.Where(x => x.Version == design.VersionId).ToLookup(x => x.Id);
        var parents = projections.Where(x => x.Version == design.BasedOnVersionId).ToLookup(x => x.Id);
        var locations = design.Locations.ToLookup(x => x.LogicalId);
        var result = new List<PublicationSource>();
        foreach (var row in rows)
        {
            var physical = Project(row, reference);
            var id = physical.SourceLocationId;
            originals.TryGetValue(id, out var original);
            var item = original?.Item;
            // 物理行未变不能证明设计内容仍匹配。历史修订号可供诊断，只有绑定成功才标为当前。
            var state = item == null ? "UNKNOWN" : "STALE";
            VersionItemBinding? binding = null;
            if (original != null && locations[id].Count() == 1 && current[id].Count() <= 1 && parents[id].Count() <= 1 &&
                MatchesDesign(design, locations[id].Single(), current[id].SingleOrDefault(), parents[id].SingleOrDefault(),
                    physical, original.Item))
            {
                binding = new(design.VersionId, design.ContentRevision, id, original, physical.NativeEtag, physical.PublishVersion);
                state = "CURRENT";
            }
            result.Add(new(id, physical.PublishVersion, item?.SourceLocationRevision, state, Digest(Encode(physical)),
                original == null ? null : Digest(Encode(original))) { Binding = binding });
        }
        return result.ToArray();
    }

    private static bool MatchesDesign(PublicationDesign design, PublicationLocation location, DesignRow? row,
        DesignRow? parent, SpaceSourceItemV1 physical, SpaceSourceItemV1 item)
    {
        var omitted = location.AfterHash == null;
        var selected = omitted ? parent : row;
        if (selected == null || selected.Code != item.LocationCode || selected.FloorCode != item.FloorCode ||
            item.Site != physical.Site || item.FloorId != location.FloorId || item.FloorId != physical.FloorId ||
            item.PublishVersion != physical.PublishVersion || string.IsNullOrWhiteSpace(item.NativeLocator)) return false;

        if (item.NativeLocator.StartsWith("SPACE/design/", StringComparison.Ordinal))
        {
            // 设计写者以本版内容或准确父版内容签发逐位置修订。旧物理发布号仍来自位置原件。
            var parts = item.NativeLocator.Split('/');
            if (parts.Length != 4 || !Guid.TryParse(parts[2], out var version) ||
                !Guid.TryParse(parts[3], out var id) || id != location.LogicalId) return false;
            var inherited = design.BasedOnVersionId == version && version == design.CurrentVersionId &&
                parent?.Payload == selected.Payload;
            return ((!omitted && version == design.VersionId && PublicationRevision(item.NativeVersion) <= design.ContentRevision)
                    || inherited) && item.ItemDigest == selected.ItemDigest &&
                item.NativeEtag == Convert.ToBase64String(Convert.FromHexString(selected.ItemDigest));
        }
        // 旧物理原件只有实际物化且未改的父版克隆才可沿用。按码、按版本号猜测均不足以绑定。
        return SameNative(physical, item) && parent is { Materialized: true } && parent.Payload == selected.Payload;
    }
}
