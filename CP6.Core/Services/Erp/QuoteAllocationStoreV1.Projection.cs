using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Erp;

internal sealed partial class QuoteAllocationStoreV1
{
    // 固定表名和外键次序。所有行值均经参数传入，写入与复验共用同一份投影。
    private static readonly string[] Tables = ["order_intents", "order_intent_revisions", "allocation_sets",
        "order_previews", "allocations", "allocation_ranges", "allocation_releases"];

    private sealed class Projection
    {
        internal readonly Dictionary<string, List<object>> Data = [];
        internal void Add(string table, object row)
        {
            if (!Data.TryGetValue(table, out var rows)) Data.Add(table, rows = []);
            rows.Add(row);
        }

        internal void Merge(Projection changes)
        {
            foreach (var (table, rows) in changes.Data)
                foreach (var row in rows) Add(table, row);
        }

        internal void Revision(Guid tenant, Guid root, QuoteIntentRevisionV1 item) =>
            Add("order_intent_revisions", new { tenant_id = tenant, quote_id = root, intent_id = item.Intent.IntentId,
                revision = item.Revision, state = item.State });

        internal void Set(Guid tenant, QuoteAllocationSetV1 set) =>
            Add("allocation_sets", new { tenant_id = tenant, quote_id = set.QuoteId,
                set_revision = set.AllocationSetRevision, set_digest = FormalQuoteRulesV1.Digest(set) });

        internal void Ranges(Guid tenant, Guid root, Guid allocation, QuoteAllocationPlanV1 plan)
        {
            foreach (var line in plan.Lines)
            {
                var ordinal = 0;
                foreach (var range in line.Ranges)
                    Add("allocation_ranges", new { tenant_id = tenant, quote_id = root, allocation_id = allocation,
                        line_id = line.LineId, ordinal = ++ordinal,
                        lower_bound = decimal.Parse(range.From, CultureInfo.InvariantCulture),
                        upper_bound = decimal.Parse(range.To, CultureInfo.InvariantCulture) });
            }
        }
    }

    private async Task InsertRows(Projection changes, CancellationToken ct)
    {
        foreach (var table in Tables)
        {
            if (!changes.Data.TryGetValue(table, out var rows)) continue;
            var sql = $"INSERT INTO cp6_quote_v1.{table} SELECT * FROM pg_catalog.jsonb_populate_recordset(" +
                $"NULL::cp6_quote_v1.{table}, {{0}}::jsonb)";
            await db.Database.ExecuteSqlRawAsync(sql, new object[] { JsonSerializer.Serialize(rows) }, ct);
        }
    }

    private static readonly string ReadTables = string.Join(" UNION ALL ", Tables.Select(table =>
        $"SELECT '{table}'::text AS relation, pg_catalog.to_jsonb(t) AS item FROM cp6_quote_v1.{table} t " +
        "WHERE tenant_id={0} AND quote_id={1}"));

    private async Task VerifyRows(Guid root, Projection projection, CancellationToken ct)
    {
        var sql = $$"""
            WITH actual AS ({{ReadTables}}), expected AS (
                SELECT p.key AS relation, r.value AS item
                FROM pg_catalog.jsonb_each({2}::jsonb) p CROSS JOIN LATERAL pg_catalog.jsonb_array_elements(p.value) r
            )
            SELECT NOT EXISTS(
                (TABLE actual EXCEPT ALL TABLE expected) UNION ALL (TABLE expected EXCEPT ALL TABLE actual)
            ) AS "Value"
            """;
        if (!await db.Database.SqlQueryRaw<bool>(sql, Tenant, root, JsonSerializer.Serialize(projection.Data))
            .SingleAsync(ct)) throw Broken();
    }
}
