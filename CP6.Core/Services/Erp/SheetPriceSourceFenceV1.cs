using System.Runtime.CompilerServices;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Erp;

internal static class SheetPriceSourceFenceV1
{
    private static readonly ConditionalWeakTable<IDbContextTransaction, object> Transactions = new();

    internal static void Enable(CP6Context db) => Transactions.GetOrCreateValue(db.Database.CurrentTransaction
        ?? throw new InvalidOperationException("PRICE_TRANSACTION_REQUIRED"));

    internal static async Task<bool> TryShare(CP6Context db, string statement, CancellationToken ct)
    {
        const string prefix = "LOCK TABLE ";
        const string suffix = " IN SHARE MODE";
        var sql = statement.Trim();
        if (db.Database.CurrentTransaction is not { } tx || !Transactions.TryGetValue(tx, out _) ||
            !sql.StartsWith(prefix, StringComparison.Ordinal) || !sql.EndsWith(suffix, StringComparison.Ordinal)) return false;

        // 只接受 Owner 源码里的关系名。每次向同一后端查实际持锁，保存点回滚后会重新取得缺少的锁。
        var names = sql[prefix.Length..^suffix.Length].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var missing = await db.Database.SqlQuery<string>($"""
            SELECT DISTINCT ON (relation.oid) relation.name AS "Value"
            FROM (SELECT name, pg_catalog.to_regclass(name) AS oid FROM pg_catalog.unnest({names}) AS by_name(name)) relation
            WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_locks l
              WHERE l.pid=pg_catalog.pg_backend_pid() AND l.granted AND l.locktype='relation'
                AND l.relation=relation.oid AND l.mode IN ('ShareLock','ShareRowExclusiveLock','ExclusiveLock','AccessExclusiveLock'))
            ORDER BY relation.oid, relation.name
            """).ToArrayAsync(ct);
        // 关系不存在时保留 PostgreSQL 原错误；不可把缺少的来源当作已持锁。
        if (missing.Length != 0 && await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM pg_catalog.unnest({names}) AS relation(name) WHERE pg_catalog.to_regclass(name) IS NULL) AS "Value"
            """).SingleAsync(ct)) return false;
        if (missing.Length != 0)
            await db.Database.ExecuteSqlRawAsync(prefix + string.Join(',', names.Intersect(missing, StringComparer.Ordinal)) + suffix, ct);
        return true;
    }
}
