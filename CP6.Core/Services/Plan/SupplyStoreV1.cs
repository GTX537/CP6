using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plan.ItemPlanningPolicyRulesV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Plan;

internal sealed class SupplyStoreV1(CP6Context db)
{
    internal static string Hash<T>(T value) => Digest(Encode(value));
    internal static string Scope(SupplyWindowV1 window) => Hash(window);
    internal static string Frontier(IEnumerable<string> digests) => Hash(digests.Order(StringComparer.Ordinal).ToArray());
    private static Exception Corrupt() => Error("SUPPLY_ORIGINAL_UNPROVEN", 503);

    // 只串行化本租户的意图和本范围内的提交。先锁意图，后锁范围。
    internal async Task Lock(Guid operation, string scope, CancellationToken ct)
    {
        var tenant = db.CurrentTenantId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(60641,pg_catalog.hashtext({tenant + operation.ToString("N")}))
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(60642,pg_catalog.hashtext({tenant + scope}))
            """, ct);
    }

    internal Task<string> Snapshot(CancellationToken ct) =>
        db.Database.SqlQueryRaw<string>("""SELECT pg_catalog.pg_current_snapshot()::text AS "Value" """).SingleAsync(ct);

    private sealed record PageRow(byte[] Body, string Digest, DateTimeOffset ReceivedAt);

    internal async Task<SupplyObservationV1[]> Pages(string scope, string snapshot, CancellationToken ct)
    {
        // written_by 是顶层 xid8，包括保存点内写入。墙钟只供展示，不能作为提交前沿。
        var pages = await db.Database.SqlQuery<PageRow>($"""
            SELECT body AS "Body",digest AS "Digest",received_at AS "ReceivedAt"
            FROM cp6_plan_supply_v1.pages
            WHERE tenant_id={db.CurrentTenantId} AND scope_key={scope}
              AND written_by IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
              AND pg_catalog.pg_visible_in_snapshot(written_by,CAST({snapshot} AS pg_snapshot))
            ORDER BY digest COLLATE "C"
            """).ToArrayAsync(ct);
        return pages.Select(row =>
        {
            var page = JsonSerializer.Deserialize<SupplySourcePageV1>(row.Body) ?? throw Corrupt();
            if (Digest(row.Body) != row.Digest || Scope(page.Window) != scope) throw Corrupt();
            return new SupplyObservationV1(page, row.ReceivedAt, row.Digest);
        }).ToArray();
    }

    internal async Task<string> Current(string scope, CancellationToken ct) =>
        Frontier(await db.Database.SqlQuery<string>($"""
            SELECT digest AS "Value" FROM cp6_plan_supply_v1.pages
            WHERE tenant_id={db.CurrentTenantId} AND scope_key={scope}
              AND written_by IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
            """).ToArrayAsync(ct));

    internal Task AppendPage(Guid id, string item, SupplySourcePageV1 page, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_plan_supply_v1.pages(tenant_id,id,scope_key,item_cd,body,digest)
            VALUES ({db.CurrentTenantId},{id},{Scope(page.Window)},{item},{Encode(page)},{Hash(page)})
            """, ct);

    internal Task AppendCut(SupplyCutV1 cut, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_plan_supply_v1.cuts(tenant_id,id,scope_key,item_cd,frontier,digest,body)
            VALUES ({db.CurrentTenantId},{cut.Id},{Scope(cut.Window)},{cut.ItemCd},{cut.Frontier},{Hash(cut)},{Encode(cut)})
            """, ct);

    internal Task<bool> HasPage(string scope, string digest, CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM cp6_plan_supply_v1.pages WHERE tenant_id={db.CurrentTenantId}
              AND scope_key={scope} AND digest={digest}
            """).AnyAsync(ct);

    internal Task<bool> HasCut(string scope, string frontier, CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM cp6_plan_supply_v1.cuts WHERE tenant_id={db.CurrentTenantId}
              AND scope_key={scope} AND frontier={frontier}
            """).AnyAsync(ct);

    private sealed record CutRow(byte[] Body, string Digest, string Scope, string Frontier);

    internal async Task<SupplyCutV1> Read(Guid id, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<CutRow>($"""
            SELECT body AS "Body",digest AS "Digest",scope_key AS "Scope",frontier AS "Frontier"
            FROM cp6_plan_supply_v1.cuts WHERE tenant_id={db.CurrentTenantId} AND id={id}
              AND written_by IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct) ?? throw Error(NotVisible, 404);
        var cut = JsonSerializer.Deserialize<SupplyCutV1>(row.Body) ?? throw Corrupt();
        if (Digest(row.Body) != row.Digest || cut.Id != id || cut.Window.TenantId != db.CurrentTenantId
            || Scope(cut.Window) != row.Scope || cut.Frontier != row.Frontier) throw Corrupt();
        return cut;
    }
}
