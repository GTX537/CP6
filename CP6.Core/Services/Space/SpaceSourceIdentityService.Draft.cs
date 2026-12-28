using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

public sealed partial class SpaceSourceIdentityService
{
    // 与目标定义写者共享同一租户锁。必须先于原生表锁取得，保存点回滚时登记随之撤销。
    internal static Task HoldTargetAsync(CP6Context db, CancellationToken ct) =>
        new SpaceTargetDefinitionStoreV1(db).Hold(ct);

    internal static async Task HoldDesignReferencesAsync(CP6Context db, bool coding, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null) throw Conflict();
        await HoldTargetAsync(db, ct);
        if (coding)
            await db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."Space_CodeRule" IN SHARE MODE""", ct);
        // 来源登记先取得原生位置的共享锁。与它互斥，无需在只允许追加的原件表上取得写权限。
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE public."Space_Site",public."Space_Floor",public."Space_Zone",public."Space_Aisle",
                public."Space_Rack" IN SHARE MODE;
            LOCK TABLE public."Space_Location" IN SHARE ROW EXCLUSIVE MODE;
            LOCK TABLE public."T_WmsBin" IN SHARE MODE
            """, ct);
    }

    // 改码保留历史码和仓库锚保护。停用、改挂及删除则核正式定义和登记，发布状态由旧入口按操作判定。
    internal static async Task RequireUnreferencedAsync(CP6Context db, Guid[] ids, bool removing, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || ids.Length == 0) return;
        var tenant = db.CurrentTenantId;
        if (db.Database.CurrentTransaction == null) throw Conflict();
        if (!removing)
            await db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."T_WmsBin" IN SHARE MODE""", ct);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM public."Space_Location" WHERE NOT {removing} AND "TenantId"={tenant} AND "Id"=ANY({ids})
                  AND ("Version">0 OR "Status"<>0 OR "CodeOrigin"<>1)
                UNION ALL SELECT FROM public."T_WmsBin" WHERE NOT {removing} AND "TenantId"={tenant} AND "Id"=ANY({ids})
                UNION ALL SELECT FROM cp6_wms_space_target_v1.definitions
                  WHERE tenant_id={tenant} AND member_ids && {ids}
                UNION ALL SELECT FROM cp6_space_source_v1.observations
                  WHERE {removing} AND tenant_id={tenant} AND source_id=ANY({ids})
            ) AS "Value"
            """).SingleAsync(ct))
            throw new OrderPriceCorrectionException("SPACE_LOCATION_REFERENCED", 409);
    }

    // 只由已授权的编辑父事务使用。旧表写者在读取前持有位置写锁，观察登记持有与之互斥的共享锁。
    internal sealed record DraftEdit(Guid TenantId, Guid SiteId, Guid FloorId, Guid VersionId, long ContentRevision,
        Guid TransactionId, IReadOnlyDictionary<Guid, (long Sequence, SpaceSourceItemV1 Item)> Sources);

    private sealed class ActiveDraft
    {
        public Guid Version { get; init; }
        public long Content { get; init; }
    }

    private static async Task<ActiveDraft> ActiveAsync(CP6Context db, Guid site, CancellationToken ct)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_space_gate_v1.heads') IS NOT NULL AS "Value"
            """).SingleAsync(ct)) throw Conflict();
        var draft = await db.Database.SqlQuery<ActiveDraft>($"""
            SELECT d."Id" AS "Version",d."ContentRevision" AS "Content"
            FROM public."Space_Model" m JOIN public."Space_ModelVersion" d
              ON d."TenantId"=m."TenantId" AND d."ModelId"=m."Id" AND d."Id"=m."ActiveDraftVersionId"
            JOIN cp6_space_gate_v1.heads h ON h.tenant_id=m."TenantId" AND h.version_id=d."Id"
            WHERE m."TenantId"={db.CurrentTenantId} AND m."SiteId"={site} AND NOT m."IsDeleted"
              AND NOT d."IsDeleted" AND d."Status"=0 AND d."Purpose"=0 AND h.binding_id IS NULL
            """).SingleOrDefaultAsync(ct);
        return draft ?? throw Conflict();
    }

    internal static async Task<DraftEdit?> CaptureDraftAsync(CP6Context db, Guid floor, Guid[] ids, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || ids.Length == 0) return null;
        var tenant = db.CurrentTenantId;
        var site = await db.Space_Floors.AsNoTracking().Where(x => x.Id == floor && x.TenantId == tenant)
            .Select(x => x.SiteId).SingleAsync(ct);
        var edit = await CaptureAsync(db, tenant, site, floor, ids, ct);
        if (edit == null) return null;
        var current = await PersistedAsync(db, edit, ct);
        if (current.Any(x => !SameNative(x, edit.Sources[x.SourceLocationId].Item))) throw Conflict();
        return edit;
    }

    private static async Task<DraftEdit?> CaptureAsync(CP6Context db, Guid tenant, Guid site, Guid floor, Guid[] ids,
        CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction ?? throw Conflict();
        var entries = await Observations(db, tenant, site).Where(x => ids.Contains(x.Source))
            .GroupBy(x => x.Source).Select(g => g.OrderByDescending(x => x.Sequence).First()).ToArrayAsync(ct);
        if (entries.Length == 0) return null;
        await RequireCommittedNative(db, ct);
        var draft = await ActiveAsync(db, site, ct);
        var sources = entries.ToDictionary(x => x.Source, x =>
        {
            if (!x.Committed || !x.Revision.HasValue) throw Conflict();
            var prior = Decode(x.Body, tenant, site, x.Source);
            if (prior.FloorId != floor || Positive(prior.SourceLocationRevision) != x.Revision) throw Conflict();
            return (x.Sequence, Item: prior);
        });
        return new DraftEdit(tenant, site, floor, draft.Version, draft.Content, transaction.TransactionId, sources);
    }

    private static async Task<SpaceSourceItemV1[]> PersistedAsync(CP6Context db, DraftEdit edit, CancellationToken ct)
    {
        var site = edit.Sources.Values.First().Item.Site;
        if (edit.TenantId != db.CurrentTenantId || edit.TransactionId != db.Database.CurrentTransaction?.TransactionId
            || edit.Sources.Values.Any(x => x.Item.Site != site) || site.Id != edit.SiteId ||
            site.Owner != Plm.EngineeringProductValuesV1.SiteOwner ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT FROM cp6_physical_site_identity_v1.heads h
                  JOIN cp6_physical_site_identity_v1.versions v USING (tenant_id,site_id,revision)
                  JOIN public."Space_Site" s ON s."TenantId"=h.tenant_id AND s."Id"=h.site_id
                  WHERE h.tenant_id={edit.TenantId} AND h.site_id={edit.SiteId} AND h.revision::text={site.Version}
                    AND v.source_digest={site.Digest} AND v.source_present
                    AND v.source_json=cp6_physical_site_identity_v1.payload(to_jsonb(s))) AS "Value"
                """).SingleAsync(ct)) throw Conflict();
        var ids = edit.Sources.Keys.ToArray();
        var rows = await Rows(db, edit.TenantId, edit.SiteId, null, ids, edit.FloorId).ToArrayAsync(ct);
        if (rows.Length != ids.Length) throw Conflict();
        return rows.Select(x => Project(x, site)).ToArray();
    }

    internal static async Task RecordDraftSuccessorsAsync(CP6Context db, DraftEdit edit, Guid actor, CancellationToken ct)
    {
        var after = await PersistedAsync(db, edit, ct);
        var changed = after.Where(x => edit.Sources[x.SourceLocationId].Item.ItemDigest != x.ItemDigest).ToArray();
        if (changed.Length == 0) return;
        if (actor == Guid.Empty || edit.ContentRevision == long.MaxValue) throw Conflict();
        var nextContent = checked(edit.ContentRevision + 1);
        // 旧路径没有版本参数。限定当前站点的活动草稿，按实际前驱推进，数据库冻结门仍覆盖两套写点。
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_ModelVersion" d SET "ContentRevision"={nextContent},
                "ContentHash"=NULL,"ValidatedHash"=NULL,"RuleSetVersion"=NULL,"WmsCapabilityHash"=NULL
            FROM public."Space_Model" m
            WHERE d."TenantId"={edit.TenantId} AND m."TenantId"=d."TenantId" AND m."Id"=d."ModelId"
              AND m."SiteId"={edit.SiteId} AND m."ActiveDraftVersionId"=d."Id" AND d."Id"={edit.VersionId}
              AND d."Status"=0 AND d."Purpose"=0 AND NOT d."IsDeleted" AND NOT m."IsDeleted"
              AND d."ContentRevision"={edit.ContentRevision}
            """, ct) != 1) throw Conflict();

        foreach (var current in changed)
        {
            var (sequence, prior) = edit.Sources[current.SourceLocationId];
            await AppendSuccessorAsync(db, actor, edit.VersionId, nextContent, prior, current, sequence, null, ct);
        }
        var version = await ActiveAsync(db, edit.SiteId, ct);
        if (version.Version != edit.VersionId || version.Content != nextContent ||
            !after.SequenceEqual(await PersistedAsync(db, edit, ct))) throw Conflict();
    }

    private static long RequireAdvanceableRevision(SpaceSourceItemV1 prior, long sequence)
    {
        var previous = Positive(prior.SourceLocationRevision) ?? throw Conflict();
        if (previous == long.MaxValue || sequence == long.MaxValue)
            throw new OrderPriceCorrectionException("SPACE_SOURCE_REVISION_EXHAUSTED", 409);
        return previous;
    }

    private static async Task AppendSuccessorAsync(CP6Context db, Guid actor, Guid version, long content,
        SpaceSourceItemV1 prior, SpaceSourceItemV1 current, long sequence, Guid? batch, CancellationToken ct)
    {
        var previous = RequireAdvanceableRevision(prior, sequence);
        var tenant = db.CurrentTenantId;
        var site = current.Site.Id;
        var id = current.SourceLocationId;
        if (tenant != current.TenantId || tenant != prior.TenantId || current.Site != prior.Site ||
            id != prior.SourceLocationId || current.FloorId != prior.FloorId || current.NativeEtag.Length == 0 ||
            version == Guid.Empty || content <= 0 || current.ItemDigest == prior.ItemDigest) throw Conflict();
        var operation = Guid.NewGuid();
        var input = new SpaceNativeOriginalV1(operation, tenant, site, id, current.FloorId, current.NativeEtag,
            current.ItemDigest, $"SPACE/{(batch == null ? "legacy" : "design")}/{version:D}/{id:D}", content.ToString(CultureInfo.InvariantCulture),
            (previous + 1).ToString(CultureInfo.InvariantCulture), prior.SourceLocationRevision, prior.ItemDigest, null);
        var revision = Validate(input, prior);
        var record = current with
        {
            NativeLocator = input.NativeLocator, NativeVersion = input.NativeVersion, SourceLocationRevision = input.Revision,
            PreviousRevision = input.PreviousRevision, PreviousDigest = input.PreviousDigest
        };
        await new MainOwnerOperationJournalV1(db).Store(Owner, Contract, operation, actor, Encode(input), record,
            [site, id], new { site, id, version, content, batch, input.PreviousRevision, input.PreviousDigest,
                input.Revision, input.ItemDigest, prior.Mapping }, ct);
        // 与观察共用主键和序列。前驱必须仍为本事务开始前已提交的最后一项。
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_source_v1.observations
              (tenant_id,site_id,source_id,observation_no,operation_id,native_version,source_revision)
            SELECT {tenant},{site},{id},{checked(sequence + 1)},{operation},{input.NativeVersion},{revision}
            FROM cp6_space_source_v1.observations p
            JOIN cp6_main_owner_v1.operations o ON o.tenant_id=p.tenant_id AND o.operation_id=p.operation_id
              AND o.owner={Owner} AND o.contract={Contract} AND o.state='COMMITTED'
              AND o.object_ids=ARRAY[p.site_id,p.source_id] AND o.result_bytes={Encode(prior)}
            WHERE p.tenant_id={tenant} AND p.site_id={site} AND p.source_id={id} AND p.observation_no={sequence}
              AND p.source_revision={previous} AND p.recorded_xact<>pg_current_xact_id()
            ON CONFLICT (tenant_id,site_id,source_id,observation_no) DO NOTHING
            """, ct) != 1) throw Conflict();
    }
}
