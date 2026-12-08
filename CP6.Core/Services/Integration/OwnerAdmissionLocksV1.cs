using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Integration;

internal static class OwnerAdmissionLocksV1
{
    // 沿用原订单根的事务本地登记。锁和登记均在保存点回滚时撤销。
    internal static async Task Hold(CP6Context db, string identity, Func<Task> acquire, CancellationToken ct)
    {
        var registered = await db.Database.SqlQueryRaw<string>("""
            SELECT coalesce(pg_catalog.current_setting('cp6.owner_admission_locks_v1', true), '') AS "Value"
            """).SingleAsync(ct);
        var held = registered.Length == 0 ? new HashSet<string>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize<HashSet<string>>(registered)!;
        if (!held.Add(identity)) return;
        await acquire();
        var updated = JsonSerializer.Serialize(held);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.set_config('cp6.owner_admission_locks_v1', {updated}, true)
            """, ct);
    }
}
