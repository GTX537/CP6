using System.Runtime.CompilerServices;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Plm;

internal static class EngineeringBaselineSourceFenceV1
{
    // 事务对象只标记基线围栏已启用。实际持锁由会随保存点回滚的数据库登记证明。
    private sealed class Enabled;
    private static readonly ConditionalWeakTable<IDbContextTransaction, Enabled> BaselineTransactions = new();

    internal static bool Active(CP6Context db) =>
        db.Database.CurrentTransaction is { } transaction && BaselineTransactions.TryGetValue(transaction, out _);

    internal static async Task Begin(CP6Context db, CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction ?? throw EngineeringProductValuesV1.Error("AUTHORITY_FENCE_UNAVAILABLE", 503);
        var originalSchema = await db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_engineering_baseline_v1.release_intents') IS NULL
               AND to_regclass('cp6_engineering_baseline_v1.source_guard_revision') IS NULL
               AND to_regprocedure('cp6_engineering_baseline_v1.hold_source(text)') IS NULL AS "Value"
            """).SingleAsync(ct);
        if (originalSchema)
        {
            if (await db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS (SELECT FROM public."__EFMigrationsHistory"
                    WHERE "MigrationId"='20261130090000_EngineeringBaselineSourceFences') AS "Value"
                """).SingleAsync(ct))
                throw EngineeringProductValuesV1.Error("ENGINEERING_BASELINE_SOURCE_FENCE_UNAVAILABLE", 503);
            return;
        }
        BaselineTransactions.GetOrCreateValue(transaction);
    }

    internal static async Task<bool> Hold(CP6Context db, string source, CancellationToken ct)
    {
        if (!Active(db))
            return false;
        await OwnerAdmissionLocksV1.Hold(db, $"engineering-baseline/{db.CurrentTenantId:D}/{source}",
            () => db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_engineering_baseline_v1.hold_source({source})", ct), ct);
        return true;
    }

    internal static async Task Lock(CP6Context db, string source, string ownerTableLock, CancellationToken ct)
    {
        if (!await Hold(db, source, ct) && !await SheetPriceSourceFenceV1.TryShare(db, ownerTableLock, ct))
            await db.Database.ExecuteSqlRawAsync(ownerTableLock, ct);
    }
}
