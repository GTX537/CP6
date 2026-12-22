using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Sys;

public sealed class IamAdministrationExceptionV1(int status, string code) : InvalidOperationException(code)
{
    public int Status { get; } = status;
}

public record IamCommandV1
{
    public Guid OperationId { get; init; }
    public string? ExpectedVersion { get; init; }
    public string? ExpectedReferencesVersion { get; init; }
    public string? Reason { get; init; }
}

public sealed record IamOperationV1(Guid OperationId, string Kind, string State, Guid? EntityId = null,
    string? Version = null, string? ReferencesVersion = null, string? TreeVersion = null, int? RoleId = null);

/// <summary>Main's existing authentication root serializes actual reference writers and current authorization.</summary>
public sealed partial class IamAdministrationV1(CP6Context db, ICurrentPermissionContext permissions, IDataProtectionProvider protection,
    IHttpContextAccessor? auditHttp = null)
{
    private string? auditPermissionVersion;
    private readonly IDataProtector fingerprint = protection.CreateProtector("CP6.Iam.Administration.Request.V1");
    public bool IsPostgreSql => db.Database.IsNpgsql();
    internal bool Owns(CP6Context context) => ReferenceEquals(db,context);

    public Task<T> ExecuteAsync<T>(string permission, Func<CancellationToken,Task<Guid>> currentActor,
        Func<Guid,CancellationToken,Task<T>> body, CancellationToken ct)
        => ExecuteCurrentAsync(permission,currentActor,(current,token)=>body(current.UserId,token),ct);

    internal Task<T> ExecuteCurrentAsync<T>(string permission, Func<CancellationToken,Task<Guid>> currentActor,
        Func<UserPermissionContext,CancellationToken,Task<T>> body, CancellationToken ct)
        => ExecuteAuthorityAsync(permission ?? throw Error(403,"IAM_FORBIDDEN"), currentActor, body, ct);

    internal Task<T> ExecuteIdentityAsync<T>(Func<CancellationToken, Task<Guid>> currentActor,
        Func<UserPermissionContext, CancellationToken, Task<T>> body, CancellationToken ct)
        => ExecuteAuthorityAsync(null, currentActor, body, ct);

    internal async Task<T> ExecuteWithKnownAbortAsync<T>(string? permission, Func<CancellationToken, Task<Guid>> currentActor,
        Func<UserPermissionContext, CancellationToken, Task<T>> body, CancellationToken ct,
        System.Data.IsolationLevel isolation = System.Data.IsolationLevel.ReadCommitted,
        Func<Exception, Task>? afterAbort = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            Exception? rolledBack = null;
            try
            {
                return await ExecuteAuthorityAsync(permission, currentActor, body, ct, true, isolation,
                    afterAbort == null ? null : error => rolledBack = error);
            }
            catch (Exception error) when (Persistence.DatabaseFailureClassifier.Classify(error).SqlState == "40001")
            {
                if (attempt < 3) continue;
                var exhausted = Error(503, "TECHNICAL_RETRY");
                if (afterAbort != null && ReferenceEquals(error, rolledBack)) await afterAbort(exhausted);
                throw exhausted;
            }
            catch (Exception error) when (afterAbort != null && ReferenceEquals(error, rolledBack))
            {
                // 仅在原事务明确回滚且已释放后收尾，保留原业务拒绝。
                await afterAbort(error);
                throw;
            }
        }
    }

    private async Task<T> ExecuteAuthorityAsync<T>(string? permission, Func<CancellationToken,Task<Guid>> currentActor,
        Func<UserPermissionContext,CancellationToken,Task<T>> body, CancellationToken ct, bool reportSerializationAbort = false,
        System.Data.IsolationLevel isolation = System.Data.IsolationLevel.ReadCommitted, Action<Exception>? onRollback = null)
    {
        if (!IsPostgreSql || db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null
            || db.ChangeTracker.HasChanges()) throw Error(503,"IAM_AUTHORITY_UNAVAILABLE");
        await using var tx = await db.Database.BeginTransactionAsync(isolation,ct); var attempted = false;
        try
        {
            await AuthenticationCompletionGateV1.AcquireAsync(db,ct);
            var actor = await currentActor(ct);
            var user = await db.Sys_Users.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.Id == actor && x.TenantId == db.CurrentTenantId,ct);
            var tenant = await db.Sys_Tenants.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x => x.Id == db.CurrentTenantId,ct);
            var current = await permissions.GetAsync();
            if (user is not { Enable:true } || user.LockedUntil > DateTime.Now || tenant is not { Enable:true }
                || tenant.ExpireDate <= DateTime.Now || current.UserId != actor
                || permission is not null && !current.ActionKeys.Contains(permission)) throw Error(403,"IAM_FORBIDDEN");
            db.ChangeTracker.Clear();
            auditPermissionVersion = AuditEvidenceV1.PermissionDecisionVersion(db.CurrentTenantId, current);
            var result = await body(current,ct); ct.ThrowIfCancellationRequested(); attempted = true;
            await tx.CommitAsync(ct); return result;
        }
        catch (Exception error) when (reportSerializationAbort && Persistence.DatabaseFailureClassifier.Classify(error).SqlState == "40001")
        {
            // PostgreSQL 已明确整笔中止；离开本方法时释放事务，再由调用方重试。
            db.ChangeTracker.Clear();
            onRollback?.Invoke(error);
            throw;
        }
        catch (Exception error)
        {
            try { await tx.RollbackAsync(CancellationToken.None); }
            catch { throw Error(503,"IAM_OPERATION_UNKNOWN"); }
            finally { db.ChangeTracker.Clear(); }
            if (attempted) throw Error(503,"IAM_OPERATION_UNKNOWN");
            onRollback?.Invoke(error);
            throw;
        }
        finally { auditPermissionVersion = null; }
    }

    public async Task<string> ReferencesVersion(CancellationToken ct)
    {
        // Covers ABA and ordinary SQL writers, including role permissions and user memberships.
        // Conservative tenant-wide CAS: unrelated reference changes require a fresh confirmation too.
        var rows = await db.Database.SqlQuery<RevisionRow>($"SELECT object_key AS \"Key\", revision AS \"Revision\" FROM cp6_authentication_v1.identity_admission_revisions WHERE tenant_id={db.CurrentTenantId} ORDER BY object_key COLLATE \"C\"").ToListAsync(ct);
        // The existing authentication revision also covers SSO default-role and approval ABA.
        var policy=await db.Sys_Tenants.IgnoreQueryFilters().AsNoTracking().Where(x=>x.Id==db.CurrentTenantId)
            .Select(x=>x.AuthenticationPolicyRevision).SingleAsync(ct);
        return AuthenticationPolicyServiceV1.Hash(new {policy,rows});
    }

    public async Task<string> Version(string key, CancellationToken ct)
        => (await db.Database.SqlQuery<Guid?>($"SELECT revision AS \"Value\" FROM cp6_authentication_v1.identity_admission_revisions WHERE tenant_id={db.CurrentTenantId} AND object_key={key}").SingleOrDefaultAsync(ct))?.ToString("D") ?? "absent";

    public static void Validate(IamCommandV1 command)
    {
        if (command.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(command.ExpectedVersion)
            || string.IsNullOrWhiteSpace(command.ExpectedReferencesVersion) || string.IsNullOrWhiteSpace(command.Reason)
            || command.Reason.Length > 256) throw Error(400,"IAM_COMMAND_ENVELOPE_REQUIRED");
    }

    public async Task<IamOperationV1?> Original(Guid actor, string kind, IamCommandV1 command, CancellationToken ct)
        => (await ReadOriginal(actor, kind, command, ct)).Receipt;

    private async Task<(IamOperationV1? Receipt, IamCrmDepartmentSealV1? Department)> ReadOriginal(
        Guid actor, string kind, IamCommandV1 command, CancellationToken ct)
    {
        var row = await Operation(command.OperationId,ct);
        if (row == null)
        {
            var pending = await IamCrmRoleSealV1.ReadAsync(db, db.CurrentTenantId, command.OperationId, ct);
            pending?.RequireOwner(actor, kind);
            var userSeal = await IamCrmUserSealV1.ReadAsync(db, db.CurrentTenantId, command.OperationId, ct);
            userSeal?.RequireOwner(actor, kind);
            var departmentSeal = await IamCrmDepartmentSealV1.ReadAsync(db, db.CurrentTenantId, command.OperationId, ct);
            departmentSeal?.RequireOwner(actor, kind);
            return (null, departmentSeal);
        }
        RequireOwner(row,actor,kind);
        if (row.State == "CLOSED") throw Error(409,"IAM_OPERATION_CLOSED");
        if (row.RequestProtected == null || fingerprint.Unprotect(row.RequestProtected) != AuthenticationPolicyServiceV1.Hash((object)command))
            throw Error(409,"IAM_OPERATION_INPUT_CONFLICT");
        return (JsonSerializer.Deserialize<IamOperationV1>(row.ResultJson)!, null);
    }

    public Task Store(Guid actor, IamCommandV1? command, IamOperationV1 result, CancellationToken ct)
    {
        var hash = command == null ? null : fingerprint.Protect(AuthenticationPolicyServiceV1.Hash((object)command));
        return StoreOperationAsync(db, actor, hash, result, ct);
    }

    internal static Task StoreOperationAsync(CP6Context db, Guid actor, string? hash, IamOperationV1 result, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(result);
        return db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO cp6_authentication_v1.iam_operations(tenant_id,operation_id,actor_id,kind,state,request_protected,result_json) VALUES({db.CurrentTenantId},{result.OperationId},{actor},{result.Kind},{result.State},{hash},{json})",ct);
    }

    public Task<IamOperationV1> Resolve(Guid id, string kind, bool close, Func<CancellationToken,Task<Guid>> actor, CancellationToken ct)
    {
        if (id == Guid.Empty) throw Error(400,"IAM_OPERATION_REQUIRED");
        return ExecuteAsync(Permission(kind),actor,async (who,token) =>
        {
            var row = await Operation(id,token);
            if (row != null) { RequireOwner(row,who,kind); return JsonSerializer.Deserialize<IamOperationV1>(row.ResultJson)!; }
            var pending = await IamCrmRoleSealV1.ReadAsync(db, db.CurrentTenantId, id, token);
            if (pending is not null)
            {
                pending.RequireOwner(who, kind);
                if (close)
                {
                    // The connector has not sent a seal until the separate started marker commits.
                    if (pending.SealStarted) throw Error(503, "IAM_OPERATION_UNKNOWN");
                    await RequireSealDurability(token);
                    await pending.RemoveAsync(db, db.CurrentTenantId, token);
                }
            }
            var userSeal = await IamCrmUserSealV1.ReadAsync(db, db.CurrentTenantId, id, token);
            if (userSeal is not null)
            {
                userSeal.RequireOwner(who, kind);
                if (close)
                {
                    if (userSeal.SealStarted) throw Error(503, "IAM_OPERATION_UNKNOWN");
                    await RequireSealDurability(token);
                    await userSeal.RemoveAsync(db, db.CurrentTenantId, token);
                }
            }
            var departmentSeal = await IamCrmDepartmentSealV1.ReadAsync(db, db.CurrentTenantId, id, token);
            if (departmentSeal is not null)
            {
                departmentSeal.RequireOwner(who, kind);
                if (close)
                {
                    if (departmentSeal.SealStarted) throw Error(503, "IAM_OPERATION_UNKNOWN");
                    await RequireSealDurability(token);
                    await departmentSeal.RemoveAsync(db, db.CurrentTenantId, token);
                }
            }
            var result = new IamOperationV1(id,kind,close ? "CLOSED" : "UNKNOWN");
            if (close)
            {
                Audit(who,id,kind,"Closed original uncertain IAM operation",null);
                await db.SaveChangesAsync(token); await Store(who,null,result,token);
            }
            return result;
        },ct);
    }

    public void Audit(Guid actor, Guid operation, string kind, string reason, Guid? entity, int? roleId = null)
    {
        var now = DateTimeOffset.UtcNow;
        var auditActor = auditHttp?.HttpContext?.User.FindFirst("impersonator_id")?.Value;
        var impersonated = Guid.TryParse(auditActor, out var actual);
        db.Sys_SecurityLogs.Add(new Sys_SecurityLog { TenantId=db.CurrentTenantId,UserId=actor,
            EventType=(int)SecurityEventType.IamAdministrationChanged, CreatedAt=now.LocalDateTime,Reason=reason,
            AuditAtUtc=now, AuditEvidenceJson=new AuditEvidenceV1("IAM_OWNER_UTC", "REQUIRED_AUDIT",
                impersonated ? "IMPERSONATED" : "USER", impersonated ? actual : actor, actor,
                PermissionVersion:auditPermissionVersion,OperationId:operation,Outcome:"OWNER_RECORDED",RecordedAtUtc:now,Action:kind).Encode(),
            ContextJson=JsonSerializer.Serialize(new { operationId=operation,kind,entityId=entity,roleId }) });
        if (auditHttp?.HttpContext is { } http)
            http.Items[AuditEvidenceV1.HttpItem] = new AuditEvidenceV1("IAM_OWNER_UTC", "REQUIRED_AUDIT",
                impersonated ? "IMPERSONATED" : "USER", impersonated ? actual : actor, actor,
                PermissionVersion: auditPermissionVersion, OperationId: operation, Action: kind);
    }

    public static string Permission(string kind) => kind switch
    {
        "user-create" => "user:add", "user-update" or "user-roles" or "user-org" => "user:edit",
        "role-create" => "role:add", "role-update" => "role:edit", "role-delete" => "role:delete",
        "role-policy-actions" => "pub-role-perm:edit", "role-policy-scopes" or "role-inquiry-scopes" => "pub-data-scope:edit",
        "role-policy-fields" => "pub-field-perm:edit", "menu-actions" => "pub-role-perm:edit",
        "dept-create" => "pub-dept:add", "dept-update" or "dept-move" or "dept-leader" or "dept-order-mapping" or "dept-standalone-mapping" => "pub-dept:edit",
        "dept-delete" => "pub-dept:delete", _ => throw Error(400,"IAM_OPERATION_KIND_INVALID")
    };
    public static IamAdministrationExceptionV1 Error(int status,string code) => new(status,code);
    private Task<OperationRow?> Operation(Guid id,CancellationToken ct) => db.Database.SqlQuery<OperationRow>($"SELECT actor_id AS \"ActorId\",kind AS \"Kind\",state AS \"State\",request_protected AS \"RequestProtected\",result_json AS \"ResultJson\" FROM cp6_authentication_v1.iam_operations WHERE tenant_id={db.CurrentTenantId} AND operation_id={id}").SingleOrDefaultAsync(ct);
    private static void RequireOwner(OperationRow row,Guid actor,string kind)
    { if (row.ActorId != actor) throw Error(403,"IAM_OPERATION_OWNER_MISMATCH"); if (row.Kind != kind) throw Error(409,"IAM_OPERATION_KIND_CONFLICT"); }
    public sealed class RevisionRow { public string Key { get; set; }=""; public Guid Revision { get; set; } }
    public sealed class OperationRow { public Guid ActorId { get; set; } public string Kind { get; set; }=""; public string State { get; set; }=""; public string? RequestProtected { get; set; } public string ResultJson { get; set; }=""; }
}
