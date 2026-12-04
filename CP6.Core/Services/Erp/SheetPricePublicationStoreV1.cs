using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Entity.DTOs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.SheetPriceProfileCatalogV1;

namespace CP6.Core.Services.Erp;

internal sealed class SheetPricePublicationStoreV1(CP6Context db, IDataProtectionProvider protection)
{
    private readonly IDataProtector previews = protection.CreateProtector("Main.Erp.SheetPrice.Preview.v1");
    private Guid Tenant => db.CurrentTenantId;

    internal sealed record Identity(Guid Id, string KeyDigest, byte[] KeyBody)
    {
        internal SheetPriceIdentityKeyV1 Key => Decode<SheetPriceIdentityKeyV1>(KeyBody);
    }

    internal sealed record VersionRow(Guid PriceId, long Number, DateOnly Day, DateOnly From, DateOnly? Until,
        string ContentDigest, byte[] Body)
    {
        internal SheetPriceVersionV1 Version
        {
            get
            {
                var version = Decode<SheetPriceVersionV1>(Body);
                if (version.Reference.PriceId != PriceId || version.Reference.VersionNo != Number.ToString(CultureInfo.InvariantCulture) ||
                    version.Reference.ContentDigest != ContentDigest || SheetPricePublicationV1.VersionDigest(version) != ContentDigest ||
                    version.BusinessRevisionDate != Day || version.Applicability.ValidFrom != From || version.Applicability.ValidTo != Until)
                    throw new OrderPriceCorrectionException("PRICE_VERSION_UNPROVEN", 503);
                return version;
            }
        }
    }

    internal sealed record ControlRow(Guid PriceId, long Revision, string State, DateOnly? Day, long? Selected, byte[] Body)
    {
        internal SheetPriceControlV1 Control => Decode<SheetPriceControlV1>(Body);
    }

    private sealed record PreviewRow(byte[] Body);

    internal async Task RequireWriteCatalog(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null || Tenant == Guid.Empty || !await db.Database.SqlQueryRaw<bool>("""
            SELECT count(*)=6 AS "Value"
            FROM pg_catalog.pg_trigger t JOIN pg_catalog.pg_class c ON c.oid=t.tgrelid
            WHERE c.relnamespace='cp6_sheet_price_v1'::regnamespace
              AND c.relname IN ('previews','identities','versions','controls','consumed_previews','outbox')
              AND t.tgname='sheet_price_immutable' AND t.tgenabled IN ('O','A') AND NOT t.tgisinternal
              AND t.tgfoid='cp6_main_owner_v1.immutable()'::regprocedure AND t.tgtype=58
            """).SingleAsync(ct)) throw new OrderPriceCorrectionException("PRICE_WRITE_CATALOG_UNPROVEN", 503);
    }

    internal Task SavePreview(SheetPricePreviewReadV1 preview, Guid actor, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sheet_price_v1.previews(tenant_id,id,actor_id,expires_at,body)
            VALUES({Tenant},{preview.PreviewId},{actor},{preview.ExpiresAt},{previews.Protect(Encode(preview))})
            """, ct);

    internal async Task<SheetPricePreviewReadV1?> ReadPreview(Guid id, Guid actor, CancellationToken ct)
    {
        var saved = await db.Database.SqlQuery<PreviewRow>($"""
            SELECT body AS "Body" FROM cp6_sheet_price_v1.previews WHERE tenant_id={Tenant} AND id={id} AND actor_id={actor}
            """).SingleOrDefaultAsync(ct);
        return saved is null ? null : Decode<SheetPricePreviewReadV1>(previews.Unprotect(saved.Body));
    }

    internal Task<Guid?> PreviewCommand(Guid id, CancellationToken ct) => db.Database.SqlQuery<Guid?>($"""
        SELECT command_key AS "Value" FROM cp6_sheet_price_v1.consumed_previews WHERE tenant_id={Tenant} AND preview_id={id}
        """).SingleOrDefaultAsync(ct);

    internal Task ConsumePreview(Guid id, Guid command, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO cp6_sheet_price_v1.consumed_previews(tenant_id,preview_id,command_key) VALUES({Tenant},{id},{command})
        """, ct);

    // 命令与价格使用不同命名范围。同一物理锁在每次取得前归并，锁顺序由数据库键决定。
    internal Task Lock(string family, string[] keys, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        SELECT pg_catalog.pg_advisory_xact_lock(locks.id)
        FROM (SELECT DISTINCT pg_catalog.hashtextextended('cp6-sheet-price/v1/' || {Tenant}::text || '/' || {family} || '/' || v,0) id
              FROM pg_catalog.unnest({keys}) AS keys(v) ORDER BY id) locks
        WHERE NOT EXISTS (
            SELECT FROM pg_catalog.pg_locks held WHERE held.pid=pg_catalog.pg_backend_pid()
              AND held.granted AND held.locktype='advisory' AND held.mode='ExclusiveLock' AND held.objsubid=1
              AND held.database=(SELECT oid FROM pg_catalog.pg_database WHERE datname=pg_catalog.current_database())
              AND held.classid::bigint=(locks.id >> 32 & 4294967295) AND held.objid::bigint=(locks.id & 4294967295))
        """, ct);

    internal Task LockLegacy(SheetPriceImportDiv importDiv, CancellationToken ct) => db.Database.ExecuteSqlRawAsync(
        importDiv == SheetPriceImportDiv.Standard
            ? "LOCK TABLE public.\"T_SheetUnitPrice\" IN SHARE MODE"
            : "LOCK TABLE public.\"T_SheetUnitPriceEstimate\" IN SHARE MODE", ct);

    internal Task<Identity[]> Identities(string[] digests, CancellationToken ct) => db.Database.SqlQuery<Identity>($"""
        SELECT id AS "Id",key_digest AS "KeyDigest",key_body AS "KeyBody"
        FROM cp6_sheet_price_v1.identities WHERE tenant_id={Tenant} AND key_digest=ANY({digests})
        """).ToArrayAsync(ct);

    internal Task<Identity?> FindIdentity(Guid id, CancellationToken ct) => db.Database.SqlQuery<Identity>($"""
        SELECT id AS "Id",key_digest AS "KeyDigest",key_body AS "KeyBody"
        FROM cp6_sheet_price_v1.identities WHERE tenant_id={Tenant} AND id={id}
        """).SingleOrDefaultAsync(ct);

    internal Task<Identity[]> List(SheetPriceQueryRequestV1 query, CancellationToken ct) => db.Database.SqlQuery<Identity>($"""
        SELECT id AS "Id",key_digest AS "KeyDigest",key_body AS "KeyBody"
        FROM cp6_sheet_price_v1.identities WHERE tenant_id={Tenant} AND legal_entity={query.LegalEntityKey}
          AND base_cd={query.BaseCd} AND import_div={(int)query.ImportDiv}
          AND ({query.CustomerBpId}::uuid IS NULL OR customer_id={query.CustomerBpId})
          AND ({query.CustomerCd}::text IS NULL OR customer_cd={query.CustomerCd})
        """).ToArrayAsync(ct);

    internal Task AddIdentity(Guid id, string digest, SheetPriceIdentityKeyV1 key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sheet_price_v1.identities(tenant_id,id,legal_entity,base_cd,import_div,customer_id,customer_cd,key_digest,key_body)
            VALUES({Tenant},{id},{key.Composition.Scope.LegalEntityKey},{key.Composition.Scope.BaseCd},
                {(int)key.Composition.Scope.ImportDiv},{key.CustomerBpId},{key.Composition.CustomerCd},{digest},{Encode(key)})
            """, ct);

    internal Task<VersionRow[]> Versions(Guid[] ids, CancellationToken ct) => db.Database.SqlQuery<VersionRow>($"""
        SELECT price_id AS "PriceId",version_no AS "Number",business_date AS "Day",valid_from AS "From",valid_to AS "Until",
               content_digest AS "ContentDigest",body AS "Body"
        FROM cp6_sheet_price_v1.versions WHERE tenant_id={Tenant} AND price_id=ANY({ids})
        """).ToArrayAsync(ct);

    internal Task<VersionRow?> ReadVersion(Guid id, long version, CancellationToken ct) => db.Database.SqlQuery<VersionRow>($"""
        SELECT price_id AS "PriceId",version_no AS "Number",business_date AS "Day",valid_from AS "From",valid_to AS "Until",
               content_digest AS "ContentDigest",body AS "Body"
        FROM cp6_sheet_price_v1.versions WHERE tenant_id={Tenant} AND price_id={id} AND version_no={version}
        """).SingleOrDefaultAsync(ct);

    internal Task AddVersion(SheetPriceVersionV1 version, long number, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sheet_price_v1.versions(tenant_id,price_id,version_no,business_date,valid_from,valid_to,amount,content_digest,body)
            VALUES({Tenant},{version.Reference.PriceId},{number},{version.BusinessRevisionDate},{version.Applicability.ValidFrom},
                {version.Applicability.ValidTo},{decimal.Parse(version.UnitPrice, CultureInfo.InvariantCulture)},
                {version.Reference.ContentDigest},{Encode(version)})
            """, ct);

    internal Task<ControlRow[]> Controls(Guid[] ids, CancellationToken ct) => db.Database.SqlQuery<ControlRow>($"""
        SELECT price_id AS "PriceId",revision AS "Revision",state AS "State",business_date AS "Day",selected_version AS "Selected",body AS "Body"
        FROM cp6_sheet_price_v1.controls WHERE tenant_id={Tenant} AND price_id=ANY({ids})
        """).ToArrayAsync(ct);

    internal async Task AddControl(SheetPriceControlV1 control, long revision, long? selected, SheetPriceVersionRefV1[] sources,
        CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sheet_price_v1.controls(tenant_id,price_id,revision,state,business_date,selected_version,body)
            VALUES({Tenant},{control.PriceId},{revision},{control.State},{control.BusinessRevisionDate},{selected},{Encode(control)})
            """, ct);
        const string owner = "Main.Erp.SheetPrice.v1";
        var controlDigest = SheetPricePreflightV1.Hash("ERPPRICE_CONTROL", control);
        foreach (var source in sources.Distinct())
        {
            var eventId = Guid.NewGuid();
            var body = Encode(new { eventId, source = new { owner, id = source.PriceId, version = source.VersionNo,
                digest = source.ContentDigest, purpose = "RATE" }, controlVersion = control.ControlRevision,
                kind = control.State == "RETIRED" ? "REVOKED" : "CHANGED", affectedBindingIds = Array.Empty<Guid>(),
                evidence = new { owner, id = eventId, digest = controlDigest }, occurredAt = control.RecordedAt });
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_sheet_price_v1.outbox(tenant_id,event_id,price_id,control_revision,version_no,body,body_digest)
                VALUES({Tenant},{eventId},{control.PriceId},{revision},{long.Parse(source.VersionNo, CultureInfo.InvariantCulture)},
                    {body},{MainOwnerOperationJournalV1.Digest(body)})
                """, ct);
        }
    }

    internal static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Wire);

    internal static T Decode<T>(byte[] body) => JsonSerializer.Deserialize<T>(body, Wire)
        ?? throw new InvalidOperationException("PRICE_ORIGINAL_INVALID");
}
