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
    // 将受保护事务里已计算的改动覆盖到原行。由 PostgreSQL 用真实列类型和同一投影计算逐位内容。
    private static Task<DesignRow[]> DesignRowsAsync(CP6Context db, DraftEdit edit, CancellationToken ct,
        string updates = "{}") => DesignRowsAsync(db, edit.TenantId, edit.SiteId, edit.VersionId, edit.FloorId,
            edit.Sources.Keys.ToArray(), updates, ct);

    // 编辑仍限活动草稿和准确楼层。发布复查按明确设计版读取全部楼层，不套用编辑的活动槽条件。
    private static Task<DesignRow[]> DesignRowsAsync(CP6Context db, Guid tenant, Guid site, Guid version,
        Guid? floor, Guid[] ids, string updates, CancellationToken ct)
    {
        return db.Database.SqlQuery<DesignRow>($"""
            WITH patch AS (SELECT CAST({updates} AS jsonb) AS data),
            changed AS (
              SELECT a.* FROM patch, jsonb_to_recordset(patch.data->'Space_DesignAttribute')
                a("Id" uuid,"ObjectLogicalId" uuid,"Namespace" text,"Key" text,"Value" text,"Unit" text,"IsDeleted" boolean)
            )
            SELECT l."LogicalId" AS "Id",v."Id" AS "Version",f."FloorCode" AS "FloorCode",l."LocationCode" AS "Code",
              (jsonb_build_array(l."TenantId",m."SiteId",l."FloorLogicalId",f."FloorCode",f."Level",
                l."LogicalId",l."LocationCode",l."CodeOrigin",l."RackLogicalId",l."ColumnNo",l."LevelNo",l."DepthNo",
                l."Width",l."Height",l."Depth",l."MaxLoad",l."LocationType",l."LifecycleState",l."ExternalBindingState",
                r."ZoneLogicalId",r."AisleLogicalId",r."RackCode",r."X",r."Y",r."Z",r."RotationZ",r."Width",
                r."Depth",r."Height",r."LifecycleState",k."BottomZ",k."ClearHeight",k."CellWidth",k."CellDepth",
                k."BeamHeight",k."MaxLoad")
                -- 空集合不追加元素，历史无属性位置保留原字节。非空集合不回退到旧摘要。
                || coalesce(attrs.payload, jsonb_build_array()))::text AS "Payload",
              coalesce(v."Status"=4 AND n."Version"=v."VersionNo" AND n."Status"=1 AND n."Placed"
                AND n."RackId"=l."RackLogicalId" AND n."FloorId"=l."FloorLogicalId" AND n."LocationCode"=l."LocationCode"
                AND n."Col"=l."ColumnNo" AND n."Level"=l."LevelNo" AND n."Depth"=l."DepthNo",false) AS "Materialized"
            FROM public."Space_Model" m JOIN public."Space_ModelVersion" d
              ON d."TenantId"=m."TenantId" AND d."ModelId"=m."Id" AND d."Id"={version}
                AND ({floor == null} OR d."Id"=m."ActiveDraftVersionId")
            JOIN public."Space_ModelVersion" v ON v."ModelId"=m."Id" AND v."TenantId"=m."TenantId"
              AND (v."Id"=d."Id" OR v."Id"=d."BasedOnVersionId" AND v."Id"=m."CurrentPublishedVersionId")
            CROSS JOIN patch
            JOIN public."Space_LocationRevision" src ON src."TenantId"=v."TenantId" AND src."ModelVersionId"=v."Id"
              AND src."LogicalId"=ANY({ids})
            CROSS JOIN LATERAL jsonb_populate_record(src,
              coalesce(patch.data->'Space_LocationRevision'->(src."Id"::text), jsonb_build_object())) l
            CROSS JOIN LATERAL (
              SELECT jsonb_agg(jsonb_build_array(a."Namespace",a."Key",a."Value",a."Unit")
                ORDER BY a."Namespace" COLLATE "C",a."Key" COLLATE "C") AS payload
              FROM (
                SELECT s."Namespace",s."Key",s."Value",s."Unit" FROM public."Space_DesignAttribute" s
                WHERE s."TenantId"=v."TenantId" AND s."ModelVersionId"=v."Id" AND s."ObjectType"='Location'
                  AND s."ObjectLogicalId"=l."LogicalId" AND NOT s."IsDeleted"
                  AND NOT EXISTS (SELECT FROM changed c WHERE v."Id"=d."Id" AND c."Id"=s."Id")
                UNION ALL
                SELECT c."Namespace",c."Key",c."Value",c."Unit" FROM changed c
                WHERE v."Id"=d."Id" AND c."ObjectLogicalId"=l."LogicalId" AND NOT c."IsDeleted"
              ) a
            ) attrs
            JOIN public."Space_FloorRevision" fl ON fl."TenantId"=v."TenantId" AND fl."ModelVersionId"=v."Id"
              AND fl."LogicalId"=l."FloorLogicalId" AND fl."SiteLogicalId"=m."SiteId"
              AND ({floor == null} OR fl."LogicalId"={floor})
            CROSS JOIN LATERAL jsonb_populate_record(fl,
              coalesce(patch.data->'Space_FloorRevision'->(fl."Id"::text), jsonb_build_object())) f
            JOIN public."Space_RackRevision" rack ON rack."TenantId"=v."TenantId" AND rack."ModelVersionId"=v."Id"
              AND rack."LogicalId"=l."RackLogicalId" AND rack."FloorLogicalId"=f."LogicalId"
            CROSS JOIN LATERAL jsonb_populate_record(rack,
              coalesce(patch.data->'Space_RackRevision'->(rack."Id"::text), jsonb_build_object())) r
            JOIN public."Space_RackLevelRevision" lvl ON lvl."TenantId"=v."TenantId" AND lvl."ModelVersionId"=v."Id"
              AND lvl."RackLogicalId"=r."LogicalId" AND lvl."LevelNo"=l."LevelNo"
            CROSS JOIN LATERAL jsonb_populate_record(lvl,
              coalesce(patch.data->'Space_RackLevelRevision'->(lvl."Id"::text), jsonb_build_object())) k
            JOIN public."Space_Location" n ON n."TenantId"=v."TenantId" AND n."Id"=l."LogicalId"
            WHERE m."TenantId"={tenant} AND m."SiteId"={site}
              AND NOT l."IsDeleted" AND NOT n."IsDeleted"
              AND NOT r."IsDeleted" AND NOT k."IsDeleted" AND NOT f."IsDeleted" AND NOT v."IsDeleted"
            ORDER BY l."LogicalId",v."Id"
            """).ToArrayAsync(ct);
    }

    internal sealed record DesignEditPlan(DraftEdit Edit, Dictionary<Guid, string> Expected, HashSet<Guid> Changed);

    internal static async Task<DesignEditPlan?> CheckDesignEditAsync(CP6Context db, Guid actor, Guid site,
        Guid version, Guid floor, long content, Guid batch, Guid[] ids, Func<string> updates, CancellationToken ct)
    {
        if (actor == Guid.Empty || batch == Guid.Empty || db.CurrentTenantId == Guid.Empty) throw Conflict();
        var edit = await CaptureAsync(db, db.CurrentTenantId, site, floor, ids, ct);
        // 没有源观察时，设计命令原件和逐项前后值是唯一证据。不向旧表补行或签发正式修订。
        if (edit == null) return null;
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

        var expected = (await DesignRowsAsync(db, edit, ct, updates())).Where(x => x.Version == version)
            .ToDictionary(x => x.Id, x => x.Payload);
        if (expected.Count != current.Count) throw Conflict();
        var changed = new HashSet<Guid>();
        foreach (var (id, row) in current)
        {
            if (!expected.TryGetValue(id, out var payload)) throw Conflict();
            if (row.Payload == payload) continue;
            var (sequence, prior) = edit.Sources[id];
            RequireAdvanceableRevision(prior, sequence);
            changed.Add(id);
        }
        return new(edit, expected, changed);
    }

    internal static async Task SaveDesignEditAsync(CP6Context db, Guid actor, Guid site, Guid version, Guid floor,
        long content, Guid batch, Guid[] ids, Func<string> updates, Func<CancellationToken, Task> persist, CancellationToken ct)
    {
        var plan = await CheckDesignEditAsync(db, actor, site, version, floor, content, batch, ids, updates, ct);
        await persist(ct);
        if (plan == null) return;
        var edit = plan.Edit;
        var saved = await ActiveAsync(db, site, ct);
        if (saved.Version != version || saved.Content != content + 1 || !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM public."Space_ElementCommandBatch"
              WHERE "TenantId"={edit.TenantId} AND "ModelVersionId"={version} AND "FloorLogicalId"={floor}
                AND "Id"={batch} AND "AppliedBy"={actor}
                AND ("ExpectedContentRevision" IS NULL OR "ExpectedContentRevision"={content})) AS "Value"
            """).SingleAsync(ct)) throw Conflict();
        var after = await DesignRowsAsync(db, edit, ct);
        var changes = after.Where(x => x.Version == version).ToArray();
        if (changes.Length != plan.Expected.Count || changes.Any(row =>
            !plan.Expected.TryGetValue(row.Id, out var payload) || payload != row.Payload)) throw Conflict();
        foreach (var row in changes)
        {
            if (!plan.Changed.Contains(row.Id)) continue;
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
