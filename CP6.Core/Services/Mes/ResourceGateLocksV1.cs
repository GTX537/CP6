using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Mes;

internal static class ResourceGateLocksV1
{
    internal static async Task Roots(CP6Context db, IEnumerable<(string Kind, Guid Id)> resources, CancellationToken ct)
    {
        foreach (var resource in resources.Distinct().OrderBy(resource => resource.Id).ThenBy(resource => resource.Kind, StringComparer.Ordinal))
            await Root(db, resource.Kind, resource.Id, ct);
    }

    internal static async Task Root(CP6Context db, string kind, Guid id, CancellationToken ct)
    {
        var name = $"cp6-mes-res-v1/{db.CurrentTenantId:D}/{kind}/{id:D}";
        await Hold(db, name, ct);
    }

    internal static Task Command(CP6Context db, Guid id, CancellationToken ct)
        => Hold(db, $"cp6-mes-res-command-v1/{db.CurrentTenantId:D}/{id:D}", ct);

    internal static Task Intent(CP6Context db, string caller, string intent, string purpose, CancellationToken ct)
        => Hold(db, $"cp6-mes-res-intent-v1/{db.CurrentTenantId:D}/{caller}/{intent.Length}:{intent}/{purpose}", ct);

    private static async Task Hold(CP6Context db, string name, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty || db.Database.CurrentTransaction is null)
            throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);
        var scope = DatabaseResourceLocks.PostgreSqlKey(name);
        // 保持数据库锁作为唯一持锁凭证；保存点回滚后重新向数据库取门。
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM pg_catalog.pg_locks l WHERE l.pid=pg_backend_pid()
                AND l.granted AND l.locktype='advisory' AND l.objsubid=1 AND l.mode='ExclusiveLock'
                AND ((l.classid::bigint << 32) | l.objid::bigint)={scope}
                AND l.database=(SELECT oid FROM pg_catalog.pg_database WHERE datname=current_database())) AS "Value"
            """).SingleAsync(ct))
            return;
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT pg_catalog.pg_try_advisory_xact_lock({scope}) AS "Value"
            """).SingleAsync(ct))
            throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503);
    }
}
