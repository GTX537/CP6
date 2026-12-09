using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

public sealed record ResourcePreflightV1(Guid Id, string Mode, DateTimeOffset ExpiresAt);

internal sealed partial class ResourceGateStoreV1
{
    private sealed record PreflightRow(string Mode, Guid Actor, string Candidate, string Subjects, DateTimeOffset Expires);

    internal async Task<ResourcePreflightV1> SavePreflight(Guid actor, string mode, string candidate, string subjects,
        DateTimeOffset decisionTime, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var expires = decisionTime.AddMinutes(5);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_control_v1.preflights(tenant_id,id,actor_id,mode,candidate_digest,subjects_digest,expires_at)
            VALUES({db.CurrentTenantId},{id},{actor},{mode},{candidate},{subjects},{expires})
            """, ct);
        return new(id, mode, expires);
    }

    internal async Task ComparePreflight(Guid id, Guid actor, string mode, string candidate, string subjects, DateTimeOffset now,
        CancellationToken ct)
    {
        var view = await db.Database.SqlQuery<PreflightRow>($"""
            SELECT mode AS "Mode", actor_id AS "Actor", candidate_digest AS "Candidate", subjects_digest AS "Subjects",
              expires_at AS "Expires"
            FROM cp6_resource_control_v1.preflights WHERE tenant_id={db.CurrentTenantId} AND id={id} AND actor_id={actor}
            """).SingleOrDefaultAsync(ct) ?? throw NotFound();
        if (view.Mode != mode) throw Error("PREFLIGHT_MODE_MISMATCH", 412);
        if (view.Expires <= now) throw Error("PREFLIGHT_EXPIRED", 412);
        if (view.Candidate != candidate) throw Error("PREFLIGHT_CANDIDATE_CHANGED", 412);
        if (view.Subjects != subjects) throw Error("PREFLIGHT_STALE", 412);
    }

    internal async Task AppendEffect(string kind, Guid id, Guid operation, ResourceEffectPlanV1 plan, CancellationToken ct)
    {
        var revision = Revision(plan.Version);
        var prior = revision == 1 ? (long?)null : revision - 1;
        var body = EngineeringProductStoreV1.Encode(plan);
        var digest = EngineeringProductStoreV1.Digest(body);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_control_v1.effect_plans(tenant_id,kind,resource_id,revision,operation_id,prior_revision,body_bytes,body_digest)
            VALUES({db.CurrentTenantId},{kind},{id},{revision},{operation},{prior},{body},{digest})
            """, ct);
    }

    internal async Task<bool> HasObligations(string kind, Guid id, DateTimeOffset from, DateTimeOffset? to, CancellationToken ct,
        bool conflictsOnly = false)
    {
        await RequireNoLocalWrites(db, ["cp6_resource_control_v1.claims", "cp6_resource_control_v1.claim_subjects",
            "cp6_resource_control_v1.claim_decisions"], ct);
        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_resource_control_v1.claim_subjects s
                LEFT JOIN LATERAL (SELECT state FROM cp6_resource_control_v1.claim_decisions d
                    WHERE d.tenant_id=s.tenant_id AND d.claim_id=s.claim_id ORDER BY d.revision DESC LIMIT 1) latest ON true
                WHERE s.tenant_id={db.CurrentTenantId} AND s.kind={kind} AND s.resource_id={id}
                  AND s.uses && pg_catalog.tstzrange({from},{to},'[)')
                  AND CASE WHEN {conflictsOnly} THEN latest.state='OUTCOME_CONFLICT'
                           ELSE latest.state IS DISTINCT FROM 'RELEASED' END) AS "Value"
            """).SingleAsync(ct);
    }

    internal static string Digest<T>(T value) => EngineeringProductStoreV1.Digest(EngineeringProductStoreV1.Encode(value));
}
