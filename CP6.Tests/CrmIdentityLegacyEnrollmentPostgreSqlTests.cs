using System.Data;
using System.Net;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.CrmIdentity;
using CP6.Core.Services.Platform;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task CrmIdentityLegacy_replays_unchanged_fresh_and_registered_contracts()
    {
        await using var administrator = await TenantManagementSeed();
        var tenant = Guid.Parse("2bfd1239-71fd-489b-a969-c723b2c9c61a");
        await using var db = server.Context(new TenantContext { CurrentTenantId = tenant });
        db.Sys_Tenants.Add(new() { Id = tenant, TenantCode = "legacy-comparison", TenantName = "隔离主线对照", Enable = true });
        await db.SaveChangesAsync();
        var runtime = SourceRuntimeFor(tenant);
        var source = runtime.Options.SourceBindings[tenant];
        runtime.Options.RequireSourceRegistration = true;
        await new IdentityBootstrapService(db, runtime).InitializeAsync(tenant);
        var page = await new IdentitySnapshotReader(db, runtime, new EphemeralDataProtectionProvider()).ReadVersionsAsync(tenant, null);
        Assert.Single(page.Items);

        await using var host = await AuthenticationApiProcess.Start(db.Database.GetConnectionString()!,
            LegacySourceEnvironment(tenant, source), allowAutoRedirect: false);
        var cookies = await Login(host, administrator);
        var path = $"api/platform/tenant/{tenant:D}/identity-source-v1";
        using var current = await host.Send(OperationsRequest(cookies, HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        var currentBytes = await current.Content.ReadAsByteArrayAsync();
        var hash = IdentityEventContracts.Hash(JsonSerializer.SerializeToUtf8Bytes(source, IdentityEventContracts.Json));
        var sameSource = new IdentitySourceCommandV1("主线对照/旧发布", "0", hash, source, "隔离模拟批准",
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero),
            0, "REAUTHENTICATE_ALL", "KEEP_EXISTING_STORAGE");
        using var unchanged = await host.Send(OperationsRequest(cookies, HttpMethod.Post, path + "/commands", sameSource));
        Assert.Equal(HttpStatusCode.Conflict, unchanged.StatusCode);
        var malformed = JsonSerializer.SerializeToNode(sameSource, IdentityEventContracts.Json)!.AsObject();
        malformed["legacyEnrollment"] = true;
        using var extra = await host.Send(OperationsRequest(cookies, HttpMethod.Post, path + "/commands", malformed));
        Assert.Equal(HttpStatusCode.BadRequest, extra.StatusCode);
        if (Environment.GetEnvironmentVariable("CP6_WP0205C_COMPARE_OUTPUT") is { } output)
        {
            await File.WriteAllBytesAsync(Path.Combine(output, "fresh-directory.json"), JsonSerializer.SerializeToUtf8Bytes(page, IdentityEventContracts.Json));
            await File.WriteAllBytesAsync(Path.Combine(output, "registered-current.json"), currentBytes);
            await File.WriteAllBytesAsync(Path.Combine(output, "registered-same-source.json"), await unchanged.Content.ReadAsByteArrayAsync());
            await File.WriteAllBytesAsync(Path.Combine(output, "closed-dto-extra-field.json"), await extra.Content.ReadAsByteArrayAsync());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task CrmIdentityLegacy_original_source_can_be_approved_over_native_http_and_replayed()
    {
        await using var administrator = await TenantManagementSeed();
        var runtime = SourceRuntimeFor(administrator.Tenant);
        var source = runtime.Options.SourceBindings[administrator.Tenant];
        var original = await LegacySnapshotsWithoutBootstrap(administrator.Db, runtime, administrator.Tenant);
        administrator.Db.Sys_Roles.Add(new() { TenantId = administrator.Tenant, RoleId = 1738, RoleName = "待首次投影角色", Enable = true });
        await administrator.Db.SaveChangesAsync();
        var approval = "隔离模拟原来源批准/" + administrator.Tenant.ToString("N");
        var proofSchemaPresent = await administrator.Db.Database.SqlQueryRaw<bool>(
            "SELECT to_regclass('cp6_identity_legacy_v1.legacy_source_evidence') IS NOT NULL AS \"Value\"").SingleAsync();
        Assert.True(proofSchemaPresent);
        await ArchiveSimulatedLegacySource(administrator.Db, source, approval, original);

        await using var host = await AuthenticationApiProcess.Start(administrator.Db.Database.GetConnectionString()!,
            LegacySourceEnvironment(administrator.Tenant, source), allowAutoRedirect: false);
        var cookies = await Login(host, administrator);
        var path = $"api/platform/tenant/{administrator.Tenant:D}/identity-source-v1/legacy-enrollment";
        var command = LegacyEnrollmentCommand(source, "历史首次接纳/原键", approval);
        using var csrf = await host.Send(OperationsRequest(cookies, HttpMethod.Post, path, command, false));
        Assert.Equal(HttpStatusCode.Forbidden, csrf.StatusCode);
        using var response = await host.Send(OperationsRequest(cookies, HttpMethod.Post, path, command));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var receipt = await response.Content.ReadAsByteArrayAsync();
        using var json = JsonDocument.Parse(receipt);
        Assert.Equal("identity-source-legacy-enrollment-v1", json.RootElement.GetProperty("contract").GetString());
        Assert.Equal(administrator.User, json.RootElement.GetProperty("approvedBy").GetGuid());
        Assert.Equal(administrator.Tenant, json.RootElement.GetProperty("approvedByTenant").GetGuid());
        Assert.Equal("0", json.RootElement.GetProperty("revision").GetString());

        var uppercase = JsonSerializer.SerializeToNode(command, IdentityEventContracts.Json)!.AsObject();
        uppercase["source"]!["tenantId"] = administrator.Tenant.ToString("D").ToUpperInvariant();
        using var repeated = await host.Send(OperationsRequest(cookies, HttpMethod.Post,
            path.Replace(administrator.Tenant.ToString("D"), administrator.Tenant.ToString("D").ToUpperInvariant(), StringComparison.Ordinal), uppercase));
        using var recovered = await host.Send(OperationsRequest(cookies, HttpMethod.Post, path + "/read", new { command.OperationRef }));
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(receipt, await repeated.Content.ReadAsByteArrayAsync());
        Assert.Equal(receipt, await recovered.Content.ReadAsByteArrayAsync());
        const string newAggregate = "permission:role:1738";
        var after = await LegacyOriginals(administrator.Db, administrator.Tenant);
        Assert.Single(after, fact => fact.Item.AggregateId == newAggregate && fact.Item.Version == 1);
        Assert.Equal(original, after.Where(fact => fact.Item.AggregateId != newAggregate).ToArray());

        runtime.Options.RequireSourceRegistration = true;
        var reader = new IdentitySnapshotReader(administrator.Db, runtime, new EphemeralDataProtectionProvider());
        var page = await reader.ReadVersionsAsync(administrator.Tenant, null);
        Assert.Equal(original.Length + 1, page.Items.Length);
        Assert.Contains(page.Items, item => item.AggregateId == newAggregate);

        await using var backup = await TenantManagementSeed();
        var query = new { command.OperationRef };
        using var missingKey = await host.Send(OperationsRequest(cookies, HttpMethod.Post, path + "/read",
            new { OperationRef = "隔离缺少原键" }));
        using var missingTenant = await host.Send(OperationsRequest(cookies, HttpMethod.Post,
            path.Replace(administrator.Tenant.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal) + "/read", query));
        using var missingApproval = await host.Send(OperationsRequest(cookies, HttpMethod.Post, path,
            command with { OperationRef = "隔离缺少批准", OwnerApprovalRef = "缺少历史批准" }));
        await administrator.Db.Sys_Users.Where(x => x.Id == administrator.User).ExecuteUpdateAsync(x => x.SetProperty(u => u.IsPlatformAdmin, false));
        var currentCookies = await Login(host, administrator);
        using var revoked = await host.Send(OperationsRequest(currentCookies, HttpMethod.Post, path + "/read", query));
        using var revokedConflict = await host.Send(OperationsRequest(currentCookies, HttpMethod.Post, path,
            command with { ApprovalValidUntilUtc = command.ApprovalValidUntilUtc.AddMinutes(1) }));
        var missing = await missingKey.Content.ReadAsByteArrayAsync();
        Assert.NotEmpty(missing);
        foreach (var denial in new[] { missingKey, missingTenant, missingApproval, revoked, revokedConflict })
        {
            Assert.Equal(HttpStatusCode.NotFound, denial.StatusCode);
            Assert.Equal(missing, await denial.Content.ReadAsByteArrayAsync());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task CrmIdentityLegacy_only_committed_evidence_and_bootstrap_are_visible_and_rollback_leaves_no_receipt()
    {
        await using var administrator = await TenantManagementSeed();
        var tenant = administrator.Tenant;
        var runtime = SourceRuntimeFor(tenant);
        var source = runtime.Options.SourceBindings[tenant];
        var original = await LegacySnapshotsWithoutBootstrap(administrator.Db, runtime, tenant);
        runtime.Options.RequireSourceRegistration = true;
        var command = LegacyEnrollmentCommand(source, "隔离回滚/原键", "隔离模拟原件/提交前");
        await using var readerDb = server.Context(new TenantContext { CurrentTenantId = tenant });
        await using (var archiveTransaction = await administrator.Db.Database.BeginTransactionAsync())
        {
            await ArchiveSimulatedLegacySource(administrator.Db, source, command.OwnerApprovalRef, original);
            Assert.Equal("C02_SOURCE_INDEPENDENT_CONTEXT_REQUIRED",
                (await Assert.ThrowsAsync<TenantManagementExceptionV1>(() => SourceOwner(administrator.Db, runtime, administrator)
                    .EnrollLegacyAsync(tenant, command, SourceSession(administrator)))).Message);
            Assert.Equal(IdentitySourceAdministrationV1.LegacyNotFoundCode,
                (await Assert.ThrowsAsync<TenantManagementExceptionV1>(() => SourceOwner(readerDb, runtime, administrator)
                    .EnrollLegacyAsync(tenant, command, SourceSession(administrator)))).Message);
            await archiveTransaction.CommitAsync();
        }

        await using (var writerDb = server.Context(new TenantContext { CurrentTenantId = tenant }))
        {
            var completed = false;
            var session = new TenantManagementSessionV1(_ => Task.FromResult(administrator.User), async _ =>
            {
                Assert.Equal((1, 1, 1), await LegacyState(writerDb, tenant));
                Assert.Equal((0, 0, 0), await LegacyState(readerDb, tenant));
                var reader = new IdentitySnapshotReader(readerDb, runtime, new EphemeralDataProtectionProvider());
                Assert.Equal("C02_SOURCE_ENROLLMENT_REQUIRED", (await Assert.ThrowsAsync<IdentityReadException>(() =>
                    reader.ReadVersionsAsync(tenant, null))).Message);
                completed = true;
                throw new InvalidOperationException("隔离最终决定回滚");
            });
            Assert.Equal("隔离最终决定回滚", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SourceOwner(writerDb, runtime, administrator).EnrollLegacyAsync(tenant, command, session))).Message);
            Assert.True(completed);
        }
        Assert.Equal((0, 0, 0), await LegacyState(readerDb, tenant));
        Assert.Equal(original, await LegacyOriginals(readerDb, tenant));
        var owner = SourceOwner(readerDb, runtime, administrator);
        Assert.Equal(IdentitySourceAdministrationV1.LegacyNotFoundCode,
            (await Assert.ThrowsAsync<TenantManagementExceptionV1>(() => owner.OriginalLegacyAsync(tenant, command.OperationRef, SourceSession(administrator)))).Message);
        var applied = await owner.EnrollLegacyAsync(tenant, command, SourceSession(administrator));
        Assert.Equal(applied, await owner.OriginalLegacyAsync(tenant, command.OperationRef, SourceSession(administrator)));
    }

    [TenantManagementPostgresTheory]
    [InlineData(false, "C02_SOURCE_NOT_APPROVED")]
    [InlineData(true, "C02_SOURCE_LEGACY_EVIDENCE_MISMATCH")]
    public async Task CrmIdentityLegacy_incomplete_or_unrelated_historical_archive_cannot_open_directory(bool completeBinding, string expected)
    {
        await using var administrator = await TenantManagementSeed();
        var tenant = administrator.Tenant;
        var runtime = SourceRuntimeFor(tenant);
        var source = runtime.Options.SourceBindings[tenant];
        var originals = await LegacySnapshotsWithoutBootstrap(administrator.Db, runtime, tenant);
        var command = LegacyEnrollmentCommand(source, "隔离原件缺项/原键", "隔离模拟历史/缺项/" + tenant.ToString("N"));
        var archivedBinding = JsonSerializer.SerializeToNode(source, IdentityEventContracts.Json)!.AsObject();
        if (!completeBinding) archivedBinding.Remove("readerClientIds");
        var archivedItems = completeBinding ? originals.Skip(1).ToArray() : originals;
        await ArchiveSimulatedLegacySource(administrator.Db, source, command.OwnerApprovalRef, archivedItems,
            JsonSerializer.SerializeToUtf8Bytes(archivedBinding, IdentityEventContracts.Json));
        var owner = SourceOwner(administrator.Db, runtime, administrator);
        Assert.Equal(expected, (await Assert.ThrowsAsync<TenantManagementExceptionV1>(() =>
            owner.EnrollLegacyAsync(tenant, command, SourceSession(administrator)))).Message);
        Assert.Equal((0, 0, 0), await LegacyState(administrator.Db, tenant));
        Assert.Equal(originals, await LegacyOriginals(administrator.Db, tenant));

        var corrected = command with { OperationRef = "隔离追加完备原件/原键", OwnerApprovalRef = command.OwnerApprovalRef + "/完备" };
        await ArchiveSimulatedLegacySource(administrator.Db, source, corrected.OwnerApprovalRef, originals);
        var receipt = await owner.EnrollLegacyAsync(tenant, corrected, SourceSession(administrator));
        Assert.Equal(receipt, await owner.OriginalLegacyAsync(tenant, corrected.OperationRef, SourceSession(administrator)));
        Assert.Equal((1, 1, 1), await LegacyState(administrator.Db, tenant));
        Assert.Equal(originals, await LegacyOriginals(administrator.Db, tenant));
    }

    [CurrentPermissionPostgresFact]
    public async Task CrmIdentityLegacy_expiry_at_final_decision_rolls_back_registration_bootstrap_and_receipt()
    {
        await using var administrator = await TenantManagementSeed();
        var tenant = administrator.Tenant;
        var runtime = SourceRuntimeFor(tenant);
        var source = runtime.Options.SourceBindings[tenant];
        var originals = await LegacySnapshotsWithoutBootstrap(administrator.Db, runtime, tenant);
        var command = LegacyEnrollmentCommand(source, "隔离最终过期/原键", "隔离模拟批准/最终过期");
        await ArchiveSimulatedLegacySource(administrator.Db, source, command.OwnerApprovalRef, originals);
        command = command with { ApprovalValidUntilUtc = DateTimeOffset.UtcNow.AddSeconds(4) };
        var checkedAtCompletion = false;
        var session = new TenantManagementSessionV1(_ => Task.FromResult(administrator.User), async ct =>
        {
            checkedAtCompletion = true;
            var wait = command.ApprovalValidUntilUtc - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(100);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
        });
        Assert.Equal("C02_SOURCE_APPROVAL_NOT_CURRENT", (await Assert.ThrowsAsync<TenantManagementExceptionV1>(() =>
            SourceOwner(administrator.Db, runtime, administrator).EnrollLegacyAsync(tenant, command, session))).Message);
        Assert.True(checkedAtCompletion);
        Assert.Equal((0, 0, 0), await LegacyState(administrator.Db, tenant));
        Assert.Equal(originals, await LegacyOriginals(administrator.Db, tenant));
    }

    [CurrentPermissionPostgresFact]
    public async Task CrmIdentityLegacy_rejects_wrong_mapping_approval_target_predecessor_and_expired_window()
    {
        await using var administrator = await TenantManagementSeed();
        await using var other = await TenantManagementSeed();
        var tenant = administrator.Tenant;
        var runtime = SourceRuntimeFor(tenant);
        var source = runtime.Options.SourceBindings[tenant];
        var otherRuntime = SourceRuntimeFor(other.Tenant);
        var otherSource = otherRuntime.Options.SourceBindings[other.Tenant];
        var original = await LegacySnapshotsWithoutBootstrap(administrator.Db, runtime, tenant);
        var otherOriginal = await LegacySnapshotsWithoutBootstrap(other.Db, otherRuntime, other.Tenant);
        runtime.Options.Tenants.Add(other.Tenant, otherSource.Region);
        runtime.Options.SourceBindings.Add(other.Tenant, otherSource);
        var command = LegacyEnrollmentCommand(source, "隔离反例/原键", "隔离模拟批准/绑定甲");
        await ArchiveSimulatedLegacySource(administrator.Db, source, command.OwnerApprovalRef, original);
        await ArchiveSimulatedLegacySource(other.Db, otherSource, "隔离模拟批准/绑定乙", otherOriginal);
        await using var db = server.Context(new TenantContext { CurrentTenantId = tenant });
        var owner = SourceOwner(db, runtime, administrator);
        foreach (var (target, request, expected) in new[]
        {
            (other.Tenant, command, IdentitySourceAdministrationV1.LegacyNotFoundCode),
            (other.Tenant, LegacyEnrollmentCommand(otherSource, command.OperationRef, command.OwnerApprovalRef), IdentitySourceAdministrationV1.LegacyNotFoundCode),
            (tenant, command with { Source = source with { Slug = source.Slug.ToUpperInvariant() } }, "C02_SOURCE_COMMAND_INVALID"),
            (tenant, command with { Source = source with { Slug = "wrong-slug" } }, "C02_SOURCE_NOT_APPROVED"),
            (tenant, command with { Source = source with { Issuer = "https://wrong.example.test" } }, "C02_SOURCE_NOT_APPROVED"),
            (tenant, command with { Source = source with { Region = "eu" } }, "C02_SOURCE_NOT_APPROVED"),
            (tenant, command with { Source = source with { ServiceClientIds = ["wrong-client"], ReaderClientIds = ["wrong-client"] } }, "C02_SOURCE_NOT_APPROVED"),
            (tenant, command with { ExpectedRevision = "0" }, "C02_SOURCE_VERSION_CHANGED"),
            (tenant, command with { ExpectedSourceSha256 = new string('0', 64) }, "C02_SOURCE_VERSION_CHANGED"),
            (tenant, command with { EffectiveAfterUtc = DateTimeOffset.UtcNow.AddHours(-2),
                ApprovalValidUntilUtc = DateTimeOffset.UtcNow.AddHours(-1) }, "C02_SOURCE_APPROVAL_NOT_CURRENT")
        })
            Assert.Equal(expected, (await Assert.ThrowsAsync<TenantManagementExceptionV1>(() =>
                owner.EnrollLegacyAsync(target, request, SourceSession(administrator)))).Message);
        Assert.Equal((0, 0, 0), await LegacyState(db, tenant));
        Assert.Equal((0, 0, 0), await LegacyState(db, other.Tenant));
        Assert.Equal(original, await LegacyOriginals(db, tenant));
        Assert.Equal(otherOriginal, await LegacyOriginals(db, other.Tenant));
    }

    [CurrentPermissionPostgresFact]
    public async Task CrmIdentityLegacy_concurrent_approvals_have_one_effect_and_successor_keeps_original_result()
    {
        await using var administrator = await TenantManagementSeed();
        var tenant = administrator.Tenant;
        var runtime = SourceRuntimeFor(tenant);
        var source = runtime.Options.SourceBindings[tenant];
        var original = await LegacySnapshotsWithoutBootstrap(administrator.Db, runtime, tenant);
        var command = LegacyEnrollmentCommand(source, "隔离并发/甲", "隔离模拟批准/并发");
        await ArchiveSimulatedLegacySource(administrator.Db, source, command.OwnerApprovalRef, original);

        async Task<(IdentityLegacySourceCommandV1 Command, byte[]? Receipt, Exception? Failure)> Attempt(IdentityLegacySourceCommandV1 input)
        {
            await using var db = server.Context(new TenantContext { CurrentTenantId = tenant });
            byte[]? receipt = null;
            var failure = await Record.ExceptionAsync(async () =>
                receipt = await SourceOwner(db, runtime, administrator).EnrollLegacyAsync(tenant, input, SourceSession(administrator)));
            return (input, receipt, failure);
        }
        var other = command with { OperationRef = "隔离并发/乙" };
        var attempts = await Task.WhenAll(Attempt(command), Attempt(other));
        var winner = Assert.Single(attempts, attempt => attempt.Receipt is not null);
        var loser = Assert.Single(attempts, attempt => attempt.Receipt is null);
        Assert.True(loser.Failure is IdentityReadException, loser.Failure?.ToString());
        Assert.Equal("C02_SOURCE_BOOTSTRAP_ALREADY_EXISTS",
            loser.Failure!.Message);
        Assert.Equal((1, 1, 1), await LegacyState(administrator.Db, tenant));
        Assert.Equal(original, await LegacyOriginals(administrator.Db, tenant));
        var owner = SourceOwner(administrator.Db, runtime, administrator);
        Assert.Equal("C02_SOURCE_OPERATION_CONFLICT", (await Assert.ThrowsAsync<TenantManagementExceptionV1>(() =>
            owner.EnrollLegacyAsync(tenant, winner.Command with { ApprovalValidUntilUtc = command.ApprovalValidUntilUtc.AddMinutes(1) },
                SourceSession(administrator)))).Message);
        var oldReader = new IdentitySnapshotReader(administrator.Db, runtime, new EphemeralDataProtectionProvider());
        Assert.Null(await oldReader.ReadPublicationAsync(tenant, 1));
        var successor = SourceCommand(source, "隔离原发布/后继");
        var publication = await owner.PublishAsync(tenant, successor, SourceSession(administrator));
        var nextRuntime = SourceRuntime(successor.Next);
        var next = SourceOwner(administrator.Db, nextRuntime, administrator);
        Assert.Equal(winner.Receipt, await next.OriginalLegacyAsync(tenant, winner.Command.OperationRef, SourceSession(administrator)));
        var reader = new IdentitySnapshotReader(administrator.Db, nextRuntime, new EphemeralDataProtectionProvider());
        Assert.Equal(publication, await reader.ReadPublicationAsync(tenant, 1));
        Assert.Equal("C02_SOURCE_NOT_APPROVED", (await Assert.ThrowsAsync<IdentityReadException>(() =>
            oldReader.ReadVersionsAsync(tenant, null))).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task CrmIdentityLegacy_retry_uses_original_command_and_lost_commit_reply_recovers_the_committed_bytes()
    {
        await using var administrator = await TenantManagementSeed();
        var tenant = administrator.Tenant;
        var runtime = SourceRuntimeFor(tenant);
        var source = runtime.Options.SourceBindings[tenant];
        var original = await LegacySnapshotsWithoutBootstrap(administrator.Db, runtime, tenant);
        var command = LegacyEnrollmentCommand(source, "隔离提交未知/原键", "隔离模拟批准/提交未知");
        await ArchiveSimulatedLegacySource(administrator.Db, source, command.OwnerApprovalRef, original);
        var lostReply = new CommitFault { Armed = true };
        await using var db = server.Context(new TenantContext { CurrentTenantId = tenant }, null, lostReply);
        var completions = 0;
        var session = new TenantManagementSessionV1(_ => Task.FromResult(administrator.User), async ct =>
        {
            if (Interlocked.Increment(ref completions) == 1)
                await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE EXCEPTION USING ERRCODE='40001', MESSAGE='模拟隔离串行化中止'; END $$", ct);
        });
        Assert.Equal("C02_SOURCE_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<TenantManagementExceptionV1>(() =>
            SourceOwner(db, runtime, administrator).EnrollLegacyAsync(tenant, command, session))).Message);
        Assert.Equal(2, completions);
        Assert.False(lostReply.Armed);
        var recovered = SourceOwner(administrator.Db, runtime, administrator);
        var receipt = await recovered.OriginalLegacyAsync(tenant, command.OperationRef, SourceSession(administrator));
        Assert.Equal(receipt, await recovered.EnrollLegacyAsync(tenant, command, SourceSession(administrator)));
        Assert.Equal((1, 1, 1), await LegacyState(administrator.Db, tenant));
        Assert.Equal(original, await LegacyOriginals(administrator.Db, tenant));
    }

    [CurrentPermissionPostgresFact]
    public async Task CrmIdentityLegacy_bootstrap_uses_one_root_lock_and_reacquires_after_savepoint_rollback()
    {
        await using var administrator = await TenantManagementSeed();
        var tenant = administrator.Tenant;
        var runtime = SourceRuntimeFor(tenant);
        var source = runtime.Options.SourceBindings[tenant];
        var originals = await LegacySnapshotsWithoutBootstrap(administrator.Db, runtime, tenant);
        var command = LegacyEnrollmentCommand(source, "隔离共同根/原键", "隔离模拟批准/共同根");
        await ArchiveSimulatedLegacySource(administrator.Db, source, command.OwnerApprovalRef, originals);
        var lockedReads = 0;
        var sql = new CommandHook
        {
            Before = statement =>
            {
                if (statement.CommandText.Contains("""crm_identity."Bootstrap" """.TrimEnd(), StringComparison.Ordinal) &&
                    statement.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal))
                    lockedReads++;
                return Task.CompletedTask;
            }
        };
        await using var lockDb = server.Context(new TenantContext { CurrentTenantId = tenant }, null, sql);
        await using var candidateDb = server.Context(new TenantContext { CurrentTenantId = tenant });
        var root = new IdentityBootstrapService(lockDb, runtime);
        var owner = SourceOwner(candidateDb, runtime, administrator);
        await using (var transaction = await lockDb.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await transaction.CreateSavepointAsync("before_bootstrap");
            await root.RequireAbsentForLegacyAsync(tenant, default);
            Assert.Equal(1, lockedReads);
            Assert.Equal("C02_SOURCE_BOOTSTRAP_BUSY", (await Assert.ThrowsAsync<IdentityReadException>(() =>
                owner.EnrollLegacyAsync(tenant, command, SourceSession(administrator)))).Message);

            await transaction.RollbackToSavepointAsync("before_bootstrap");
            await using (var probe = await candidateDb.Database.BeginTransactionAsync())
            {
                Assert.True(await DatabaseResourceLocks.TryAcquireTransactionAsync(candidateDb, IdentityBootstrapService.OwnershipResource(tenant), 0, default));
                Assert.Equal("C02_SOURCE_BOOTSTRAP_BUSY", (await Assert.ThrowsAsync<IdentityReadException>(() =>
                    root.RequireAbsentForLegacyAsync(tenant, default))).Message);
                await probe.RollbackAsync();
            }
            await root.RequireAbsentForLegacyAsync(tenant, default);
            Assert.Equal(2, lockedReads);
            await transaction.RollbackAsync();
        }
        Assert.Equal((0, 0, 0), await LegacyState(candidateDb, tenant));
        await SourceOwner(lockDb, runtime, administrator).EnrollLegacyAsync(tenant, command, SourceSession(administrator));
        Assert.Equal(3, lockedReads);
    }

    [CurrentPermissionPostgresFact]
    public async Task CrmIdentityLegacy_forward_migration_preserves_snapshots_and_derives_only_direct_owner_acl()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261208195000_ResourceControlV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        db.Sys_Tenants.Add(new() { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "隔离前滚租户", Enable = true });
        await db.SaveChangesAsync();
        var originals = await LegacySnapshotsWithoutBootstrap(db, SourceRuntimeFor(tenant), tenant);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp0205c_publication_group NOLOGIN;
            CREATE ROLE wp0205c_publication_member LOGIN;
            CREATE ROLE wp0205c_version_only NOLOGIN;
            GRANT wp0205c_publication_group TO wp0205c_publication_member;
            GRANT USAGE ON SCHEMA cp6_identity_source_v1 TO wp0205c_publication_group, wp0205c_version_only;
            GRANT SELECT,INSERT ON cp6_identity_source_v1.publications TO wp0205c_publication_group;
            GRANT SELECT ON cp6_identity_source_v1.registrations TO wp0205c_version_only;
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO wp0205c_publication_member;
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO wp0205c_publication_member;
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO wp0205c_publication_member;
            """);
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(originals, await LegacyOriginals(db, tenant));
        Assert.Equal((0, 0, 0), await LegacyState(db, tenant));
        var source = SourceRuntimeFor(tenant).Options.SourceBindings[tenant];
        const string approval = "隔离模拟原件/前滚权限";
        await ArchiveSimulatedLegacySource(db, source, approval, originals);
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM cp6_identity_legacy_v1.legacy_source_evidence WHERE tenant_id={tenant}"))).SqlState);
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM (
              SELECT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.oid IN ('cp6_identity_legacy_v1.legacy_source_evidence'::regclass, 'cp6_identity_legacy_v1.legacy_enrollments'::regclass)
              UNION ALL
              SELECT a.grantee FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
              WHERE n.nspname='cp6_identity_legacy_v1'
              UNION ALL
              SELECT a.grantee FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
              WHERE p.oid='cp6_identity_legacy_v1.reject_mutation()'::regprocedure
            ) AS grants WHERE grantee IN (0, 'wp0205c_publication_member'::regrole)
            """).SingleAsync());

        await using var actorConnection = await server.LocalCluster.OpenOwnerAsync(database);
        async Task AsRole(string role, Func<Task> action)
        {
            await CurrentPermissionPostgresFixture.Sql(actorConnection, "SET ROLE " + role);
            try { await action(); }
            finally { await CurrentPermissionPostgresFixture.Sql(actorConnection, "RESET ROLE"); }
        }
        await AsRole("wp0205c_publication_member", async () =>
        {
            Assert.Equal(0L, await CurrentPermissionPostgresFixture.Scalar(actorConnection,
                "SELECT count(*) FROM cp6_identity_legacy_v1.legacy_enrollments"));
            // 原件表保管权独立，直接沿用原回执写入权的组成员仍可写回执。
            await using var owned = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_identity_source_v1.registrations(tenant_id,revision,binding_bytes,binding_hash)
                VALUES({tenant},0,'\x'::bytea,sha256('\x'::bytea))
                """);
            await owned.CommitAsync();
            await using var receipt = new NpgsqlCommand("""
                INSERT INTO cp6_identity_legacy_v1.legacy_enrollments
                  (tenant_id,owner_approval_sha256,operation_hash,operation_bytes,input_bytes,actor_id,actor_tenant,result_bytes)
                VALUES(@tenant,sha256(@approval),sha256('\x'::bytea),'\x'::bytea,'\x'::bytea,@tenant,@tenant,'\x'::bytea)
                """, actorConnection);
            receipt.Parameters.AddWithValue("tenant", tenant);
            receipt.Parameters.AddWithValue("approval", JsonSerializer.SerializeToUtf8Bytes(approval, IdentityEventContracts.Json));
            Assert.Equal(1, await receipt.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() =>
                CurrentPermissionPostgresFixture.Sql(actorConnection, "INSERT INTO cp6_identity_legacy_v1.legacy_source_evidence DEFAULT VALUES"))).SqlState);
        });
        await AsRole("wp0205c_version_only", async () =>
        {
            Assert.Equal(1L, await CurrentPermissionPostgresFixture.Scalar(actorConnection,
                "SELECT count(*) FROM cp6_identity_source_v1.registrations"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() =>
                CurrentPermissionPostgresFixture.Scalar(actorConnection, "SELECT count(*) FROM cp6_identity_legacy_v1.legacy_enrollments"))).SqlState);
        });
        await CurrentPermissionPostgresFixture.Sql(actorConnection, "REVOKE wp0205c_publication_group FROM wp0205c_publication_member");
        await AsRole("wp0205c_publication_member", async () =>
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() =>
                CurrentPermissionPostgresFixture.Scalar(actorConnection, "SELECT count(*) FROM cp6_identity_legacy_v1.legacy_enrollments"))).SqlState);
        });
    }

    private sealed record LegacyOriginal(IdentityVersion Item, string PayloadJson);

    private static Dictionary<string, string> LegacySourceEnvironment(Guid tenant, IdentitySourceBindingV1 source)
    {
        var environment = IamUserAssignmentsPostgreSqlTests.IdentityEnvironment(tenant);
        environment.Remove("CP6_FIXTURE_APPROVED_INITIAL_IDENTITY_SOURCE");
        environment["CrmOidc__Issuer"] = source.Issuer;
        environment["CrmOidc__Organizations__0__Slug"] = source.Slug;
        environment["CrmOidc__ServiceClients__0__ClientId"] = source.ServiceClientIds[0];
        environment["CrmIdentity__ProjectionReaderClientIds__0"] = source.ReaderClientIds[0];
        return environment;
    }

    private static async Task<LegacyOriginal[]> LegacyOriginals(CP6Context db, Guid tenant)
    {
        var rows = await db.CrmIdentitySnapshots.AsNoTracking().Where(x => x.TenantId == tenant).ToArrayAsync();
        return rows.OrderBy(row => row.AggregateId, StringComparer.Ordinal)
            .Select(row => new LegacyOriginal(new(row.AggregateId, row.EventType, row.Version, row.PayloadSha256, row.IsDeleted), row.PayloadJson))
            .ToArray();
    }

    private static async Task<LegacyOriginal[]> LegacySnapshotsWithoutBootstrap(CP6Context db, CrmIdentityRuntime runtime, Guid tenant)
    {
        var binding = runtime.Options.SourceBindings[tenant];
        runtime.Options.SourceBindings.Clear();
        await new IdentityBootstrapService(db, runtime).InitializeAsync(tenant);
        await db.CrmIdentityBootstrapStates.Where(x => x.TenantId == tenant).ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        runtime.Options.SourceBindings.Add(tenant, binding);
        return await LegacyOriginals(db, tenant);
    }

    private static Task ArchiveSimulatedLegacySource(CP6Context db, IdentitySourceBindingV1 source, string approval,
        LegacyOriginal[] originals, byte[]? archivedBinding = null)
    {
        var binding = archivedBinding ?? JsonSerializer.SerializeToUtf8Bytes(source, IdentityEventContracts.Json);
        var approvalBytes = JsonSerializer.SerializeToUtf8Bytes(approval, IdentityEventContracts.Json);
        var manifest = System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            originals.Select(x => x.Item).ToArray(), IdentityEventContracts.Json));
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_identity_legacy_v1.legacy_source_evidence(tenant_id,owner_approval_ref,binding_bytes,snapshot_manifest_sha256)
            VALUES({source.TenantId},{approvalBytes},{binding},{manifest})
            """);
    }

    private static IdentityLegacySourceCommandV1 LegacyEnrollmentCommand(IdentitySourceBindingV1 source, string operation, string approval)
        => new(operation, "unregistered", IdentityEventContracts.Hash(JsonSerializer.SerializeToUtf8Bytes(source, IdentityEventContracts.Json)),
            source, approval, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5));

    private static async Task<(int Registration, int Bootstrap, int Receipt)> LegacyState(CP6Context db, Guid tenant)
        => (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_identity_source_v1.registrations WHERE tenant_id={tenant}").SingleAsync(),
            await db.CrmIdentityBootstrapStates.CountAsync(row => row.TenantId == tenant),
            await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_identity_legacy_v1.legacy_enrollments WHERE tenant_id={tenant}").SingleAsync());
}
