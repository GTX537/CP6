using CP6.Core.Persistence;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using CP6.Entity.DomainModels.Wf;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Oa;

public sealed partial class ConnectorControlRuntimeV1
{
    private sealed record CommittedAssessment(Guid Id, string Knowledge, string Retryability, string? Proof, int Sends);
    private sealed record TerminalFailure(Guid Id, string Reason);
    private sealed record FailureApplication(string State, DateTime AppliedAt);
    private sealed record RecoveryIntent(Guid Actor, string Kind, Guid? AssessmentId);

    private Task<RecoveryIntent?> ReadRecoveryIntent(Guid job, int attempt, CancellationToken ct) => db.Database.SqlQuery<RecoveryIntent>($"""
        SELECT actor AS "Actor",receipt->>'recoveryKind' AS "Kind",(receipt->>'assessmentRef')::uuid AS "AssessmentId"
        FROM cp6_oa_conn_v1.commands
        WHERE tenant_id={db.CurrentTenantId} AND environment_id={fence.EnvironmentId} AND target={job}
          AND operation='CONNECTOR_RECOVERY' AND receipt->>'outcome'='PENDING'
          AND receipt->>'recoveryKind' IN ('QUERY_ORIGINAL','RETRY_PROVEN_NO_EFFECT')
          AND receipt->'claimAttempt'=to_jsonb({attempt - 1})
        ORDER BY recorded_at DESC,command_id,actor LIMIT 1
        """).SingleOrDefaultAsync(ct);

    private async Task<bool> RecoveryIntentStillPermitted(RecoveryIntent intent, CancellationToken ct)
    {
        if (!await StarterActive(db.CurrentTenantId, intent.Actor, ct)) return false;
        var access = await PostgreSqlPermissionReader.ReadAsync(db, intent.Actor, ct);
        return access.ActionKeys.Contains("oa-flow-admin:conn.read") &&
            await ConnectorVersionControlService.HasRecoveryPermission(db, access, "conn.history", ct) &&
            await ConnectorVersionControlService.HasRecoveryPermission(db, access, "conn.recovery", ct) &&
            (intent.Kind != "RETRY_PROVEN_NO_EFFECT" || access.ActionKeys.Contains("oa-flow-admin:conn.connector.activate"));
    }

    private static async Task<T> RetryKnownRollback<T>(Func<Task<T>> operation)
    {
        for (var retry = 0; ; retry++)
        {
            try { return await operation(); }
            catch (Exception error) when (retry < 2 && DatabaseFailureClassifier.Classify(error) is
                { CanRetryTransaction: true, SqlState: "40001" or "40P01" })
            {
                // PostgreSQL 已中止整笔事务。仍按同一原 Job、原租约和证据重试本地事务。
            }
        }
    }

    private Task<CommittedAssessment?> ReadCommittedAssessment(Guid job, CancellationToken ct) =>
        db.Database.SqlQuery<CommittedAssessment>($"""
            WITH cut AS MATERIALIZED (SELECT pg_current_snapshot() AS snapshot, pg_current_xact_id_if_assigned() AS own),
            retries AS MATERIALIZED (
                SELECT count(*)::int AS count, max(r.attempt) AS latest
                FROM cp6_oa_conn_v1.failure_retry_attempts r CROSS JOIN cut
                WHERE (r.tenant_id,r.environment_id,r.job_id)=({db.CurrentTenantId},{fence.EnvironmentId},{job})
                  AND r.writer_xid IS DISTINCT FROM cut.own AND pg_visible_in_snapshot(r.writer_xid,cut.snapshot))
            SELECT a.id AS "Id",a.effect_knowledge AS "Knowledge",a.retryability AS "Retryability",a.proof_ref AS "Proof",
                retries.count+1 AS "Sends"
            FROM cp6_oa_conn_v1.result_assessments a CROSS JOIN cut CROSS JOIN retries
            WHERE (a.tenant_id,a.environment_id,a.job_id)=({db.CurrentTenantId},{fence.EnvironmentId},{job})
              AND a.writer_xid IS DISTINCT FROM cut.own AND pg_visible_in_snapshot(a.writer_xid,cut.snapshot)
              AND (a.effect_knowledge='EFFECT_OCCURRED' OR a.attempt>=coalesce(retries.latest,1))
            ORDER BY (a.effect_knowledge='EFFECT_OCCURRED') DESC,a.attempt DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    private Task<TerminalFailure?> ReadTerminalFailure(Guid job, CancellationToken ct) =>
        db.Database.SqlQuery<TerminalFailure>($"""
            WITH cut AS MATERIALIZED (SELECT pg_current_snapshot() AS snapshot, pg_current_xact_id_if_assigned() AS own)
            SELECT f.id AS "Id",f.reason AS "Reason" FROM cp6_oa_conn_v1.terminal_failures f CROSS JOIN cut
            WHERE (f.tenant_id,f.environment_id,f.job_id)=({db.CurrentTenantId},{fence.EnvironmentId},{job})
              AND f.writer_xid IS DISTINCT FROM cut.own AND pg_visible_in_snapshot(f.writer_xid,cut.snapshot)
            """).SingleOrDefaultAsync(ct);

    internal async Task<Guid?> KnownFailureIdAsync(Guid job, CancellationToken ct) =>
        fence.HasDeploymentEnvironment ? (await ReadTerminalFailure(job, ct))?.Id : null;

    private async Task RecordAssessment(DispatchPlan plan, int attempt, ConnectorFailureAssessmentV1? proof, CancellationToken ct)
    {
        if (proof != null && (plan.Provider is not IConnectorFailureApplicationV1 ||
            proof.Original != plan.Original || !IsReference(proof.ProofRef) ||
            (await ReadAdmission(plan.Original.Identity.JobId, ct))?.ServiceRegistration != proof.ServiceRegistration))
            proof = null;
        var knowledge = proof?.EffectKnowledge switch
        {
            ConnectorEffectKnowledgeV1.NoEffectProven => "NO_EFFECT_PROVEN",
            ConnectorEffectKnowledgeV1.EffectOccurred => "EFFECT_OCCURRED",
            _ => "UNKNOWN"
        };
        var retryability = knowledge == "NO_EFFECT_PROVEN" ? proof?.Retryability switch
        {
            ConnectorRetryabilityV1.RetryAllowed => "RETRY_ALLOWED",
            ConnectorRetryabilityV1.DoNotRetry => "DO_NOT_RETRY",
            _ => "HOLD"
        } : "HOLD";
        var i = plan.Original.Identity;
        var reference = knowledge == "UNKNOWN" ? null : proof!.ProofRef;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_oa_conn_v1.result_assessments
                (tenant_id,environment_id,job_id,id,attempt,effect_knowledge,retryability,proof_ref)
            VALUES({i.TenantId},{i.EnvironmentId},{i.JobId},{Guid.NewGuid()},{attempt},{knowledge},{retryability},{reference})
            ON CONFLICT DO NOTHING
            """, ct);
    }

    private static string? TerminalReason(CommittedAssessment assessment, int max, DateTime? until, DateTime now) =>
        assessment.Retryability == "DO_NOT_RETRY" ? "RELIABLE_REJECTION" :
        assessment.Retryability != "RETRY_ALLOWED" ? null :
        assessment.Sends >= max ? "RETRIES_EXHAUSTED" :
        until == null || until <= now ? "RETRY_WINDOW_EXPIRED" : null;

    private Task FreezeFailure(Guid job, CommittedAssessment assessment, string reason, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_oa_conn_v1.terminal_failures(tenant_id,environment_id,job_id,id,assessment_id,reason)
            VALUES({db.CurrentTenantId},{fence.EnvironmentId},{job},{Guid.NewGuid()},{assessment.Id},{reason})
            ON CONFLICT DO NOTHING
            """, ct);

    private Task<bool> IsDispatchCancelled(Guid job, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT FROM cp6_oa_conn_v1.dispatch_cancellations
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={fence.EnvironmentId} AND job_id={job}) AS "Value"
        """).SingleAsync(ct);

    private async Task<ConnectorDispatchRequestV1?> ReserveRetry(ConnectorOriginalOperationV1 original, OriginalRow source,
        CommittedAssessment assessment, VersionSelection selection, IConnectorFailureApplicationV1 provider,
        Wf_ServiceJob claim, ScopeAuthorizationLeaseV1 authority, CancellationToken ct)
    {
        var i = original.Identity;
        if (await IsDispatchCancelled(i.JobId, ct) ||
            selection.Version.ProfileId != source.ProfileId || selection.ProfileRevision != source.ProfileRevision)
            return null;
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT input_bytes AS "Value" FROM cp6_oa_conn_v1.dispatch_admissions
            WHERE tenant_id={i.TenantId} AND environment_id={i.EnvironmentId} AND job_id={i.JobId}
            """).SingleAsync(ct);
        var request = new ConnectorDispatchRequestV1(original, bytes, authority.Snapshot,
            source.ServiceRegistration, source.DisclosureDecision, source.OwnerDecision);
        if (!await provider.MayRetryAsync(db, selection.Version, request, assessment.Proof!, ct))
            return null;
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_oa_conn_v1.failure_retry_attempts(tenant_id,environment_id,job_id,assessment_id,attempt,
                authority_epoch,authority_revision,disclosure_decision,owner_decision)
            VALUES({i.TenantId},{i.EnvironmentId},{i.JobId},{assessment.Id},{claim.AttemptCount},
                {authority.Snapshot.Epoch},{authority.Snapshot.RowVersion},{source.DisclosureDecision},{source.OwnerDecision})
            ON CONFLICT DO NOTHING
            """, ct);
        return inserted == 1 ? request : null;
    }

    internal Task<bool> ApplyFailureAsync(Wf_ServiceJob claimed, Guid failureId, FlowEngine engine,
        ApprovalTaskDecisionOwnerV2? app, CancellationToken ct) =>
        RetryKnownRollback(() => ApplyFailureTransaction(claimed, failureId, engine, app, ct));

    private async Task<bool> ApplyFailureTransaction(Wf_ServiceJob claimed, Guid failureId, FlowEngine engine,
        ApprovalTaskDecisionOwnerV2? app, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var authority = await fence.AcquireAsync(ct);
            var job = await WfServiceJobService.LockJobAsync(db, claimed.Id, ct);
            var now = await DatabaseUtcClock.ReadUtcNowAsync(db, ct);
            if (job == null || !WfServiceJobService.CurrentClaim(job, claimed.LockedBy, claimed.LockedAtUtc, claimed.AttemptCount, now))
                return false;
            var source = await ReadAdmission(job.Id, ct);
            var failure = await ReadTerminalFailure(job.Id, ct);
            if (source == null || failure?.Id != failureId ||
                (source.InstanceId, source.TokenId, source.NodeId) != (job.InstanceId, job.TokenId, job.NodeId))
                throw new ScopeAuthorizationExceptionV1("FAILURE_ADMISSION_MISMATCH", 409);

            var prior = await db.Database.SqlQuery<FailureApplication>($"""
                SELECT state AS "State",applied_at AS "AppliedAt"
                FROM cp6_oa_conn_v1.failure_applications
                WHERE tenant_id={db.CurrentTenantId} AND environment_id={fence.EnvironmentId} AND job_id={job.Id}
                  AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot())
                """).SingleOrDefaultAsync(ct);
            if (prior != null)
            {
                CompleteFailureJob(job, prior.State, failure.Reason, prior.AppliedAt);
            }
            else
            {
                var instance = await ResultInstanceLock(job.InstanceId).SingleOrDefaultAsync(ct);
                var token = await ResultTokenLock(job.TokenId).SingleOrDefaultAsync(ct);
                var receipt = Guid.NewGuid();
                var route = ResultIsStale(source, instance, token)
                    ? new FlowEngine.ConnectorFailureRoute("STALE_TOKEN", null)
                    : await StageCurrentFailure(authority, job, source, failure, receipt, instance!, token!, engine, app, now, ct);
                await SaveFailureApplication(authority, job, failure, route, receipt, token?.NodeId, ct);
                CompleteFailureJob(job, route.State, failure.Reason, now);
            }
            await db.SaveChangesAsync(ct);
            await fence.ValidateAsync(authority, ct);
            if (claimed.LockExpiresAtUtc <= await DatabaseUtcClock.ReadUtcNowAsync(db, ct)) return false;
            await tx.CommitAsync(ct);
            return true;
        }
        finally { db.ChangeTracker.Clear(); }
    }

    private async Task<FlowEngine.ConnectorFailureRoute> StageCurrentFailure(ScopeAuthorizationLeaseV1 authority,
        Wf_ServiceJob job, OriginalRow source, TerminalFailure failure, Guid receipt, Wf_FlowInstance instance, Wf_FlowToken token,
        FlowEngine engine, ApprovalTaskDecisionOwnerV2? app, DateTime now, CancellationToken ct)
    {
        var pin = new ConnectorPinV1(source.SourceKind, source.RootId, source.VersionId, source.Operation);
        if (instance.Status != FlowInstanceStatus.Running || instance.FlowDefVersionId != source.FlowVersionId ||
            instance.StarterId != source.StarterId || !await StarterActive(db.CurrentTenantId, source.StarterId, ct) ||
            ServiceTaskActionRef.Parse(job.ActionRefJson ?? "{}").ConnectorPin != pin || await IsDispatchCancelled(job.Id, ct))
            throw new ScopeAuthorizationExceptionV1("FAILURE_APPLICATION_HELD", 409);
        var version = (await ReadVersion(pin, false, ct))?.Version;
        if (version == null || version.ProfileId != source.ProfileId)
            throw new ScopeAuthorizationExceptionV1("FAILURE_APPLICATION_HELD", 409);
        var providers = dispatchers.OfType<IConnectorFailureApplicationV1>()
            .Where(p => p.IsSimulation == version.Simulated && p.Matches(version)).Take(2).ToArray();
        var original = BindOriginal(db.CurrentTenantId, fence.EnvironmentId, job.Id, source);
        if (providers.Length != 1 || !await providers[0].MayApplyFailureAsync(db, version, original, authority.Snapshot, ct))
            throw new ScopeAuthorizationExceptionV1("FAILURE_APPLICATION_FORBIDDEN", 403);
        var schema = await FlowEngine.LoadOriginalDispatchSchemaAsync(db, fence.EnvironmentId, instance, ct);
        var node = FlowEngine.FindNode(schema, job.NodeId);
        if (node?.ServiceConnectorPin != pin || ServiceTaskActionRef.Snapshot(node) != job.ActionRefJson)
            return new("INTEGRITY_HOLD", null);
        if (instance.Creator == FlowEngine.ApprovalRuntimeV2 && app?.OwnsConnectorContext(db) == true)
            return await app.ApplyConnectorFailureAsync(instance, token, schema, original, failure.Id, receipt,
                failure.Reason, job, now, authority, ct);
        if (instance.Creator is FlowEngine.ApprovalRuntimeV2 or FlowEngine.PersonalFormRuntimeV2 || !string.IsNullOrEmpty(instance.BizType))
            throw new ScopeAuthorizationExceptionV1("FAILURE_RECORDER_UNAVAILABLE", 409);
        return await engine.StageConnectorFailureAsync(instance, token, schema, failure.Reason);
    }

    private static void CompleteFailureJob(Wf_ServiceJob job, string state, string reason, DateTime now)
    {
        if (state == "INTEGRITY_HOLD")
        {
            job.Status = ServiceJobStatus.Pending;
            job.LastError = "FAILURE_INTEGRITY_HOLD";
            job.NextAttemptAtUtc = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc);
            job.LockedBy = null;
            job.LockedAtUtc = null;
            job.LockExpiresAtUtc = null;
            job.CompletedAtUtc = null;
            return;
        }
        job.Status = state == "STALE_TOKEN" ? ServiceJobStatus.Cancelled : ServiceJobStatus.Failed;
        job.LastError = reason;
        job.CompletedAtUtc = now;
    }

    private async Task SaveFailureApplication(ScopeAuthorizationLeaseV1 authority, Wf_ServiceJob job,
        TerminalFailure failure, FlowEngine.ConnectorFailureRoute route, Guid applicationReceipt, string? nodeAfter, CancellationToken ct)
    {
        var tenant = db.CurrentTenantId;
        var environment = fence.EnvironmentId;
        Guid? receipt = route.State == "INTEGRITY_HOLD" ? null : applicationReceipt;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_oa_conn_v1.failure_applications(tenant_id,environment_id,job_id,failure_id,receipt_id,
                state,chosen_edge,node_after,attempt,authority_epoch,authority_revision)
            VALUES({tenant},{environment},{job.Id},{failure.Id},{receipt},{route.State},{route.Edge},{nodeAfter},
                {job.AttemptCount},{authority.Snapshot.Epoch},{authority.Snapshot.RowVersion})
            """, ct);
        if (receipt != null)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_oa_conn_v1.failure_outbox(tenant_id,environment_id,job_id,receipt_id)
                VALUES({tenant},{environment},{job.Id},{receipt})
                """, ct);
    }
}
