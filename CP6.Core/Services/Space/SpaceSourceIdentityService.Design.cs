using System.Text;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

public sealed partial class SpaceSourceIdentityService
{
    private sealed class DesignRow
    {
        public Guid Id { get; init; }
        public Guid Version { get; init; }
        public string FloorCode { get; init; } = "";
        public string? Code { get; init; }
        public string Payload { get; init; } = "";
        public bool Materialized { get; init; }
        public string ItemDigest => Digest(Encoding.UTF8.GetBytes(Payload));
    }

    // 只读当前草稿和它实际继承的已发布父版。数据库行号、克隆时间及楼层总修订不参与逐位内容比较。
    private static Task<DesignRow[]> DesignRowsAsync(CP6Context db, DraftEdit edit, CancellationToken ct)
    {
        var ids = edit.Sources.Keys.ToArray();
        return db.Database.SqlQuery<DesignRow>($"""
            SELECT l."LogicalId" AS "Id",v."Id" AS "Version",f."FloorCode" AS "FloorCode",l."LocationCode" AS "Code",
              jsonb_build_array(l."TenantId",m."SiteId",l."FloorLogicalId",f."FloorCode",f."Level",
                l."LogicalId",l."LocationCode",l."CodeOrigin",l."RackLogicalId",l."ColumnNo",l."LevelNo",l."DepthNo",
                l."Width",l."Height",l."Depth",l."MaxLoad",l."LocationType",l."LifecycleState",l."ExternalBindingState",
                r."ZoneLogicalId",r."AisleLogicalId",r."RackCode",r."X",r."Y",r."Z",r."RotationZ",r."Width",
                r."Depth",r."Height",r."LifecycleState",k."BottomZ",k."ClearHeight",k."CellWidth",k."CellDepth",
                k."BeamHeight",k."MaxLoad")::text AS "Payload",
              coalesce(v."Status"=4 AND n."Version"=v."VersionNo" AND n."Status"=1 AND n."Placed"
                AND n."RackId"=l."RackLogicalId" AND n."FloorId"=l."FloorLogicalId" AND n."LocationCode"=l."LocationCode"
                AND n."Col"=l."ColumnNo" AND n."Level"=l."LevelNo" AND n."Depth"=l."DepthNo",false) AS "Materialized"
            FROM public."Space_Model" m JOIN public."Space_ModelVersion" d
              ON d."TenantId"=m."TenantId" AND d."Id"=m."ActiveDraftVersionId" AND d."ModelId"=m."Id"
            JOIN public."Space_ModelVersion" v ON v."ModelId"=m."Id" AND v."TenantId"=m."TenantId"
              AND (v."Id"=d."Id" OR v."Id"=d."BasedOnVersionId" AND v."Id"=m."CurrentPublishedVersionId")
            JOIN public."Space_LocationRevision" l ON l."TenantId"=v."TenantId" AND l."ModelVersionId"=v."Id"
            JOIN public."Space_FloorRevision" f ON f."TenantId"=v."TenantId" AND f."ModelVersionId"=v."Id"
              AND f."LogicalId"=l."FloorLogicalId" AND f."SiteLogicalId"=m."SiteId"
            JOIN public."Space_RackRevision" r ON r."TenantId"=v."TenantId" AND r."ModelVersionId"=v."Id"
              AND r."LogicalId"=l."RackLogicalId" AND r."FloorLogicalId"=f."LogicalId"
            JOIN public."Space_RackLevelRevision" k ON k."TenantId"=v."TenantId" AND k."ModelVersionId"=v."Id"
              AND k."RackLogicalId"=r."LogicalId" AND k."LevelNo"=l."LevelNo"
            JOIN public."Space_Location" n ON n."TenantId"=v."TenantId" AND n."Id"=l."LogicalId"
            WHERE m."TenantId"={edit.TenantId} AND m."SiteId"={edit.SiteId} AND d."Id"={edit.VersionId}
              AND l."LogicalId"=ANY({ids}) AND f."LogicalId"={edit.FloorId} AND NOT l."IsDeleted" AND NOT n."IsDeleted"
              AND NOT r."IsDeleted" AND NOT k."IsDeleted" AND NOT f."IsDeleted" AND NOT v."IsDeleted"
            ORDER BY l."LogicalId",v."Id"
            """).ToArrayAsync(ct);
    }

    internal static async Task SaveDesignEditAsync(CP6Context db, Guid actor, Guid site, Guid version, Guid floor,
        long content, Guid batch, Guid[] ids, Func<CancellationToken, Task> persist, CancellationToken ct)
    {
        if (actor == Guid.Empty || batch == Guid.Empty || db.CurrentTenantId == Guid.Empty) throw Conflict();
        var edit = await CaptureAsync(db, db.CurrentTenantId, site, floor, ids, ct);
        // 没有源观察时，设计命令原件和逐项前后值是唯一证据。不向旧表补行或签发正式修订。
        if (edit == null) { await persist(ct); return; }
        if (edit.VersionId != version || edit.ContentRevision != content || content == long.MaxValue) throw Conflict();
        var native = await PersistedAsync(db, edit, ct);
        var rows = await DesignRowsAsync(db, edit, ct);
        var current = rows.Where(x => x.Version == version).ToDictionary(x => x.Id);
        var parent = rows.Where(x => x.Version != version).ToDictionary(x => x.Id);
        foreach (var original in native)
        {
            var id = original.SourceLocationId;
            if (!current.TryGetValue(id, out var row)) throw Conflict();
            var prior = edit.Sources[id].Item;
            if (prior.NativeLocator?.StartsWith("SPACE/design/", StringComparison.Ordinal) == true)
            {
                if (prior.ItemDigest != row.ItemDigest) throw Conflict();
            }
            else if (!SameNative(original, prior) || !parent.TryGetValue(id, out var published) ||
                !published.Materialized || published.Payload != row.Payload) throw Conflict();
        }

        await persist(ct);
        var saved = await ActiveAsync(db, site, ct);
        if (saved.Version != version || saved.Content != content + 1 || !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM public."Space_ElementCommandBatch"
              WHERE "TenantId"={edit.TenantId} AND "ModelVersionId"={version} AND "FloorLogicalId"={floor}
                AND "Id"={batch} AND "AppliedBy"={actor}
                AND ("ExpectedContentRevision" IS NULL OR "ExpectedContentRevision"={content})) AS "Value"
            """).SingleAsync(ct)) throw Conflict();
        var after = await DesignRowsAsync(db, edit, ct);
        var changes = after.Where(x => x.Version == version).ToArray();
        if (changes.Length != current.Count) throw Conflict();
        foreach (var row in changes)
        {
            if (row.Payload == current[row.Id].Payload) continue;
            var (sequence, prior) = edit.Sources[row.Id];
            // NativeEtag 绑定真实草稿内容。PublishVersion 仍只保留物理原件最后的发布号。
            var item = prior with { FloorCode = row.FloorCode, LocationCode = row.Code, ItemDigest = row.ItemDigest,
                NativeEtag = Convert.ToBase64String(Convert.FromHexString(row.ItemDigest)), Mapping = null,
                MappingState = "MAPPING_UNPROVEN" };
            await AppendSuccessorAsync(db, actor, version, saved.Content, prior, item, sequence, batch, ct);
        }
        if (!after.Select(x => x.Payload).SequenceEqual((await DesignRowsAsync(db, edit, ct)).Select(x => x.Payload)))
            throw Conflict();
    }
}
