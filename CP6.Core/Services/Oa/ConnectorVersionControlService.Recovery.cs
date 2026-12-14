using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using CP6.Entity.DomainModels.Wf;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Oa;

public sealed partial class ConnectorVersionControlService
{
    public const string RecoveryPermissionMenu = "oa-connector-recovery";
    private const string RecoveryOperation = "CONNECTOR_RECOVERY";
    private sealed record RecoveryOriginal(Guid RootId, Guid VersionId, Guid InstanceId, Guid TokenId, string NodeId,
        byte[] Version, string? QueryContract, DateTime? QueryUntil, DateTime? RetryUntil, Guid? ResultId, Guid? ResumeReceiptId,
        Guid? AssessmentId, string? EffectKnowledge, string? Retryability, Guid? TerminalFailureId,
        string? TerminalFailureReason, string? FailureApplication, Guid? FailureReceiptId, bool RetryConsumed, int Sends, int MaxAttempts);
    private sealed record RecoveryChoice(string Kind, string Basis, string Reason, Guid? Result, Guid? Failure, Guid? Assessment);

    internal static async Task<bool> HasRecoveryPermission(CP6Context context, UserPermissionContext actor, string action,
        CancellationToken ct) => actor.MenuKeys.Contains(Menu) && actor.ActionKeys.Contains(RecoveryPermissionMenu + ":" + action) &&
        await (from a in context.Sys_MenuActions join m in context.Sys_Menus on a.MenuId equals m.MenuId
               where m.Enable && m.MenuKey == RecoveryPermissionMenu && a.ActionCode == action select a).AnyAsync(ct);

    public async Task<JsonElement> ReadRecoveryAsync(Guid jobId, CancellationToken ct)
    {
        try
        {
            return await Read(async (actor, token) => RecoveryValue(jobId, await VisibleRecovery(jobId, actor, token)), ct);
        }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Status == 403 && error.Message == "ACTION_FORBIDDEN")
        {
            throw Error("RESOURCE_NOT_FOUND", 404);
        }
    }

    private async Task<RecoveryOriginal> VisibleRecovery(Guid jobId, UserPermissionContext actor, CancellationToken ct)
    {
        if (!await HasRecoveryPermission(db, actor, "conn.history", ct)) throw Error("RESOURCE_NOT_FOUND", 404);
        var entry = await db.Database.SqlQuery<RecoveryOriginal>($"""
            SELECT a.root_id AS "RootId",a.version_id AS "VersionId",a.instance_id AS "InstanceId",a.token_id AS "TokenId",
                   a.node_id AS "NodeId",j."RowVersion" AS "Version",p.content->>'resultQueryContract' AS "QueryContract",
                   a.query_until AS "QueryUntil",a.idempotency_until AS "RetryUntil",r.id AS "ResultId",
                   ap.receipt_id AS "ResumeReceiptId",x.id AS "AssessmentId",x.effect_knowledge AS "EffectKnowledge",
                   x.retryability AS "Retryability",f.id AS "TerminalFailureId",f.reason AS "TerminalFailureReason",
                   fa.state AS "FailureApplication",fa.receipt_id AS "FailureReceiptId",j."MaxAttempts" AS "MaxAttempts",
                   coalesce(retries.consumed,false) AS "RetryConsumed",retries.sends AS "Sends"
            FROM cp6_oa_conn_v1.dispatch_admissions a
            JOIN public."Wf_ServiceJob" j ON j."TenantId"=a.tenant_id AND j."Id"=a.job_id
            JOIN cp6_oa_conn_v1.profiles p ON (p.tenant_id,p.environment_id,p.id)=(a.tenant_id,a.environment_id,a.profile_id)
            LEFT JOIN cp6_oa_conn_v1.result_inbox r ON (r.tenant_id,r.environment_id,r.job_id)=(a.tenant_id,a.environment_id,a.job_id)
            LEFT JOIN cp6_oa_conn_v1.result_applications ap ON (ap.tenant_id,ap.environment_id,ap.job_id)=(r.tenant_id,r.environment_id,r.job_id)
            LEFT JOIN cp6_oa_conn_v1.terminal_failures f ON (f.tenant_id,f.environment_id,f.job_id)=(a.tenant_id,a.environment_id,a.job_id)
            LEFT JOIN cp6_oa_conn_v1.failure_applications fa ON (fa.tenant_id,fa.environment_id,fa.job_id)=(f.tenant_id,f.environment_id,f.job_id)
            LEFT JOIN LATERAL (
                SELECT q.id,q.effect_knowledge,q.retryability FROM cp6_oa_conn_v1.result_assessments q
                WHERE (q.tenant_id,q.environment_id,q.job_id)=(a.tenant_id,a.environment_id,a.job_id)
                  AND (f.id IS NULL OR q.id=f.assessment_id)
                ORDER BY (q.effect_knowledge='EFFECT_OCCURRED') DESC,q.attempt DESC LIMIT 1
            ) x ON true
            LEFT JOIN LATERAL (
                SELECT count(*)::int+1 AS sends,bool_or(t.assessment_id=x.id) AS consumed
                FROM cp6_oa_conn_v1.failure_retry_attempts t
                WHERE (t.tenant_id,t.environment_id,t.job_id)=(a.tenant_id,a.environment_id,a.job_id)
            ) retries ON true
            WHERE a.tenant_id={Tenant} AND a.environment_id={Environment} AND a.job_id={jobId}
            """).SingleOrDefaultAsync(ct);
        if (entry == null) throw Error("RESOURCE_NOT_FOUND", 404);
        var version = await Versions(entry.RootId).SingleOrDefaultAsync(v => v.Id == entry.VersionId, ct);
        if (version == null || !await CanReadSource(version, actor, ct)) throw Error("RESOURCE_NOT_FOUND", 404);
        return entry;
    }

    private static string JobVersion(Guid id, byte[] version) =>
        $"\"CJ1:{id:D}:{Convert.ToBase64String(version).TrimEnd('=').Replace('+','-').Replace('/','_')}\"";

    private static JsonElement RecoveryValue(Guid jobId, RecoveryOriginal row) => Value(new
    {
        jobId, originalInvocationRef = jobId, version = JobVersion(jobId, row.Version),
        row.InstanceId, row.TokenId, row.NodeId, row.VersionId, row.AssessmentId, row.EffectKnowledge, row.Retryability,
        row.TerminalFailureId, row.TerminalFailureReason, exactResultRef = row.ResultId, row.ResumeReceiptId,
        resultState = row.ResultId == null ? null : row.TerminalFailureId != null ? "RESULT_CONFLICT_QUARANTINED" : "SUCCEEDED",
        failureApplication = row.FailureApplication ?? (row.TerminalFailureId == null ? "NOT_REQUIRED" : "PENDING"),
        row.FailureReceiptId, originalQueryBasis = row.QueryContract
    });

    public async Task<JsonElement> RecoverJobAsync(Guid jobId, byte[] bytes, CancellationToken ct)
    {
        Entry();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        var actor = await Actor(ct);
        try { await Require(actor, "conn.read", ct); }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Status == 403 && error.Message == "ACTION_FORBIDDEN")
        { throw Error("RESOURCE_NOT_FOUND", 404); }
        await VisibleRecovery(jobId, actor, ct);
        var wire = ConnWireV1.Parse(bytes);
        var choice = ParseRecovery(wire.Body, jobId);
        var old = await Original(actor.UserId, wire.Id, ct);
        if (old != null)
        {
            if (old.Operation != RecoveryOperation || old.Target != jobId || old.Digest != wire.Digest)
                throw Error("COMMAND_PAYLOAD_CONFLICT", 409);
            await tx.CommitAsync(ct);
            return Stored(old.Receipt);
        }
        await RequireRecoveryAction(actor, choice, ct);
        var authority = await fence.AcquireAsync(ct);
        var job = await WfServiceJobService.LockJobAsync(db, jobId, ct) ?? throw Error("RESOURCE_NOT_FOUND", 404);
        var original = await VisibleRecovery(jobId, actor, ct);
        if (wire.Expected != JobVersion(jobId, original.Version)) throw Error("CONTROL_CHANGED", 412);
        var now = await DatabaseUtcClock.ReadUtcNowAsync(db, ct);
        var observed = CheckRecovery(choice, original, now);
        if (!observed && job.Status is not (ServiceJobStatus.Pending or ServiceJobStatus.Running))
            throw Error("RECOVERY_JOB_CLOSED", 409);

        var receipt = Value(new { commandId=wire.Id, operation=RecoveryOperation, jobId, reason=choice.Reason,
            recoveryKind=choice.Kind, outcome=observed ? "OBSERVED" : "PENDING", claimAttempt=job.AttemptCount,
            assessmentRef=choice.Assessment, result=RecoveryValue(jobId, original) });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_oa_conn_v1.commands(tenant_id,environment_id,actor,command_id,operation,target,digest,receipt)
            VALUES({Tenant},{Environment},{actor.UserId},{wire.Id},{RecoveryOperation},{jobId},{wire.Digest},{receipt.GetRawText()}::jsonb);
            INSERT INTO cp6_oa_conn_v1.audit(tenant_id,environment_id,actor,command_id,operation,root_id,version_id,authority_epoch)
            VALUES({Tenant},{Environment},{actor.UserId},{wire.Id},{RecoveryOperation},{original.RootId},{original.VersionId},{authority.Snapshot.Epoch})
            """, ct);
        var saved = await Original(actor.UserId, wire.Id, ct) ?? throw Error("COMMAND_OUTCOME_UNKNOWN", 503);
        await RequireRecoveryAction(await Actor(ct), choice, ct);
        await fence.ValidateAsync(authority, ct);
        try { await tx.CommitAsync(ct); }
        catch (Exception error) when (error is Npgsql.NpgsqlException or IOException)
        { throw new ScopeAuthorizationExceptionV1("COMMAND_OUTCOME_UNKNOWN", 503, error); }
        return Stored(saved.Receipt);
    }

    private async Task RequireRecoveryAction(UserPermissionContext actor, RecoveryChoice choice, CancellationToken ct)
    {
        if (!await HasRecoveryPermission(db, actor, "conn.recovery", ct) ||
            choice.Failure != null && !await HasRecoveryPermission(db, actor, "conn.failure.apply", ct))
            throw Error("ACTION_FORBIDDEN", 403);
        if (choice.Assessment != null || choice.Result != null) await Require(actor, Permission("CONNECTOR", "activate"), ct);
    }

    private static bool CheckRecovery(RecoveryChoice choice, RecoveryOriginal original, DateTime now)
    {
        if (choice.Kind == "QUERY_ORIGINAL")
        {
            if (choice.Basis != original.QueryContract) throw Error("RESOURCE_NOT_FOUND", 404);
            if (original.ResultId != null || original.TerminalFailureId != null) return true;
            if (original.QueryUntil <= now || original.QueryUntil == null) throw Error("ORIGINAL_QUERY_WINDOW_CLOSED", 409);
            return false;
        }
        if (choice.Result is Guid result)
        {
            if (result != original.ResultId || choice.Basis != result.ToString("D")) throw Error("RESOURCE_NOT_FOUND", 404);
            if (original.TerminalFailureId != null) throw Error("TERMINAL_FAILURE_FROZEN", 409);
            return original.ResumeReceiptId != null;
        }
        if (choice.Failure is Guid failure)
        {
            if (failure != original.TerminalFailureId || choice.Basis != failure.ToString("D")) throw Error("RESOURCE_NOT_FOUND", 404);
            return original.FailureReceiptId != null || original.FailureApplication == "INTEGRITY_HOLD";
        }
        if (choice.Assessment != original.AssessmentId || choice.Basis != choice.Assessment?.ToString("D"))
            throw Error("RESOURCE_NOT_FOUND", 404);
        if (original.TerminalFailureId != null || original.ResultId != null || original.RetryConsumed ||
            original.Sends >= original.MaxAttempts || original.EffectKnowledge != "NO_EFFECT_PROVEN" ||
            original.Retryability != "RETRY_ALLOWED" || original.RetryUntil == null || original.RetryUntil <= now)
            throw Error("RETRY_NOT_PROVEN", 409);
        return false;
    }

    private static RecoveryChoice ParseRecovery(JsonElement body, Guid jobId)
    {
        string Field(string name)
        {
            if (!body.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String ||
                element.GetString() is not { Length: > 0 and <= 1000 } value || string.IsNullOrWhiteSpace(value))
                throw Error("COMMAND_SHAPE_INVALID", 400);
            return value;
        }
        Guid Reference(string name)
        {
            var raw = Field(name);
            if (!Guid.TryParseExact(raw, "D", out var value) || value == Guid.Empty || raw != value.ToString("D"))
                throw Error("COMMAND_SHAPE_INVALID", 400);
            return value;
        }
        if (Reference("originalInvocationRef") != jobId) throw Error("RESOURCE_NOT_FOUND", 404);
        var kind = Field("recoveryKind");
        var basis = Field("basisRef");
        var reason = Field("reason");
        var choice = kind switch
        {
            "QUERY_ORIGINAL" => new RecoveryChoice(kind, basis, reason, null, null, null),
            "APPLY_KNOWN_RESULT" when Field("applicationKind") == "SUCCESS" =>
                new(kind, basis, reason, Reference("exactResultRef"), null, null),
            "APPLY_KNOWN_RESULT" when Field("applicationKind") == "TERMINAL_FAILURE" =>
                new(kind, basis, reason, null, Reference("terminalFailureRef"), null),
            "RETRY_PROVEN_NO_EFFECT" => new(kind, basis, reason, null, null, Reference("assessmentRef")),
            _ => throw Error("COMMAND_SHAPE_INVALID", 400)
        };
        var expected = choice.Result != null || choice.Failure != null ? 6 : choice.Assessment != null ? 5 : 4;
        if (body.EnumerateObject().Count() != expected) throw Error("COMMAND_SHAPE_INVALID", 400);
        return choice;
    }
}
