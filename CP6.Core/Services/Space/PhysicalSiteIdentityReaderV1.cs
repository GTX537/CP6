using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Space;

// Read-only witness of the original physical Space Site. No second Site or legal-entity master.
internal static class PhysicalSiteIdentityReaderV1
{
    private const string ShareLock = "LOCK TABLE public.\"Space_Site\",cp6_physical_site_identity_v1.heads,cp6_physical_site_identity_v1.versions IN SHARE MODE";

    internal static async Task<EngineeringSiteChoiceV1> ReadOwnedAsync(CP6Context db, OperationsAccessV1 access, Guid id, CancellationToken ct,
        long? revision = null, bool forWmsTargetAdoption = false, EngineeringSourceCutV1? cut = null)
    {
        access.RequirePhysicalSiteSourceAccess(db);
        if (forWmsTargetAdoption) await HoldForWmsTargetAdoption(db, ct);
        else await EngineeringBaselineSourceFenceV1.Lock(db, "site", ShareLock, ct);
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT count(*)=2 AS "Value" FROM pg_catalog.pg_trigger WHERE tgrelid='public."Space_Site"'::regclass
            AND tgname IN ('physical_site_identity_capture','physical_site_identity_no_truncate')
            AND tgenabled IN ('O','A') AND NOT tgisinternal
            """).SingleAsync(ct)) throw Error("PHYSICAL_SITE_SOURCE_UNAVAILABLE", 503);
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT v.revision AS "Revision",v.source_json AS "Json",v.source_digest AS "Digest"
            FROM cp6_physical_site_identity_v1.heads h JOIN cp6_physical_site_identity_v1.versions v USING(tenant_id,site_id,revision)
            JOIN public."Space_Site" s ON s."TenantId"=h.tenant_id AND s."Id"=h.site_id
            WHERE h.tenant_id={db.CurrentTenantId} AND h.site_id={id} AND v.source_present
              AND v.source_json=cp6_physical_site_identity_v1.payload(to_jsonb(s))
            """).SingleOrDefaultAsync(ct) ?? throw Error("PHYSICAL_SITE_UNAVAILABLE");
        var latest = cut is null ? row.Revision : await cut.Latest(EngineeringVersionSourceV1.Site, id, ct);
        if (latest is not long current || cut is not null && revision > current) throw Error("PHYSICAL_SITE_UNAVAILABLE", 404);
        var selected = revision ?? current;
        if (row.Revision != selected)
            row = await db.Database.SqlQuery<Row>($"""
                SELECT revision AS "Revision",source_json AS "Json",source_digest AS "Digest"
                FROM cp6_physical_site_identity_v1.versions
                WHERE tenant_id={db.CurrentTenantId} AND site_id={id} AND revision={selected} AND source_present
                """).SingleOrDefaultAsync(ct) ?? throw Error("PHYSICAL_SITE_UNAVAILABLE",404);
        if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(row.Json))).ToLowerInvariant() != row.Digest)
            throw Error("PHYSICAL_SITE_SOURCE_UNAVAILABLE", 503);
        using var document = JsonDocument.Parse(row.Json); var value = document.RootElement;
        if (value.GetProperty("siteId").GetGuid() != id || value.GetProperty("tenantId").GetGuid() != db.CurrentTenantId)
            throw Error("PHYSICAL_SITE_SOURCE_UNAVAILABLE", 503);
        return new(new(SiteOwner, id, row.Revision.ToString(CultureInfo.InvariantCulture), row.Digest),
            value.GetProperty("siteCode").GetString()!, value.GetProperty("siteName").GetString()!,
            value.GetProperty("enabled").GetBoolean() && !value.GetProperty("isDeleted").GetBoolean());
    }

    private static async Task HoldForWmsTargetAdoption(CP6Context db, CancellationToken ct)
    {
        // 锁覆盖三张原件表。只登记已取得的表锁，保存点回滚同时撤销锁与登记。
        var held = await db.Database.SqlQueryRaw<bool>("""
            SELECT coalesce(pg_catalog.current_setting('cp6.wms_space_target_v1_site_share', true), '') = 'held' AS "Value"
            """).SingleAsync(ct);
        if (held) return;
        await db.Database.ExecuteSqlRawAsync(ShareLock, ct);
        await db.Database.ExecuteSqlRawAsync("""
            SELECT pg_catalog.set_config('cp6.wms_space_target_v1_site_share', 'held', true)
            """, ct);
    }

    private sealed class Row
    {
        public long Revision { get; init; }
        public string Json { get; init; } = "";
        public string Digest { get; init; } = "";
    }
}
