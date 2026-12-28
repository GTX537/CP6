using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionStoreV1;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;

namespace CP6.Core.Services.ErpIntegration;

public sealed partial class CommercialIntakeService : ICommercialIntakeV1, IIntegrationOpsSourceV1
{
    private readonly CommercialProtectionStoreV1 store;
    private readonly ICommercialIntakeAuthorityV1? authority;
    private readonly CommercialProtectionOwnerV1? execution;
    private ICommercialIntakeAuthorityV1 Authority => authority ?? throw Failure("AUTHORITY_FENCE_UNAVAILABLE");
    private CommercialProtectionOwnerV1 Execution => execution ?? throw Failure("AUTHORITY_FENCE_UNAVAILABLE");

    public CommercialIntakeService(IDbContextFactory<ErpIntegrationContext> database, IDataProtectionProvider protection,
        ICommercialIntakeAuthorityV1? authority = null, TimeProvider? clock = null)
    {
        store = new(database, protection, clock);
        this.authority = authority;
        if (authority != null) execution = new(database, protection, authority, authority, clock);
    }

    private static string Version(long n) => n.ToString(CultureInfo.InvariantCulture);
    private static DateTimeOffset Minimum(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
    private sealed record Access(IcRegistrationV1 Scope, string Stamp, string[] Visible, bool CanDecide);

    // 当前权限与业务共享连接、原生事务和 IAM 写者共同门。法人登记进一步收窄本租户范围。
    private async Task<Access> HoldAsync(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenant, string action,
        CancellationToken ct, Guid? actor = null, EngineeringIntakeCallerV1? service = null, bool iamHeld = false)
    {
        if (tenant == Guid.Empty || (actor == null) == (service == null)) throw Failure("FORBIDDEN");
        await using var core = await SharedCore(db, tx, tenant, ct);
        // 获取锁本身会递增根修订，跨请求只绑定有效权限和登记代次。
        if (!iamHeld) await AuthenticationCompletionGateV1.AcquireAsync(core, ct);
        if (!await core.Database.SqlQueryRaw<bool>("SELECT cp6_scope_authorization_v1.writers_ready() AS \"Value\"").SingleAsync(ct))
            throw Failure("AUTHORITY_FENCE_UNAVAILABLE");
        var now = await store.NowAsync(db, tx, ct);
        var valid = await core.Sys_Tenants.IgnoreQueryFilters().Where(t => t.Id == tenant && t.Enable)
            .Select(t => new { t.ExpireDate }).SingleOrDefaultAsync(ct);
        if (valid is null || valid.ExpireDate <= now.UtcDateTime) throw Failure("FORBIDDEN");
        var until = valid.ExpireDate is { } expiry ? new DateTimeOffset(DateTime.SpecifyKind(expiry, DateTimeKind.Utc)) : DateTimeOffset.MaxValue;
        if (service != null)
        {
            if (service.TenantId != tenant || service.ExpiresAt <= now) throw Failure("FORBIDDEN");
            await using var credential = Command(db, tx, """
                SELECT "ExpiresAtUtc" FROM crm_identity."ServiceToken"
                 WHERE "TenantId"=@t AND "Issuer"=@issuer AND "ClientId"=@client AND "Jti"=@token
                   AND "RevokedAtUtc" IS NULL AND "ExpiresAtUtc">clock_timestamp() FOR SHARE
                """, ("t", tenant), ("issuer", service.Issuer), ("client", service.ClientId), ("token", service.TokenId.ToString("D")));
            if (await credential.ExecuteScalarAsync(ct) is not DateTime expires) throw Failure("FORBIDDEN");
            until = Minimum(until, Minimum(service.ExpiresAt, new DateTimeOffset(expires)));
        }
        var scope = await Authority.HoldAsync(db, tx, tenant, actor, service, action, ct);
        scope = scope with { ValidUntil = Minimum(until, scope.ValidUntil) };
        if (scope.ValidUntil <= now || scope.LegalEntities.Length == 0 || string.IsNullOrWhiteSpace(scope.Generation))
            throw Failure("FORBIDDEN");
        var visible = scope.VisibleSections;
        var canDecide = false;
        string? policy = null;
        if (actor is { } user)
        {
            const string resource = "commercial-intake";
            if (user == Guid.Empty || !await core.Sys_Users.AsNoTracking().AnyAsync(u => u.TenantId == tenant &&
                u.Id == user && u.Enable && (u.LockedUntil == null || u.LockedUntil <= now.UtcDateTime), ct)) throw Failure("FORBIDDEN");
            var current = await PostgreSqlPermissionReader.ReadAsync(core, user, ct);
            var actions = await (from a in core.Sys_MenuActions.AsNoTracking()
                                 join menu in core.Sys_Menus.AsNoTracking() on a.MenuId equals menu.MenuId
                                 where a.TenantId == tenant && menu.Enable && menu.MenuKey == resource
                                 select a.ActionCode).ToArrayAsync(ct);
            bool Can(string key) => actions.Contains(key, StringComparer.Ordinal) && current.ActionKeys.Contains(resource + ":" + key);
            canDecide = Can("decide") && Can("query") && Can("result");
            if (!Can(action) || action == "decide" && !canDecide || current.DataScopes.GetValueOrDefault(resource) != 5)
                throw Failure("FORBIDDEN");
            policy = AuditEvidenceV1.PermissionDecisionVersion(tenant, current);
            var fields = current.FieldPerms.GetValueOrDefault(resource);
            visible = visible.Where(section => fields == null || fields.All(f =>
                !(f.Key.Equals(section, StringComparison.OrdinalIgnoreCase) || f.Key.StartsWith(section + ".", StringComparison.OrdinalIgnoreCase))
                || f.Value is 1 or 2)).ToArray();
        }
        var stamp = Digest("IC-SCOPE-1", new
        {
            tenant,
            actor,
            service?.ClientId,
            service?.Issuer,
            policy,
            scope.Generation,
            scope.WriterPolicy,
            scope.HandoffPermissionIssuers,
            scope.DirectoryComplete,
            scope.LegalEntities,
            scope.FieldVersion,
            visible
        });
        return new(scope, stamp, visible, canDecide);
    }

    private Task<T> AsUser<T>(IcOperatorV1 user, string action,
        Func<NpgsqlConnection, NpgsqlTransaction, Access, Task<T>> run, CancellationToken ct) =>
        store.RunAsync(async (db, tx) =>
        {
            var access = await HoldAsync(db, tx, user.TenantId, action, ct, actor: user.Actor);
            var result = await run(db, tx, access);
            await CheckDeadline(db, tx, access.Scope.ValidUntil, ct);
            return result;
        }, ct);

    private async Task CheckDeadline(NpgsqlConnection db, NpgsqlTransaction tx, DateTimeOffset limit, CancellationToken ct)
    {
        if (await store.NowAsync(db, tx, ct) >= limit) throw Failure("STALE");
    }

    private static Task LockRoot(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenant, Guid h, CancellationToken ct) =>
        LockKeyAsync(db, tx, "ic-handoff", tenant, "CRM_HO/" + h.ToString("D"), ct);

    private static async Task Advance(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenant, CancellationToken ct)
    {
        await using var command = Command(db, tx, """
            INSERT INTO erp_integration.ic_generation_v1 AS g VALUES(@t,2)
            ON CONFLICT(tenant_id) DO UPDATE SET generation=g.generation+1
            """, ("t", tenant));
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<long> Generation(NpgsqlConnection db, NpgsqlTransaction tx, Guid tenant, CancellationToken ct)
    {
        await using var command = Command(db, tx, """
            SELECT generation FROM erp_integration.ic_generation_v1 WHERE tenant_id=@t
            """, ("t", tenant));
        return (long?)await command.ExecuteScalarAsync(ct) ?? 1;
    }

    private sealed record Original(IcTransportV1 Transport, byte[] Body)
    {
        public CommercialOriginalV1 Reopen() => CommercialOriginalV1.Capture(Transport.Route, Transport.BodyHash, Body);
    }

    private static bool MatchesRoute(CommercialRouteV1 route, NpgsqlDataReader row, int index) =>
        route.RouteVersion == row.GetString(index) && route.Producer == row.GetString(index + 1) &&
        route.Contract == row.GetString(index + 2) && route.Epoch == row.GetString(index + 3);

    private sealed record Request(CommercialOriginalV1 Wire, long Generation, long Slot, long Current,
        DateTimeOffset Received, string State, string? SafeCode)
    {
        internal IcRequestLocatorV1 Locator => ((IcHandoffSubjectV1)CommercialProtectionV1.Subject(Wire)).Locator;
    }

    private async Task<Request?> Find(NpgsqlConnection db, NpgsqlTransaction tx, Guid t, Guid h, long v, CancellationToken ct)
    {
        await using var command = Command(db, tx, """
            SELECT i.event_id,i.original_cipher,COALESCE(r.generation,1),s.slot_version,s.current_v,i.received_at,
                   i.candidate_state,i.body_hash,i.legal,COALESCE(i.safe_code,CASE WHEN i.state='WAITING_PREDECESSOR' THEN i.state END),
                   i.route_version,i.producer,i.contract,i.epoch,i.intent_id,i.intent_digest
              FROM erp_integration.ic_inbox_v1 i JOIN erp_integration.ic_slot_v1 s USING(tenant_id,h)
              LEFT JOIN erp_integration.ic_request_v1 r USING(tenant_id,h,v,event_id)
             WHERE i.tenant_id=@t AND i.h=@h AND i.v=@v AND i.bound_digest IS NOT NULL
            """, ("t", t), ("h", h), ("v", v));
        await using var read = await command.ExecuteReaderAsync(ct);
        if (!await read.ReadAsync(ct)) return null;
        var wire = store.Open<Original>(t, "inbox", read.GetGuid(0).ToString("D"), (byte[])read[1]).Reopen();
        if (wire.Route.TenantId != t || wire.Coordinates.Source.HandoffId != h || wire.Coordinates.Ordinal != Version(v) ||
            wire.BodyHash != read.GetString(7) || wire.Route.LegalEntityKey != read.GetString(8) ||
            wire.Coordinates.EventId != read.GetGuid(0).ToString("D") || !MatchesRoute(wire.Route, read, 10) ||
            wire.Coordinates.Source.IntentId != read.GetGuid(14) || wire.Coordinates.Source.IntentDigest != read.GetString(15))
            throw Failure("ORIGINAL_UNPROVEN");
        return new(wire, read.GetInt64(2), read.GetInt64(3), read.GetInt64(4), read.GetDateTime(5), read.GetString(6),
            read.IsDBNull(9) ? null : read.GetString(9));
    }
}
