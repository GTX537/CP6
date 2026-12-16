using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

internal sealed class BudgetDraftStoreV1(CP6Context db, Guid ledger)
{
    internal sealed record Root(Guid Id, Guid CalendarId, int FiscalYear, string Name, string Currency);
    internal sealed record Version(Guid Id, Guid RootId, int VersionNo, long Revision, Guid MakerId, string State, string Body);
    internal sealed record Original(Guid Id, Guid ActorId, Guid? RootId, Guid? VersionId, DateTimeOffset? ExpiresAt,
        string Digest, byte[] Body);

    private Guid Tenant => db.CurrentTenantId;

    internal Task<Root[]> Roots(CancellationToken ct) => RootRows().OrderByDescending(x => x.FiscalYear).ThenBy(x => x.Id).ToArrayAsync(ct);
    internal Task<Root?> FindRoot(Guid root, CancellationToken ct) => RootRows().SingleOrDefaultAsync(x => x.Id == root, ct);

    private IQueryable<Root> RootRows() => db.Database.SqlQuery<Root>($"""
        SELECT id AS "Id",calendar_id AS "CalendarId",fiscal_year AS "FiscalYear",name AS "Name",currency AS "Currency"
        FROM cp6_fin_budget_v1.roots WHERE tenant_id={Tenant} AND ledger_id={ledger}
        """);

    internal async Task<bool> CreateRoot(Root root, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_budget_v1.roots(tenant_id,ledger_id,id,calendar_id,fiscal_year,name,currency)
            VALUES ({Tenant},{ledger},{root.Id},{root.CalendarId},{root.FiscalYear},{root.Name},{root.Currency})
            ON CONFLICT (tenant_id,ledger_id,calendar_id,fiscal_year) DO NOTHING
            """, ct) == 1;

    internal Task<Version[]> Versions(Guid root, CancellationToken ct) =>
        VersionRows(null).Where(x => x.RootId == root).OrderBy(x => x.VersionNo).ToArrayAsync(ct);
    internal Task<Version?> FindVersion(Guid version, long? revision, CancellationToken ct) =>
        VersionRows(revision).SingleOrDefaultAsync(x => x.Id == version, ct);

    internal Task<bool> HasSubmission(Guid version, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS (SELECT FROM cp6_budget_approval_v1.submissions
            WHERE (tenant_id,ledger_id,version_id)=({Tenant},{ledger},{version})) AS "Value"
        """).SingleAsync(ct);

    private IQueryable<Version> VersionRows(long? revision) => db.Database.SqlQuery<Version>($"""
        SELECT h.id AS "Id",h.root_id AS "RootId",h.version_no AS "VersionNo",r.revision AS "Revision",
            r.maker_id AS "MakerId",CASE
                WHEN s.id IS NULL THEN r.state
                WHEN w.command_id IS NOT NULL THEN 'WITHDRAWN'
                WHEN f.disposition='STALE' THEN 'STALE'
                WHEN f.decision_id IS NOT NULL THEN convert_from(f.payload,'UTF8')::jsonb->>'decision'
                ELSE 'PENDING_REVIEW' END AS "State",r.body::text AS "Body"
        FROM cp6_fin_budget_v1.heads h JOIN cp6_fin_budget_v1.revisions r
            ON (r.tenant_id,r.ledger_id,r.version_id)=(h.tenant_id,h.ledger_id,h.id)
            AND r.revision=coalesce({revision},h.revision)
        LEFT JOIN cp6_budget_approval_v1.submissions s ON (s.tenant_id,s.ledger_id,s.version_id,s.revision)
            =(r.tenant_id,r.ledger_id,r.version_id,r.revision)
        LEFT JOIN cp6_budget_approval_v1.withdrawals w ON (w.environment_id,w.tenant_id,w.submission_id)
            =(s.environment_id,s.tenant_id,s.id)
        LEFT JOIN cp6_budget_approval_fact_v1.facts f ON (f.environment_id,f.tenant_id,f.submission_id)
            =(s.environment_id,s.tenant_id,s.id) AND cp6_budget_approval_v1.is_committed(f.xmin)
        WHERE h.tenant_id={Tenant} AND h.ledger_id={ledger}
        """);

    internal async Task<BudgetVersionStampV1> CreateVersion(Guid root, Guid version, Guid maker, BudgetVersionBodyV1 body, CancellationToken ct)
    {
        // UPDATE 同时取得并持有根的行锁，版号计数与完整新版本一并提交。
        var numbers = await db.Database.SqlQuery<int>($"""
            UPDATE cp6_fin_budget_v1.roots SET last_version=last_version+1
            WHERE (tenant_id,ledger_id,id)=({Tenant},{ledger},{root}) RETURNING last_version AS "Value"
            """).ToArrayAsync(ct);
        if (numbers.Length != 1) throw BudgetDraftRulesV1.Hidden();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_budget_v1.heads(tenant_id,ledger_id,id,root_id,version_no,revision)
            VALUES ({Tenant},{ledger},{version},{root},{numbers[0]},1)
            """, ct);
        await InsertRevision(version, 1, maker, "DRAFT", body, ct);
        return new(version, 1);
    }

    internal async Task<BudgetVersionStampV1> Revise(Version before, Guid maker, BudgetVersionBodyV1 body,
        string state, CancellationToken ct)
    {
        var revision = GlAccountWorkflowStoreV1.Next(before.Revision);
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_fin_budget_v1.heads SET revision={revision}
                WHERE (tenant_id,ledger_id,id,revision)=({Tenant},{ledger},{before.Id},{before.Revision})
                """, ct) != 1) throw BudgetDraftRulesV1.Error("BUDGET_VERSION_STALE", 412);
        await InsertRevision(before.Id, revision, maker, state, body, ct);
        return new(before.Id, revision);
    }

    private Task InsertRevision(Guid version, long revision, Guid maker, string state, BudgetVersionBodyV1 body, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(body);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_budget_v1.revisions(tenant_id,ledger_id,version_id,revision,maker_id,state,body)
            VALUES ({Tenant},{ledger},{version},{revision},{maker},{state},CAST({json} AS jsonb))
            """, ct);
    }

    internal Task<Original?> FindOriginal(Guid id, string kind, CancellationToken ct) => db.Database.SqlQuery<Original>($"""
        SELECT id AS "Id",actor_id AS "ActorId",root_id AS "RootId",version_id AS "VersionId",
            expires_at AS "ExpiresAt",digest AS "Digest",body AS "Body"
        FROM cp6_fin_budget_v1.originals WHERE (tenant_id,ledger_id,kind,id)=({Tenant},{ledger},{kind},{id})
        """).SingleOrDefaultAsync(ct);

    internal async Task<Guid> AddOriginal<T>(Guid actor, string kind, Guid? root, Guid? version, DateTimeOffset? expiry,
        T original, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var bytes = MainOwnerOperationJournalV1.Encode(original);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_budget_v1.originals(tenant_id,ledger_id,id,actor_id,kind,root_id,version_id,expires_at,digest,body)
            VALUES ({Tenant},{ledger},{id},{actor},{kind},{root},{version},{expiry},{MainOwnerOperationJournalV1.Digest(bytes)},{bytes})
            """, ct);
        return id;
    }
}
