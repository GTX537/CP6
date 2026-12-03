using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using System.Runtime.CompilerServices;

namespace CP6.Core.Services.Mes;

internal sealed class QualityCurrentStoreV1(CP6Context db, Guid environment, string mode)
{
    internal sealed record Original(byte[] Body, string Digest);
    internal sealed record FamilyRow(string RequestKey,byte[] Body, string Digest, byte[] Authority, Guid Actor, string InputDigest);
    internal static string UseKey(QualityEffectIdentityV1 effect) => QualityPolicyRules.Digest(new {schema="QAP-USE-KEY-1",
        effect.Consumer,effect.OwnerIntentKey,effectKind=effect.Kind,effect.Source,effect.PartKey});
    private static string UseScope(QualityEffectIdentityV1 effect) =>
        QualityPolicyRules.Digest(new {effect.Consumer,effect.Source,effect.PartKey});
    private sealed class LockPlan
    {
        internal readonly Dictionary<string,bool> Directories = [];
        internal bool DecisionHeld;
    }
    private static readonly ConditionalWeakTable<IDbContextTransaction,LockPlan> Locks = new();

    internal static void EnterDecision(IDbContextTransaction tx) => Locks.GetOrCreateValue(tx).DecisionHeld = true;

    internal void RequireSourcePrefix()
    {
        Transaction();
        if (Locks.GetOrCreateValue(db.Database.CurrentTransaction!).DecisionHeld)
            throw QualityPolicyRules.Error("QAP_LOCK_PLAN_REQUIRED",409);
    }

    internal NpgsqlTransaction Transaction()
    {
        if (db.CurrentTenantId == Guid.Empty || environment == Guid.Empty || mode is not ("DEMO" or "REAL") ||
            db.Database.CurrentTransaction?.GetDbTransaction() is not NpgsqlTransaction tx ||
            !ReferenceEquals(tx.Connection, db.Database.GetDbConnection()))
            throw QualityPolicyRules.Error("QUALITY_POLICY_CONTEXT_UNAVAILABLE", 503);
        return tx;
    }

    internal async Task HoldDirectory(QualityFamilyKeyV1 key, bool write, CancellationToken ct)
    {
        Transaction();
        var lockId = QualityPolicyRules.Digest(new { schema = "QAP-FAMILY-36", db.CurrentTenantId, environment,
            mode, owner = key.Domain.Owner, key.Domain.Id, key.Stage });
        var plan = Locks.GetOrCreateValue(db.Database.CurrentTransaction!);
        if (plan.Directories.TryGetValue(lockId,out var exclusive) && (exclusive || !write)) return;
        if (plan.DecisionHeld || plan.Directories.ContainsKey(lockId)) throw QualityPolicyRules.Error("QAP_LOCK_PLAN_REQUIRED",409);
        if (write)
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({lockId},0))", ct);
        else
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_catalog.pg_advisory_xact_lock_shared(pg_catalog.hashtextextended({lockId},0))", ct);
        plan.Directories[lockId]=write;
    }

    internal Task<Original?> Directory(QualityFamilyKeyV1 key, long? revision, CancellationToken ct) =>
        db.Database.SqlQuery<Original>($"""
            SELECT body AS "Body",digest AS "Digest" FROM cp6_quality_policy_v1.family_cuts
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode={mode} AND domain_owner={key.Domain.Owner}
              AND domain_id={key.Domain.Id} AND stage={key.Stage} AND ({revision}::bigint IS NULL OR revision={revision})
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    internal Task<List<FamilyRow>> FamilyHistory(QualityFamilyKeyV1 key,string signer,Guid actor,CancellationToken ct) =>
        db.Database.SqlQuery<FamilyRow>($"""
            SELECT request_key AS "RequestKey",body AS "Body",digest AS "Digest",authority_body AS "Authority",actor_id AS "Actor",input_digest AS "InputDigest"
              FROM cp6_quality_policy_v1.family_cuts
             WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode={mode}
               AND domain_owner={key.Domain.Owner} AND domain_id={key.Domain.Id} AND stage={key.Stage}
               AND signer={signer} AND actor_id={actor} ORDER BY revision
            """).ToListAsync(ct);

    internal Task<FamilyRow?> Change(string signer, string request, CancellationToken ct) =>
        db.Database.SqlQuery<FamilyRow>($"""
            SELECT request_key AS "RequestKey",body AS "Body",digest AS "Digest",authority_body AS "Authority",actor_id AS "Actor",input_digest AS "InputDigest"
            FROM cp6_quality_policy_v1.family_cuts WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
              AND mode={mode} AND signer={signer} AND request_key={request}
            """).SingleOrDefaultAsync(ct);

    internal Task Append(QualityFamilyCutV1 cut, Guid actor, string signer, string request, string inputDigest,
        byte[] authority, CancellationToken ct)
    {
        var body = QualityPolicyEvidenceV1.Encode(cut);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH inserted AS (INSERT INTO cp6_quality_policy_v1.family_cuts(tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision,
                actor_id,signer,request_key,input_digest,authority_body,body,digest)
            VALUES({db.CurrentTenantId},{environment},{mode},{cut.Key.Domain.Owner},{cut.Key.Domain.Id},{cut.Key.Stage},{cut.Revision},
                {actor},{signer},{request},{inputDigest},{authority},{body},{MainOwnerOperationJournalV1.Digest(body)})
              RETURNING tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision,digest)
            INSERT INTO cp6_quality_policy_v1.family_outbox(tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision,cut_digest)
            SELECT tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision,digest FROM inserted
            """, ct);
    }

    internal Task<Original?> Use(QualityEffectIdentityV1 effect, CancellationToken ct) =>
        db.Database.SqlQuery<Original>($"""
            SELECT body AS "Body",digest AS "Digest" FROM cp6_quality_policy_v1.effect_uses
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode={mode} AND use_key={UseKey(effect)}
            """).SingleOrDefaultAsync(ct);

    internal Task<List<Original>> UsesForSource(QualityEffectIdentityV1 effect,CancellationToken ct) =>
        db.Database.SqlQuery<Original>($"""
            SELECT body AS "Body",digest AS "Digest" FROM cp6_quality_policy_v1.effect_uses
             WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode={mode}
               AND source_scope={UseScope(effect)} ORDER BY use_key
            """).ToListAsync(ct);

    internal async Task<string> SaveContext(QualityTaskContextV1 context, QualityPolicyResolutionV1 resolution, CancellationToken ct)
    {
        var bytes = QualityPolicyEvidenceV1.Encode(new {context,resolution});
        var digest = MainOwnerOperationJournalV1.Digest(bytes);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quality_policy_v1.task_contexts(tenant_id,environment_id,mode,digest,domain_owner,domain_id,stage,directory_revision,body)
            VALUES({db.CurrentTenantId},{environment},{mode},{digest},{context.Mapping.Domain.Owner},{context.Mapping.Domain.Id},
                {context.Mapping.Stage},{context.DirectoryRevision},{bytes}) ON CONFLICT DO NOTHING
            """,ct);
        return digest;
    }

    internal Task<Original?> Context(string digest,CancellationToken ct) => db.Database.SqlQuery<Original>($"""
        SELECT body AS "Body",digest AS "Digest" FROM cp6_quality_policy_v1.task_contexts
        WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode={mode} AND digest={digest}
        """).SingleOrDefaultAsync(ct);

    internal Task Append(QualityUseFactV1 fact, Guid actor, CancellationToken ct)
    {
        var body = QualityPolicyEvidenceV1.Encode(fact);
        var context = fact.TaskContext;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quality_policy_v1.effect_uses(tenant_id,environment_id,mode,use_key,source_scope,actor_id,domain_owner,domain_id,
                stage,directory_revision,resolution_digest,guard_digest,body,digest)
            VALUES({db.CurrentTenantId},{environment},{mode},{UseKey(fact.Effect)},{UseScope(fact.Effect)},{actor},{context.Mapping.Domain.Owner},
                {context.Mapping.Domain.Id},{context.Mapping.Stage},{context.DirectoryRevision},{fact.Guard.ResolutionDigest},{fact.GuardDigest},
                {body},{MainOwnerOperationJournalV1.Digest(body)})
            """, ct);
    }
}
