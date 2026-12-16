using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.BudgetDraftRulesV1;

namespace CP6.Core.Services.Fin;

internal static class BudgetApprovalGateV1
{
    internal static async Task Lock(CP6Context db, Guid ledger, Guid root, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null || db.CurrentTenantId == Guid.Empty)
            throw Error("BUDGET_NATIVE_TRANSACTION_REQUIRED", 503);
        var held = await db.Database.SqlQueryRaw<string>("""
            SELECT coalesce(current_setting('cp6.budget_locks_v1',true),'') AS "Value"
            """).SingleAsync(ct);
        var keys = held.Length == 0 ? new HashSet<string>() : JsonSerializer.Deserialize<HashSet<string>>(held)!;
        if (!keys.Add($"{db.CurrentTenantId:D}/{ledger:D}/{root:D}")) return;
        var rows = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM cp6_fin_budget_v1.roots
            WHERE (tenant_id,ledger_id,id)=({db.CurrentTenantId},{ledger},{root}) FOR UPDATE
            """).ToArrayAsync(ct);
        if (rows.Length != 1) throw Hidden();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT set_config('cp6.budget_locks_v1',{JsonSerializer.Serialize(keys)},true)
            """, ct);
    }

    internal static async Task AdvanceFence(CP6Context db, Guid ledger, Guid root, CancellationToken ct)
    {
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_fin_budget_v1.roots SET last_version=last_version
                WHERE (tenant_id,ledger_id,id)=({db.CurrentTenantId},{ledger},{root})
                """, ct) != 1) throw Hidden();
    }

    internal static void ValidateBuckets(BudgetDraftLineV1[] lines)
    {
        if (lines.Length == 0) throw Error("BUDGET_EMPTY_VERSION");
        var keys = lines.Select(line => BucketKey(line.Bucket)).ToArray();
        if (keys.Distinct().Count() != keys.Length) throw Error("BUDGET_DUPLICATE_BUCKET", 409);
        foreach (var group in lines.GroupBy(line => line.Bucket.Account.Id))
            if (group.Any(line => line.Bucket is { Center: not null, CostObject: null })
                && group.Any(line => line.Bucket is { Center: null, CostObject: not null }))
                throw Error("BUDGET_AMBIGUOUS_BUCKET", 409);
    }

    internal static async Task<bool> Registered(CP6Context db, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return false;
        return await db.Database.SqlQuery<bool>($"""
            SELECT cp6_budget_approval_v1.registered({db.CurrentTenantId}) AS "Value"
            """).SingleAsync(ct);
    }
}
