using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plan.ItemPlanningPolicyRulesV1;

namespace CP6.Core.Services.Plan;

internal sealed class ItemPlanningPolicyStoreV1(CP6Context db)
{
    internal sealed class Row
    {
        public Guid Id { get; init; }
        public string ScopeKey { get; init; } = "";
        public long Ordinal { get; init; }
        public string State { get; init; } = "";
        public byte[] Body { get; init; } = [];
        public byte[]? Timeline { get; init; }

        internal ItemPlanningPolicyVersionV1 Version()
        {
            var version = JsonSerializer.Deserialize<ItemPlanningPolicyVersionV1>(Body);
            if (version == null || version.Id != Id || version.State != State
                || ItemPlanningPolicyRulesV1.ScopeKey(version.Content.Scope) != ScopeKey)
                throw Error("PLAN_POLICY_ORIGINAL_UNPROVEN", 503);
            return version;
        }

        internal Segment[] Segments() => Timeline == null ? []
            : JsonSerializer.Deserialize<Segment[]>(Timeline) ?? throw Error("PLAN_POLICY_ORIGINAL_UNPROVEN", 503);
    }

    private IQueryable<Row> Rows() => db.Database.SqlQuery<Row>($"""
        SELECT id AS "Id", scope_key AS "ScopeKey", ordinal AS "Ordinal", state AS "State",
               body AS "Body", timeline AS "Timeline"
        FROM cp6_plan_policy_v1.revisions WHERE tenant_id={db.CurrentTenantId}
        """);

    internal Task<Row?> Read(Guid id, CancellationToken ct) => Rows().SingleOrDefaultAsync(row => row.Id == id, ct);

    internal Task<Row?> Head(string scope, CancellationToken ct) => Rows().Where(row => row.ScopeKey == scope)
        .OrderByDescending(row => row.Ordinal).FirstOrDefaultAsync(ct);

    internal Task<Row?> Active(string scope, CancellationToken ct) => Rows()
        .Where(row => row.ScopeKey == scope && row.State == "FROZEN").OrderByDescending(row => row.Ordinal).FirstOrDefaultAsync(ct);

    internal Task<Row[]> History(string scope, long before, CancellationToken ct) => Rows()
        .Where(row => row.ScopeKey == scope && row.Ordinal < before).OrderByDescending(row => row.Ordinal).Take(50).ToArrayAsync(ct);

    internal Task LockOperation(Guid operation, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        SELECT pg_catalog.pg_advisory_xact_lock(60601,pg_catalog.hashtext({db.CurrentTenantId.ToString("N") + operation.ToString("N")}))
        """, ct);

    internal Task LockScope(string scope, bool write, CancellationToken ct)
    {
        var identity = db.CurrentTenantId.ToString("N") + scope;
        return write
            ? db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_catalog.pg_advisory_xact_lock(60602,pg_catalog.hashtext({identity}))", ct)
            : db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_catalog.pg_advisory_xact_lock_shared(60602,pg_catalog.hashtext({identity}))", ct);
    }

    internal Task Append(string scope, long ordinal, ItemPlanningPolicyVersionV1 value, Segment[]? timeline, CancellationToken ct)
    {
        var body = MainOwnerOperationJournalV1.Encode(value);
        var segments = timeline == null ? null : MainOwnerOperationJournalV1.Encode(timeline);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_plan_policy_v1.revisions (tenant_id,id,scope_key,ordinal,state,item_cd,body,timeline)
            VALUES ({db.CurrentTenantId},{value.Id},{scope},{ordinal},{value.State},{value.ItemCd},{body},{segments})
            """, ct);
    }

    internal Task Capture(Guid actor, ItemPlanningPolicyReceiptV1 receipt, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO cp6_plan_policy_v1.runs (tenant_id,id,actor_id,version_id,control_id,as_of)
        VALUES ({db.CurrentTenantId},{receipt.OperationId},{actor},{receipt.VersionId},{receipt.Control!.Value},{receipt.At!.Value})
        """, ct);
}
