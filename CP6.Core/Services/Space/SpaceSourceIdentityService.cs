using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Space;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

// 只在 SPACE 内部交接已经核实的源原件。浏览器、SiteDto 和 WMS 发布号均不能提供这个输入。
internal sealed record SpaceNativeOriginalV1(Guid OperationId, Guid TenantId, Guid SiteId, Guid SourceLocationId,
    Guid FloorId, string NativeEtag, string ItemDigest, string NativeLocator, string? NativeVersion,
    string? Revision, string? PreviousRevision, string? PreviousDigest, EngineeringSourceRefV1? Decision);

public sealed record SpaceSourceMappingV1(Guid WarehouseId, Guid TargetId, Guid SourceLocationId, Guid BinId,
    Guid OperationalLocationId, string Mode, EngineeringSourceRefV1 Decision);

public sealed record SpaceSourceItemV1(Guid TenantId, EngineeringSourceRefV1 Site, Guid FloorId, string FloorCode,
    Guid SourceLocationId, string? LocationCode, int CodeOrigin, int Status, string NativeEtag, string PublishVersion,
    string ItemDigest, string? NativeLocator = null, string? NativeVersion = null, string? InvalidNative = null,
    string? SourceLocationRevision = null, string? PreviousRevision = null, string? PreviousDigest = null,
    SpaceSourceMappingV1? Mapping = null, string MappingState = "MAPPING_UNPROVEN")
{
    // 旧站点与 WP10-49 的决定都不证明法人或实际采纳。目录不签发发布资格。
    public string LegalEntityState => "UNPROVEN";
    public bool PublicationEligible => false;
}

public sealed record SpaceSourceDirectoryV1(Guid SiteId, string SiteCode, string? WarehouseCd, string WarehouseOrigin,
    string LegacyWarehouseCode, int Page, bool HasMore, SpaceSourceItemV1[] Items);

public sealed partial class SpaceSourceIdentityService(
    CP6Context db, OperationsOwnerV1 owner, SpaceTargetDefinitionService targets)
{
    private const int PageSize = 20;
    private const string Owner = "Main.Space.SourceIdentity.v1";
    private const string Contract = "SPACE-SOURCE-IDENTITY/1";
    private Guid Tenant => db.CurrentTenantId;
    private static OrderPriceCorrectionException Hidden() => new("SPACE_SOURCE_NOT_FOUND", 404);
    private static OrderPriceCorrectionException Conflict() => new("SPACE_SOURCE_PREDECESSOR_CONFLICT", 409);
    private static OrderPriceCorrectionException Invalid() => new("SOURCE_LOCATION_VERSION_INVALID", 422);
    private static long? Positive(string? raw) =>
        long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
        && n > 0 && n.ToString(CultureInfo.InvariantCulture) == raw ? n : null;

    private async Task<T> Execute<T>(bool fence, Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (!owner.Owns(db)) throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);
        try
        {
            return await owner.ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", fence, body, ct);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404 || e.Message == "PHYSICAL_SITE_UNAVAILABLE")
        {
            throw Hidden();
        }
    }

    private async Task<EngineeringSourceRefV1> SiteAsync(OperationsAccessV1 access, Guid site, CancellationToken ct)
    {
        var current = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, access, site, ct, forWmsTargetAdoption: true);
        return current.Reference;
    }

    internal async Task<EngineeringSourceRefV1> HoldSourceAsync(OperationsAccessV1 access, Guid site, CancellationToken ct)
    {
        var reference = await SiteAsync(access, site, ct);
        await HoldNativeAsync(ct);
        return reference;
    }

    // 正式决定复核和源读取共用本连接的实锁，回滚到保存点后重查。
    private Task<bool> NativeHeldAsync(CancellationToken ct) => db.Database.SqlQueryRaw<bool>("""
        SELECT count(DISTINCT relation)=2 AS "Value" FROM pg_catalog.pg_locks
        WHERE pid=pg_backend_pid() AND locktype='relation' AND granted AND mode='ShareLock'
          AND relation IN ('public."Space_Floor"'::regclass,'public."Space_Location"'::regclass)
        """).SingleAsync(ct);

    private async Task HoldNativeAsync(CancellationToken ct)
    {
        if (!await NativeHeldAsync(ct))
            await db.Database.ExecuteSqlRawAsync("""
                LOCK TABLE public."Space_Floor", public."Space_Location" IN SHARE MODE
                """, ct);
    }

    private async Task CompleteEvidenceLocksAsync(CancellationToken ct)
    {
        if (!await NativeHeldAsync(ct)) return; // 先复核决定时仍由 WP10-49 取得整组锁。
        var held = await db.Database.SqlQueryRaw<string>("""
            SELECT c.relname::text AS "Value" FROM pg_catalog.pg_locks l
            JOIN pg_catalog.pg_class c ON c.oid=l.relation
            WHERE l.pid=pg_backend_pid() AND l.locktype='relation' AND l.granted AND l.mode='ShareLock'
              AND l.relation IN ('public."T_WmsBin"'::regclass,'cp6_location_draft_v1.locations'::regclass,
                  'cp6_location_control_v1.controls'::regclass)
            """).ToArrayAsync(ct);
        if (!held.Contains("T_WmsBin"))
            await db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."T_WmsBin" IN SHARE MODE""", ct);
        if (!held.Contains("locations"))
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE cp6_location_draft_v1.locations IN SHARE MODE", ct);
        if (!held.Contains("controls"))
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE cp6_location_control_v1.controls IN SHARE MODE", ct);

        // 与 WP10-49 HoldEvidence 共用事务局部登记。五把实锁齐备后才登记，保留已固定的采用标记。
        const string stamp = "cp6.wms_space_target_v1_evidence_held";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.set_config({stamp}, {Guid.NewGuid().ToString("N")}, true)
            WHERE coalesce(pg_catalog.current_setting({stamp}, true), '')=''
            """, ct);
    }

    private Task RequireCommittedNative(CancellationToken ct) => RequireCommittedNative(db, ct);

    private static async Task RequireCommittedNative(CP6Context db, CancellationToken ct)
    {
        var clean = await db.Database.SqlQueryRaw<bool>("""
            SELECT current_setting('track_counts')::boolean AND NOT EXISTS (
                SELECT FROM pg_catalog.pg_stat_xact_user_tables s
                WHERE s.relid IN ('public."Space_Site"'::regclass, 'public."Space_Floor"'::regclass,
                    'public."Space_Location"'::regclass, 'cp6_physical_site_identity_v1.heads'::regclass,
                    'cp6_physical_site_identity_v1.versions'::regclass)
                AND (s.n_tup_ins<>0 OR s.n_tup_upd<>0 OR s.n_tup_del<>0 OR EXISTS (
                    SELECT FROM pg_catalog.pg_locks l WHERE l.pid=pg_backend_pid() AND l.relation=s.relid
                        AND l.mode='AccessExclusiveLock' AND l.granted))
            ) AS "Value"
            """).SingleAsync(ct);
        if (!clean) throw new OrderPriceCorrectionException("SPACE_SOURCE_UNCOMMITTED", 409);
    }

    private sealed record Native(Space_Location Location, Space_Floor Floor);
    private IQueryable<Native> Rows(Guid site, Guid? source = null) => Rows(db, Tenant, site, source);

    private static IQueryable<Native> Rows(CP6Context db, Guid tenant, Guid site, Guid? source,
        Guid[]? sources = null, Guid? floor = null) =>
        from l in db.Space_Locations.AsNoTracking()
        join f in db.Space_Floors.AsNoTracking() on l.FloorId equals (Guid?)f.Id
        where l.TenantId == tenant && f.TenantId == tenant && f.SiteId == site && !l.IsDeleted && !f.IsDeleted
              && (source == null || l.Id == source) && (floor == null || f.Id == floor)
              && (sources == null || sources.Contains(l.Id))
        orderby l.Id
        select new Native(l, f);

    private static SpaceSourceItemV1 Project(Native row, EngineeringSourceRefV1 site)
    {
        var l = row.Location;
        var f = row.Floor;
        // 业务内容不包含数据库时间戳、克隆身份或逐位发布号。
        var digest = Digest(Encode(new
        {
            l.TenantId, f.SiteId, l.FloorId, f.FloorCode, floorLevel = f.Level, l.Id, l.RackId, l.LocationCode,
            l.CodeOrigin, l.Col, l.Level, l.Depth, l.AbsX, l.AbsY, l.AbsZ, l.SizeW, l.SizeH, l.SizeD,
            l.LoadLimit, l.Capacity, l.CapacityUom, l.Placed, l.Status
        }));
        return new(l.TenantId, site, f.Id, f.FloorCode, l.Id, l.LocationCode, l.CodeOrigin, l.Status,
            Convert.ToBase64String(l.RowVersion ?? []), l.Version.ToString(CultureInfo.InvariantCulture), digest);
    }

    private static bool SameNative(SpaceSourceItemV1 a, SpaceSourceItemV1 b) =>
        a.Site == b.Site && a.ItemDigest == b.ItemDigest && a.NativeEtag == b.NativeEtag && a.PublishVersion == b.PublishVersion;

    public Task<SpaceSourceDirectoryV1> ListAsync(Guid site, int page = 1, CancellationToken ct = default) =>
        Execute<SpaceSourceDirectoryV1>(false, async (access, t) =>
        {
            var reference = await HoldSourceAsync(access, site, t);
            if (page < 1 || page > int.MaxValue / PageSize) throw new OrderPriceCorrectionException("SPACE_SOURCE_PAGE_INVALID", 400);
            var s = await db.Space_Sites.AsNoTracking().SingleOrDefaultAsync(x => x.Id == site && x.TenantId == Tenant && !x.IsDeleted, t)
                ?? throw Hidden();
            var rows = await Rows(site).Skip((page - 1) * PageSize).Take(PageSize + 1).ToArrayAsync(t);
            var items = rows.Take(PageSize).Select(x => Project(x, reference)).ToArray();
            var saved = await LatestAsync(site, items.Select(x => x.SourceLocationId).ToArray(), t);
            for (var i = 0; i < items.Length; i++)
            {
                if (!saved.TryGetValue(items[i].SourceLocationId, out var record)) continue;
                await DiscloseAsync(access, record, t);
                if (!SameNative(items[i], record))
                {
                    items[i] = items[i] with { MappingState = "STALE" };
                    continue;
                }
                // 普通浏览只展示已登记原件，当前性由精确修订查询复核。
                items[i] = record;
            }
            var fallback = string.IsNullOrEmpty(s.WarehouseCd);
            return new(site, s.SiteCode, s.WarehouseCd, fallback ? "SITE_CODE_FALLBACK" : "WAREHOUSE_CD",
                fallback ? s.SiteCode : s.WarehouseCd!, page, rows.Length > PageSize, items);
        }, ct);

    public Task<SpaceSourceItemV1> RevisionAsync(Guid site, Guid source, string revision, CancellationToken ct = default) =>
        // WP10-49 的当前性复核要求外层写围栏。这里仅读取，不调用采用或初始化。
        Execute(true, async (access, t) =>
        {
            var reference = await SiteAsync(access, site, t);
            var record = await ReadCommittedAsync(access, site, source, Positive(revision) ?? throw Hidden(), t) ?? throw Hidden();
            var stale = record.Mapping != null && await DecisionAsync(access, record.Mapping.Decision, true, t) == null;
            await HoldNativeAsync(t);
            var row = await Rows(site, source).SingleOrDefaultAsync(t);
            if (stale || row == null || !SameNative(Project(row, reference), record))
                return record with { MappingState = "STALE" };
            return record;
        }, ct);

    public Task<SpaceSourceItemV1> OriginalAsync(Guid site, Guid source, Guid operation, CancellationToken ct = default) =>
        Execute(false, async (access, t) =>
        {
            await HoldSourceAsync(access, site, t);
            return await RecoverAsync(access, site, source, operation, t) ?? throw Hidden();
        }, ct);
}
