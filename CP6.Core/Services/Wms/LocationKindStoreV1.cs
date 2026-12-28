using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Wms;

internal sealed class LocationKindStoreV1(CP6Context db)
{
    // 外层 LockGraph 已持有仓与 L 的原生锁。使用 PostgreSQL 实际持锁状态，保存点回滚后自动失效。
    internal async Task Fence(bool write, CancellationToken ct)
    {
        var held = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM pg_catalog.pg_locks WHERE pid=pg_backend_pid() AND granted
              AND relation='cp6_location_kind_v1.heads'::regclass
              AND (mode='ShareRowExclusiveLock' OR (mode='ShareLock' AND NOT {write}))) AS "Value"
            """).SingleAsync(ct);
        if (held) return;
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE cp6_warehouse_draft_v1.warehouses,cp6_location_draft_v1.locations IN SHARE MODE
            """, ct);
        await new LocationHierarchyStoreV1(db).Fence(false, ct);
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE cp6_location_control_v1.controls,cp6_location_control_v1.events IN SHARE MODE
            """, ct);
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT cp6_location_control_v1.ready() AND cp6_location_draft_v1.ready() AS "Value"
            """).SingleAsync(ct)) throw Unavailable();
        // 读锁覆盖尚无首版的空头。写事务起步即持有写模式，不先读再升级。
        const string shared = "SELECT cp6_location_kind_v1.lock_read()";
        const string exclusive = "SELECT cp6_location_kind_v1.lock_write()";
        await db.Database.ExecuteSqlRawAsync(write ? exclusive : shared, ct);
    }

    internal static OrderPriceCorrectionException Unavailable() => new("LOCATION_KIND_ORIGINAL_UNAVAILABLE", 503);
    private sealed record Row(byte[] Body, string Digest, long Revision, Guid Operation, bool Staged);

    internal async Task<LocationKindVersionV1?> Load(LocationKindAddressV1 address, long? revision,
        CancellationToken ct, bool staged = false)
    {
        var r = await db.Database.SqlQuery<Row>($"""
            SELECT v.body AS "Body", v.digest AS "Digest", v.revision AS "Revision", v.operation_id AS "Operation",
              v.recorded_xact IS NOT DISTINCT FROM pg_current_xact_id_if_assigned() AS "Staged"
            FROM cp6_location_kind_v1.heads h JOIN cp6_location_kind_v1.versions v
              ON (h.tenant_id,h.environment_id,h.sandbox_id,h.location_id) =
                 (v.tenant_id,v.environment_id,v.sandbox_id,v.location_id) AND v.revision=coalesce({revision},h.revision)
            WHERE h.tenant_id={db.CurrentTenantId} AND h.environment_id={address.EnvironmentId}
              AND h.sandbox_id={address.SandboxId ?? Guid.Empty} AND h.location_id={address.LocationId}
            """).SingleOrDefaultAsync(ct);
        if (r == null || r.Staged != staged) return null;
        var version = JsonSerializer.Deserialize<LocationKindVersionV1>(r.Body) ?? throw Unavailable();
        if (version.Revision != r.Revision || version.OperationId != r.Operation || version.ActorId == Guid.Empty
            || version.Reference.Digest != r.Digest || Digest(r.Body) != r.Digest) throw Unavailable();
        return version;
    }

    internal async Task<Original?> Committed(Guid operation, CancellationToken ct)
    {
        // 子事务 xmin 不能代表顶层提交。版本与原日志同事务，任一未提交都不能用于恢复。
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_location_kind_v1.versions WHERE tenant_id={db.CurrentTenantId}
              AND operation_id={operation} AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct)) return null;
        return await new MainOwnerOperationJournalV1(db).ReadCommitted(LocationKindOwnerV1.Owner, operation, ct);
    }

    internal async Task Append(LocationKindVersionV1 version, CancellationToken ct)
    {
        var a = version.Change.Address;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_location_kind_v1.versions
              (tenant_id,environment_id,sandbox_id,location_id,revision,operation_id,body,digest)
            VALUES ({db.CurrentTenantId},{a.EnvironmentId},{a.SandboxId ?? Guid.Empty},{a.LocationId},
              {version.Revision},{version.OperationId},{Encode(version)},{version.Reference.Digest})
            """, ct);
    }

    internal Task<bool> ValidWindow(LocationKindChangeV1 c, CancellationToken ct) =>
        ValidWindow(c.From, c.Until, ct);

    internal async Task<bool> ValidWindow(DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        var now = await db.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT pg_catalog.clock_timestamp() AS "Value" """).SingleAsync(ct);
        return from <= now && now < until;
    }

    internal Task<bool> CommittedSource(LocationKindHeldV1 held, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT COALESCE(pg_xact_status({held.DecisionWriter}::xid8)='committed'
              AND pg_xact_status({held.DictionaryWriter}::xid8)='committed',false) AS "Value"
            """).SingleAsync(ct);
}
