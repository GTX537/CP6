using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

/// <summary>取得当前身份及专业来源门后，参与同一 PostgreSQL 事务的账套门。</summary>
internal static class GlAccountScopeGateV1
{
    internal static async Task Enter(CP6Context db, Guid ledger, bool exclusive, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction is null || db.CurrentTenantId == Guid.Empty)
            throw Error("OWNER_PARTICIPANT_UNPROVEN", 503);
        var key = $"cp6-fin-gl/v1/{db.CurrentTenantId:N}/{ledger:N}";
        if (exclusive)
        {
            var mode = await db.Database.SqlQuery<int>($"""
                SELECT CASE WHEN (
                    SELECT bool_or(mode='ShareLock') AND NOT bool_or(mode='ExclusiveLock')
                    FROM pg_catalog.pg_locks WHERE granted AND pid=pg_backend_pid() AND locktype='advisory' AND objsubid=1
                      AND ((classid::bigint << 32) | objid::bigint)=hashtextextended({key},0))
                    THEN -1 WHEN pg_try_advisory_xact_lock(hashtextextended({key},0)) THEN 1 ELSE 0 END AS "Value"
                """).SingleAsync(ct);
            if (mode < 0) throw Error("FM_SCOPE_UPGRADE_DENIED",409);
            if (mode == 0) throw Error("TECHNICAL_RETRY",503);
        }
        else if (!await db.Database.SqlQuery<bool>($"""
            SELECT CASE WHEN EXISTS (SELECT 1 FROM pg_catalog.pg_locks
                WHERE granted AND pid=pg_backend_pid() AND locktype='advisory' AND objsubid=1
                  AND mode IN ('ShareLock','ExclusiveLock')
                  AND ((classid::bigint << 32) | objid::bigint)=hashtextextended({key},0))
                THEN true ELSE pg_try_advisory_xact_lock_shared(hashtextextended({key},0)) END AS "Value"
            """).SingleAsync(ct))
            throw Error("TECHNICAL_RETRY",503);
    }
}
