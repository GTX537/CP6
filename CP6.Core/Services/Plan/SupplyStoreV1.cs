using System.Globalization;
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
    internal static string FrontierEntry(string digest, bool conflict) => conflict ? "NATIVE_CONFLICT/" + digest : digest;

    // 仅规范化原生正文中的等值写法。原件和页回执始终保留首次提交的字节。
    internal static string NativeDigest(SupplyFactV1 fact) => Hash(fact with
    {
        Quantity = Canonical(fact.Quantity), Offset = Canonical(fact.Offset),
        Protected = fact.Protected is { } amount ? Canonical(amount) : null,
        Pegging = fact.Pegging is { } peg ? peg with { Quantity = Canonical(peg.Quantity) } : null,
        OccurredAt = fact.OccurredAt.ToUniversalTime(), RecordedAt = fact.RecordedAt.ToUniversalTime(),
        AvailableAt = fact.AvailableAt.ToUniversalTime()
    });

    private static decimal Canonical(decimal value) => decimal.Parse(value.ToString("G29", CultureInfo.InvariantCulture),
        NumberStyles.Float, CultureInfo.InvariantCulture);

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

    private sealed record PageRow(byte[] Body, string Digest, DateTimeOffset ReceivedAt, bool NativeConflict);

    // 来源页与跨窗口冲突用同一提交前沿。written_by 是顶层 xid8，包括保存点内写入。
    private IQueryable<PageRow> VisiblePages(string scope, string snapshot) =>
        db.Database.SqlQuery<PageRow>($"""
            SELECT p.body AS "Body",p.digest AS "Digest",p.received_at AS "ReceivedAt",
              EXISTS(SELECT FROM cp6_plan_supply_v1.page_facts m
                JOIN cp6_plan_supply_v1.page_facts c USING (tenant_id,owner,object_id,line_id,version)
                WHERE m.tenant_id=p.tenant_id AND m.page_id=p.id AND c.conflicting
                  AND c.written_by IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
                  AND pg_catalog.pg_visible_in_snapshot(c.written_by,CAST({snapshot} AS pg_snapshot))) AS "NativeConflict"
            FROM cp6_plan_supply_v1.pages p
            WHERE p.tenant_id={db.CurrentTenantId} AND p.scope_key={scope}
              AND p.written_by IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
              AND pg_catalog.pg_visible_in_snapshot(p.written_by,CAST({snapshot} AS pg_snapshot))
            ORDER BY p.digest COLLATE "C"
            """);

    internal async Task<SupplyObservationV1[]> Pages(string scope, string snapshot, CancellationToken ct)
    {
        var pages = await VisiblePages(scope, snapshot).ToArrayAsync(ct);
        return pages.Select(row =>
        {
            var page = JsonSerializer.Deserialize<SupplySourcePageV1>(row.Body) ?? throw Corrupt();
            if (Digest(row.Body) != row.Digest || Scope(page.Window) != scope) throw Corrupt();
            return new SupplyObservationV1(page, row.ReceivedAt, row.Digest, row.NativeConflict);
        }).ToArray();
    }

    internal async Task<string> Current(string scope, CancellationToken ct)
    {
        var pages = await VisiblePages(scope, await Snapshot(ct)).Select(p => new { p.Digest, p.NativeConflict }).ToArrayAsync(ct);
        return Frontier(pages.Select(p => FrontierEntry(p.Digest, p.NativeConflict)));
    }

    internal async Task AppendPage(Guid id, string item, SupplySourcePageV1 page, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_plan_supply_v1.pages(tenant_id,id,scope_key,item_cd,body,digest)
            VALUES ({db.CurrentTenantId},{id},{Scope(page.Window)},{item},{Encode(page)},{Hash(page)})
            """, ct);

        // 无有效版本的行仍随页留证，由投影报告版本缺口，不替它推断原生键。
        var members = page.Facts.Select((fact, index) => new
        {
            idx = index, object_id = fact.Native.ObjectId, line_id = fact.Native.LineId,
            version = fact.Native.Version, digest = NativeDigest(fact)
        }).Where(m => m.version > 0).DistinctBy(m => (m.object_id, m.line_id, m.version, m.digest)).ToArray();
        if (members.Length == 0) return;
        var manifest = JsonSerializer.Serialize(members);

        // 事务内已登记的根不再争用。保存点回滚后，数据库会自然恢复待登记集合。
        var missing = await db.Database.SqlQuery<int>($"""
            SELECT min(m.idx) AS "Value" FROM jsonb_to_recordset(CAST({manifest} AS jsonb))
              AS m(idx integer,object_id uuid,line_id uuid,version integer)
            WHERE NOT EXISTS(SELECT FROM cp6_plan_supply_v1.native_facts n
              WHERE n.tenant_id={db.CurrentTenantId} AND n.owner={page.Owner}
                AND n.object_id=m.object_id AND n.line_id=m.line_id AND n.version=m.version)
            GROUP BY m.object_id,m.line_id,m.version
            """).ToArrayAsync(ct);
        if (missing.Length > 0)
        {
            var originals = JsonSerializer.Serialize(missing.Select(i => new
            {
                object_id = page.Facts[i].Native.ObjectId, line_id = page.Facts[i].Native.LineId,
                version = page.Facts[i].Native.Version, body = Encode(page.Facts[i]), digest = NativeDigest(page.Facts[i])
            }));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_plan_supply_v1.native_facts(tenant_id,owner,object_id,line_id,version,body,digest)
                SELECT {db.CurrentTenantId},{page.Owner},m.object_id,m.line_id,m.version,decode(m.body,'base64'),m.digest
                FROM jsonb_to_recordset(CAST({originals} AS jsonb)) AS m(object_id uuid,line_id uuid,version integer,body text,digest text)
                ORDER BY m.object_id,m.line_id,m.version
                ON CONFLICT (tenant_id,owner,object_id,line_id,version) DO NOTHING
                """, ct);
        }

        // 唯一键裁决后另起一条 READ COMMITTED 语句，才能看到刚提交的竞争原件。
        var written = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_plan_supply_v1.page_facts(tenant_id,page_id,owner,object_id,line_id,version,digest,conflicting)
            SELECT n.tenant_id,{id},n.owner,n.object_id,n.line_id,n.version,m.digest,n.digest<>m.digest
            FROM jsonb_to_recordset(CAST({manifest} AS jsonb)) AS m(object_id uuid,line_id uuid,version integer,digest text)
            JOIN cp6_plan_supply_v1.native_facts n ON n.tenant_id={db.CurrentTenantId} AND n.owner={page.Owner}
              AND n.object_id=m.object_id AND n.line_id=m.line_id AND n.version=m.version
            """, ct);
        if (written != members.Length) throw Corrupt();
    }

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
