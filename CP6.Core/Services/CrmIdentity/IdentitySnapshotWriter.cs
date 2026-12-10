using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Sys;
using CP6.Platform.EntityFramework;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.CrmIdentity;

/// <summary>All writes, including priority enqueue, enlist in the caller's business transaction.</summary>
public sealed class IdentitySnapshotWriter(CP6Context db, CrmIdentityRuntime runtime)
{
    public async Task WriteCapturedAsync(IdentityChangeCapture capture, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        foreach (var (tenant, aggregate) in capture.Targets.OrderBy(x => x.Tenant).ThenBy(x => x.Aggregate, StringComparer.Ordinal))
            await WriteCurrentCoreAsync(tenant, aggregate, capture.FieldPolicyRevisions.Contains((tenant, aggregate)), cancellationToken).ConfigureAwait(false);
        foreach (var tenant in capture.DisabledTenants.Order())
            await RevokeTenantTokensAsync(tenant, cancellationToken).ConfigureAwait(false);
        foreach (var (tenant, user) in capture.InvalidatedUsers.OrderBy(x => x.Tenant).ThenBy(x => x.User))
            if (!capture.DisabledTenants.Contains(tenant))
                await RevokeBrowserGrantsAsync(tenant, user, null, cancellationToken).ConfigureAwait(false);
        foreach (var (tenant, user, family) in capture.RevokedFamilies.OrderBy(x => x.Tenant).ThenBy(x => x.Family))
            if (!capture.DisabledTenants.Contains(tenant) && !capture.InvalidatedUsers.Contains((tenant, user)))
                await RevokeBrowserGrantsAsync(tenant, user, family, cancellationToken).ConfigureAwait(false);
    }

    public Task WriteCurrentAsync(Guid tenant, string aggregate, CancellationToken cancellationToken = default)
        => WriteCurrentCoreAsync(tenant, aggregate, false, cancellationToken);

    // 由批准事务核对原来源后调用，保留仍与 Main 原事实相符的历史快照。
    internal Task WriteLegacyBootstrapAsync(Guid tenant, string aggregate, CancellationToken ct)
        => WriteCurrentCoreAsync(tenant, aggregate, false, ct, preserveExisting: true);

    internal Task AdvanceSourceBoundaryAsync(Guid tenant, CancellationToken ct)
        => WriteCurrentCoreAsync(tenant, "tenant:" + tenant.ToString("D"), true, ct);

    // Native privacy writes avoid copying old profile values into EF field-audit rows.
    internal async Task WriteInvalidatedUserAsync(Guid tenant,Guid user,CancellationToken ct)
    {
        await WriteCurrentCoreAsync(tenant,"user:"+user.ToString("D"),false,ct);
        await RevokeBrowserGrantsAsync(tenant,user,null,ct);
    }

    private async Task WriteCurrentCoreAsync(Guid tenant, string aggregate, bool forceRevision, CancellationToken cancellationToken,
        bool preserveExisting = false)
    {
        RequireTransaction();
        if (!runtime.Options.Tenants.ContainsKey(tenant)) return;
        // Acquire the aggregate/range lock before reading its final business facts. A conflict rolls
        // back the entire command; versions are never allocated from a process counter.
        var previous = await LoadLockedAsync(tenant, aggregate, cancellationToken, sourceAlreadyAuthorized: preserveExisting).ConfigureAwait(false);
        object data;
        string type;
        bool deleted;
        if (aggregate == $"tenant:{tenant:D}")
        {
            var row = await db.Sys_Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tenant, cancellationToken).ConfigureAwait(false);
            data = new TenantIdentityData(tenant, row?.Enable == true, 0, Utc(row?.ExpireDate));
            type = IdentityEventContracts.TenantChanged;
            deleted = row is null;
        }
        else if (aggregate.StartsWith("user:", StringComparison.Ordinal) && Guid.TryParseExact(aggregate[5..], "D", out var userId))
        {
            var row = await db.Sys_Users.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.TenantId == tenant && x.Id == userId, cancellationToken).ConfigureAwait(false);
            var roles = await db.Sys_UserRoles.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.TenantId == tenant && x.UserId == userId).Select(x => x.RoleId).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (row?.RoleId is int primary) roles.Add(primary);
            data = new UserIdentityData(tenant, userId, row?.DeptId, row?.Enable == true, 0,
                row is null ? [] : roles.Distinct().Order().Select(IdentityEventContracts.RoleSubject).ToArray(), row?.ManagerId,
                row?.AuthenticationEpoch ?? Guid.Empty, row?.MustChangePassword == true, Utc(row?.PasswordChangedAt),
                runtime.Options.PasswordMaxAgeDays > 0 ? Utc(row?.PasswordChangedAt?.AddDays(runtime.Options.PasswordMaxAgeDays)) : null,
                Utc(row?.LockedUntil));
            type = previous?.EventType == IdentityEventContracts.UserChangedV2 || row is not null && roles.Any(r => r <= 0)
                ? IdentityEventContracts.UserChangedV2 : IdentityEventContracts.UserChanged;
            deleted = row is null;
        }
        else if (aggregate.StartsWith("department:", StringComparison.Ordinal) && Guid.TryParseExact(aggregate[11..], "D", out var departmentId))
        {
            var row = await db.Sys_Depts.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.TenantId == tenant && x.Id == departmentId, cancellationToken).ConfigureAwait(false);
            data = new DepartmentIdentityData(tenant, departmentId, row?.ParentId, row?.Path ?? $"/{departmentId:D}/",
                row?.Enable == true, 0, row?.LeaderId);
            type = IdentityEventContracts.DepartmentChanged;
            deleted = row is null;
        }
        else if (aggregate.StartsWith("permission:", StringComparison.Ordinal) && IdentityEventContracts.TryRoleSubject(aggregate[11..], out var roleId))
        {
            if (previous?.EventType == IdentityEventContracts.PermissionChangedV3)
                await CP6.Core.Services.Sys.IamInquiryScopeAdministrationV1.CheckReadyAsync(db, cancellationToken).ConfigureAwait(false);
            var permission = await IdentityPermissionSnapshot.ReadAsync(db, tenant, roleId, cancellationToken).ConfigureAwait(false);
            var scopes = db.Database.IsNpgsql()
                ? await CP6.Core.Services.Sys.IamInquiryScopeAdministrationV1.ReadSourceAsync(db, tenant, roleId, cancellationToken).ConfigureAwait(false)
                : [];
            data = permission;
            type = roleId <= 0 || previous?.EventType == IdentityEventContracts.PermissionChangedV2
                ? IdentityEventContracts.PermissionChangedV2 : IdentityEventContracts.PermissionChanged;
            if (scopes.Length > 0 || previous?.EventType == IdentityEventContracts.PermissionChangedV3)
            {
                type = IdentityEventContracts.PermissionChangedV3;
                data = new PermissionIdentityDataV3(tenant, permission.SubjectId, permission.Enabled, 0,
                    permission.Grants, permission.Enabled ? scopes : []);
            }
            deleted = !await db.Sys_Roles.IgnoreQueryFilters().AnyAsync(x => x.TenantId == tenant && x.RoleId == roleId, cancellationToken).ConfigureAwait(false);
        }
        else throw new InvalidOperationException("C02_UNKNOWN_IDENTITY_AGGREGATE");
        await WriteDataAsync(tenant, aggregate, type, data, deleted, previous, cancellationToken, forceRevision, preserveExisting).ConfigureAwait(false);
    }

    internal async Task WriteServicePrincipalAsync(ServicePrincipalIdentityData data, bool deleted, CancellationToken ct)
    {
        RequireTransaction();
        if (!db.Database.IsNpgsql() || !runtime.Options.Tenants.ContainsKey(data.TenantId))
            throw new InvalidOperationException("C02_SERVICE_SOURCE_UNAVAILABLE");
        var type = data.SourceProfile switch
        {
            "cp6-inquiry-service-v1" => IdentityEventContracts.ServicePrincipalChanged,
            IdentityEventContracts.AccountServiceProfile => IdentityEventContracts.AccountServicePrincipalChanged,
            _ => throw new InvalidOperationException("C02_SERVICE_SOURCE_UNAVAILABLE")
        };
        var aggregate = "service-principal:" + data.PrincipalId.ToString("D");
        var previous = await LoadLockedAsync(data.TenantId, aggregate, ct);
        if (previous is not null)
        {
            var old = JsonSerializer.Deserialize<ServicePrincipalIdentityData>(previous.PayloadJson, IdentityEventContracts.Json)!;
            if (previous.EventType != type || old.SourceProfile != data.SourceProfile)
                throw new InvalidOperationException("C02_SERVICE_SOURCE_COLLISION");
            // Compare JSON for arrays; a changed registration requires an explicit new persisted epoch/version.
            var changed = JsonSerializer.Serialize(old with { Version = 0 }, IdentityEventContracts.Json)
                != JsonSerializer.Serialize(data with { Version = 0 }, IdentityEventContracts.Json) || previous.IsDeleted != deleted;
            if (changed && data.RegistrationRevision <= old.RegistrationRevision)
                throw new InvalidOperationException("C02_SERVICE_REGISTRATION_REVISION_STALE");
            if (changed && !deleted && (old.RegistrationVersion == data.RegistrationVersion || old.AuthenticationEpoch == data.AuthenticationEpoch))
                throw new InvalidOperationException("C02_SERVICE_REGISTRATION_REQUIRES_NEW_EPOCH_AND_VERSION");
        }
        await WriteDataAsync(data.TenantId, aggregate, type, data, deleted, previous, ct);
    }

    public async Task RevokeTokenAsync(Guid tenant, string jti, string subject, DateTimeOffset expiry,
        CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        if (!runtime.Options.Tenants.ContainsKey(tenant)) return;
        var aggregate = IdentityEventContracts.TokenAggregate(runtime.Options.Issuer, jti);
        var previous = await LoadLockedAsync(tenant, aggregate, cancellationToken).ConfigureAwait(false);
        var type = previous?.EventType == IdentityEventContracts.TokenRevokedV2
            || IdentityEventContracts.TryRoleSubject(subject, out var role) && role <= 0
            ? IdentityEventContracts.TokenRevokedV2 : IdentityEventContracts.TokenRevoked;
        await WriteDataAsync(tenant, aggregate, type,
            new TokenRevokedIdentityData(tenant, runtime.Options.Issuer, jti, subject, expiry, 0),
            false, previous, cancellationToken).ConfigureAwait(false);
    }

    public async Task RevokeTenantTokensAsync(Guid tenant, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        if (!runtime.Options.Tenants.ContainsKey(tenant)) return;
        await RevokeBrowserGrantsAsync(tenant, null, null, cancellationToken).ConfigureAwait(false);
        var sql = db.Database.IsNpgsql() ? """
            UPDATE crm_identity."ServiceToken" SET "RevokedAtUtc"=clock_timestamp()
            WHERE "TenantId"=@tenant AND "Issuer"=CAST(@issuer AS bpchar) AND "RevokedAtUtc" IS NULL
            RETURNING "Jti", "ClientId", "ExpiresAtUtc"
            """ : """
            UPDATE crm_identity.ServiceToken SET RevokedAtUtc=SYSUTCDATETIME()
            OUTPUT inserted.Jti, inserted.ClientId, inserted.ExpiresAtUtc
            WHERE TenantId=@tenant AND Issuer=@issuer AND RevokedAtUtc IS NULL
            """;
        var command = new CommandDefinition(sql, new { tenant, issuer = runtime.Options.Issuer },
            db.Database.CurrentTransaction!.GetDbTransaction(), cancellationToken: cancellationToken);
        var tokens = await db.Database.GetDbConnection().QueryAsync<RevokedServiceToken>(command).ConfigureAwait(false);
        foreach (var token in tokens.OrderBy(x => x.Jti, StringComparer.Ordinal))
            await RevokeTokenAsync(tenant, token.Jti, "service:" + token.ClientId, token.ExpiresAtUtc, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteDataAsync(Guid tenant, string aggregate, string type, object value, bool deleted,
        CrmIdentitySnapshot? previous, CancellationToken cancellationToken, bool forceRevision = false, bool preserveExisting = false)
    {
        var data = JsonSerializer.SerializeToNode(value, value.GetType(), IdentityEventContracts.Json)!.AsObject();
        data["deleted"] = deleted;
        data["version"] = previous?.Version ?? 0;
        var comparable = data.ToJsonString(IdentityEventContracts.Json);
        if (!forceRevision && previous is not null && previous.IsDeleted == deleted && previous.EventType == type &&
            previous.PayloadSha256 == IdentityEventContracts.Hash(Encoding.UTF8.GetBytes(comparable))) return;
        if (preserveExisting && previous is not null)
        {
            if (previous.IsDeleted == deleted && previous.EventType == type &&
                JsonNode.DeepEquals(JsonNode.Parse(previous.PayloadJson), data)) return;
            throw new IdentityReadException("C02_SOURCE_LEGACY_SNAPSHOT_CHANGED");
        }
        var version = checked((previous?.Version ?? 0) + 1);
        data["version"] = version;
        var payload = data.ToJsonString(IdentityEventContracts.Json);
        var command = Guid.NewGuid().ToString("N");
        var envelope = IdentityEventContracts.Create(tenant, aggregate, version, type, data,
            runtime.Options.Tenants[tenant], command, command, runtime.Clock);
        if (!runtime.Validator.Validate(envelope).IsValid) throw new InvalidOperationException("C02_IDENTITY_CONTRACT_INVALID");
        var payloadHash = IdentityEventContracts.Hash(Encoding.UTF8.GetBytes(payload));
        if (db.Database.IsNpgsql() && previous is not null && value is DepartmentIdentityData department)
        {
            if (db.CaptureCrmDepartmentSeal is { } captureDepartment)
                captureDepartment(tenant, new CrmDepartmentSealAdvanceV1(department.DeptId, version, previous.PayloadSha256, payloadHash));
            else if (runtime.InquiryFence is { } departmentFence && departmentFence.IsRegistered(tenant))
            {
                if (await IamCrmDepartmentSealV1.ConflictsAsync(db, tenant, [department.DeptId], cancellationToken).ConfigureAwait(false))
                    throw IamAdministrationV1.Error(409, "IAM_CRM_DEPARTMENT_SEAL_PENDING");
                await departmentFence.AdvanceDepartmentAsync(tenant, department.DeptId, version, cancellationToken).ConfigureAwait(false);
            }
        }
        if (db.Database.IsNpgsql() && runtime.InquiryFence is { } fence)
        {
            var role = IdentityEventContracts.IsPermissionChanged(type);
            var userSource = IdentityEventContracts.IsUserChanged(type);
            var versionedSource = role || userSource || IdentityEventContracts.IsServicePrincipal(type);
            var browserRevocation = IdentityEventContracts.IsTokenRevoked(type) &&
                data["subjectId"]!.GetValue<string>().StartsWith("user:", StringComparison.Ordinal);
            if (role && previous is not null && fence.IsRegistered(tenant))
            {
                if (db.WriteCrmRoleSealAsync is { } writeSeal)
                {
                    var sealVersion = new CrmRoleSealVersionV1(previous.Version, previous.EventType, previous.PayloadSha256,
                        type, IdentityEventContracts.Hash(Encoding.UTF8.GetBytes(payload)));
                    var removedScopes = previous.EventType == IdentityEventContracts.PermissionChangedV3 && value is PermissionIdentityDataV3 roleData
                        ? JsonSerializer.Deserialize<PermissionIdentityDataV3>(previous.PayloadJson, IdentityEventContracts.Json)!
                            .SiteFormScopes.Except(roleData.SiteFormScopes).ToArray() : null;
                    await writeSeal(tenant, aggregate, sealVersion, removedScopes, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    if (IdentityEventContracts.TryRoleSubject(aggregate[11..], out var roleId) &&
                        await IamCrmRoleSealV1.ReadAsync(db, tenant, Guid.Empty, cancellationToken, roleId).ConfigureAwait(false) is not null)
                        throw IamAdministrationV1.Error(409, "IAM_CRM_ROLE_SEAL_PENDING");
                    await fence.AdvanceIdentityAsync(tenant, aggregate, version, role: true, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (fence.IsRegistered(tenant) && db.CaptureCrmUserSeal is { } captureUser &&
                     (browserRevocation || userSource && previous is not null))
            {
                var (subject, intent) = value switch
                {
                    UserIdentityData user => (user.UserId, db.CaptureExactCrmUserSeal ? payload : UserSealIntent(data)),
                    TokenRevokedIdentityData token => (Guid.Parse(token.SubjectId[5..]), payload),
                    _ => throw new InvalidOperationException("C02_USER_SEAL_SOURCE_INVALID"),
                };
                captureUser(tenant, subject, new CrmUserSealAdvanceV1(aggregate, version, previous?.EventType,
                    previous?.PayloadSha256, type, IdentityEventContracts.Hash(Encoding.UTF8.GetBytes(intent))));
            }
            else if (browserRevocation || previous is not null && versionedSource)
            {
                if (userSource && fence.IsRegistered(tenant) && await IamCrmUserSealV1.ExistsAsync(
                        db, tenant, ((UserIdentityData)value).UserId, cancellationToken).ConfigureAwait(false))
                    throw IamAdministrationV1.Error(409, "IAM_CRM_USER_SEAL_PENDING");
                await fence.AdvanceIdentityAsync(tenant, aggregate, version, role, cancellationToken).ConfigureAwait(false);
            }
            if (previous is { IsDeleted: false } && value is TenantIdentityData { Enabled: true } currentTenant)
            {
                var oldTenant = JsonSerializer.Deserialize<TenantIdentityData>(previous.PayloadJson, IdentityEventContracts.Json)!;
                if (oldTenant.Enabled && oldTenant.ExpiresAtUtc != currentTenant.ExpiresAtUtc)
                    await fence.AdvanceDeadlineAsync(tenant, version, cancellationToken).ConfigureAwait(false);
            }
        }
        var snapshot = previous ?? new CrmIdentitySnapshot { TenantId = tenant, AggregateId = aggregate };
        snapshot.Version = version;
        snapshot.EventType = type;
        snapshot.PayloadJson = payload;
        snapshot.PayloadSha256 = payloadHash;
        snapshot.IsDeleted = deleted;
        snapshot.UpdatedAtUtc = runtime.Clock.GetUtcNow();
        if (previous is null) db.CrmIdentitySnapshots.Add(snapshot);

        var priority = IdentityEventContracts.IsTokenRevoked(type) || data["enabled"]?.GetValue<bool>() == false;
        if (!priority)
        {
            new Cp6OutboxStore<CP6Context>(db, runtime.Validator, runtime.Clock).Enqueue(envelope);
            return;
        }
        await using var queue = await DatabaseSharedContext.CreateAsync<IdentityMessagingContext>(db,
            DatabaseContextKind.IdentityPriority, options => new(options), cancellationToken).ConfigureAwait(false);
        new Cp6OutboxStore<IdentityMessagingContext>(queue, runtime.Validator, runtime.Clock).Enqueue(envelope);
        await queue.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string UserSealIntent(JsonObject data)
    {
        // The original protected IAM command and predecessor identify the credential change.
        // Compare the stable projection without replaying a preview's epoch or password timestamps.
        var intent = (JsonObject)data.DeepClone();
        intent.Remove("authenticationEpoch");
        intent.Remove("validAfterUtc");
        intent.Remove("passwordExpiresAtUtc");
        return intent.ToJsonString(IdentityEventContracts.Json);
    }

    private async Task<CrmIdentitySnapshot?> LoadLockedAsync(Guid tenant, string aggregate, CancellationToken cancellationToken,
        bool sourceAlreadyAuthorized = false)
    {
        if (db.Database.IsNpgsql())
        {
            if (CP6.Core.Persistence.Tenancy.ServiceRevocationTransaction.TryGet(db, out _))
                await IdentitySourceAuthorityV1.RequireCurrentAsync(db, runtime, tenant, cancellationToken);
            else if (!sourceAlreadyAuthorized) await IdentitySourceAuthorityV1.RequireWriterAsync(db, runtime, tenant, cancellationToken);
            if (CP6.Core.Persistence.Tenancy.ServiceRevocationTransaction.TryGet(db, out var managed))
                await managed.AcquireSnapshotLockAsync(db, $"cp6:c02:snapshot:{tenant:N}:{aggregate}", cancellationToken).ConfigureAwait(false);
            // FOR UPDATE cannot lock a missing row. The transaction resource also protects the
            // first version, and must be acquired even when this context already tracks the row.
            else if (!await DatabaseResourceLocks.TryAcquireTransactionAsync(db,
                    $"cp6:c02:snapshot:{tenant:N}:{aggregate}", 30_000, cancellationToken).ConfigureAwait(false))
                throw new TimeoutException("C02_SNAPSHOT_LOCK_TIMEOUT");
        }
        var tracked = db.CrmIdentitySnapshots.Local.SingleOrDefault(x => x.TenantId == tenant && x.AggregateId == aggregate);
        var snapshots = db.Database.IsNpgsql()
            ? db.CrmIdentitySnapshots.FromSqlInterpolated($"""
                SELECT * FROM crm_identity."Snapshot"
                WHERE "TenantId"={tenant} AND "AggregateId"=CAST({aggregate} AS bpchar) FOR UPDATE
                """)
            : db.CrmIdentitySnapshots.FromSqlInterpolated($"SELECT * FROM crm_identity.Snapshot WITH (UPDLOCK,HOLDLOCK) WHERE TenantId={tenant} AND AggregateId={aggregate}");
        // A tracked query would resolve to the old instance even after acquiring the lock.
        // Compare/deduplicate against the locked database version, including its concurrency token.
        var current = await snapshots.AsNoTracking().SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (tracked is null)
        {
            if (current is not null) db.CrmIdentitySnapshots.Attach(current);
            return current;
        }

        var entry = db.Entry(tracked);
        if (entry.State == EntityState.Unchanged)
        {
            if (current is null) { entry.State = EntityState.Detached; return null; }
            entry.CurrentValues.SetValues(current);
            entry.OriginalValues.SetValues(current);
            entry.State = EntityState.Unchanged;
            return tracked;
        }

        // Repeated writes before SaveChanges may already have staged a version in this transaction.
        // Preserve that work only while its original stored version still matches the locked row.
        if (entry.State == EntityState.Added && current is null) return tracked;
        if (entry.State == EntityState.Modified && current is not null &&
            entry.OriginalValues.GetValue<int>(nameof(CrmIdentitySnapshot.Version)) == current.Version &&
            entry.OriginalValues.GetValue<byte[]>(nameof(CrmIdentitySnapshot.RowVersion)).SequenceEqual(current.RowVersion))
            return tracked;
        throw new DbUpdateConcurrencyException("C02_SNAPSHOT_TRACKING_CONFLICT");
    }

    private async Task RevokeBrowserGrantsAsync(Guid tenant, Guid? user, Guid? family, CancellationToken cancellationToken)
    {
        var sql = db.Database.IsNpgsql() ? """
            UPDATE public."CrmOidcGrant" g SET "Revoked"=TRUE
            WHERE g."OrganizationId"=@tenant
              AND (CAST(@user AS uuid) IS NULL OR g."SubjectId"=CAST(@user AS uuid)) AND g."Revoked"=FALSE
              AND (CAST(@family AS uuid) IS NULL OR EXISTS (SELECT 1 FROM public."Sys_RefreshTokens" r
                WHERE r."BrowserSessionId"=CAST(@family AS uuid) AND r."UserId"=g."SubjectId" AND r."TenantId"=g."OrganizationId"
                  AND r."TokenHash" COLLATE "C"=g."SourceRefreshHash"))
            RETURNING g."Id", g."SubjectId", g."OrganizationId", g."AccessExpiresAtUtc"
            """ : """
            UPDATE g SET Revoked=1
            OUTPUT inserted.Id, inserted.SubjectId, inserted.OrganizationId, inserted.AccessExpiresAtUtc
            FROM dbo.CrmOidcGrant g
            WHERE g.OrganizationId=@tenant AND (@user IS NULL OR g.SubjectId=@user) AND g.Revoked=0
              AND (@family IS NULL OR EXISTS (SELECT 1 FROM dbo.Sys_RefreshTokens r
                WHERE r.BrowserSessionId=@family AND r.UserId=g.SubjectId AND r.TenantId=g.OrganizationId
                  AND r.TokenHash COLLATE Latin1_General_100_BIN2=g.SourceRefreshHash))
            """;
        var command = new CommandDefinition(sql, new { tenant, user, family }, db.Database.CurrentTransaction!.GetDbTransaction(),
            cancellationToken: cancellationToken);
        var grants = await db.Database.GetDbConnection().QueryAsync<RevokedGrant>(command).ConfigureAwait(false);
        foreach (var grant in grants.OrderBy(x => x.Id))
            await RevokeTokenAsync(grant.OrganizationId, grant.Id.ToString("D"), $"user:{grant.SubjectId:D}",
                new DateTimeOffset(DateTime.SpecifyKind(grant.AccessExpiresAtUtc, DateTimeKind.Utc)), cancellationToken).ConfigureAwait(false);
    }

    private void RequireTransaction()
    {
        if ((!db.Database.IsSqlServer() && !db.Database.IsNpgsql()) || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("C02_REQUIRES_CALLER_SQL_TRANSACTION");
    }

    private static DateTimeOffset? Utc(DateTime? value) => value is DateTime date ? new DateTimeOffset(date).ToUniversalTime() : null;
    private sealed class RevokedGrant
    {
        public Guid Id { get; set; }
        public Guid SubjectId { get; set; }
        public Guid OrganizationId { get; set; }
        public DateTime AccessExpiresAtUtc { get; set; }
    }
    private sealed class RevokedServiceToken
    {
        public string Jti { get; set; } = "";
        public string ClientId { get; set; } = "";
        public DateTimeOffset ExpiresAtUtc { get; set; }
    }
}
