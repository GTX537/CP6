using System.Net;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Partner_root_has_one_acquisition_and_two_locked_permission_reads_for_both_participant_orders(bool profileFirst)
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        await GrantBusinessPartnerIdentity(h);
        await GrantPartnerActions(h, "add", "profile-query");
        var roots = 0;
        var lockedReads = 0;
        var prefetches = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("cp6_authentication_v1.acquire()")) roots++;
            if (command.CommandText.Contains("permission_user AS MATERIALIZED"))
            {
                if (roots > 0) lockedReads++;
                else prefetches++;
            }
            return Task.CompletedTask;
        };
        await PartnerAuthority(h).ExecuteAsync(PartnerResource, "add", true, (access, _) =>
        {
            if (!profileFirst) access.RequireBusinessPartnerCreation();
            Assert.True(access.CanReadBusinessPartnerProfile && access.BusinessPartnerNameReadable);
            if (profileFirst) access.RequireBusinessPartnerCreation();
            return Task.FromResult(true);
        });
        Assert.Equal(1, roots);
        Assert.Equal(1, prefetches);
        Assert.Equal(2, lockedReads);
    }

    [TenantManagementPostgresTheory]
    [InlineData("revoke", "ACTION_FORBIDDEN")]
    [InlineData("scope", "AUTHORITY_CHANGED")]
    [InlineData("cutover", "TECHNICAL_RETRY")]
    [InlineData("role-aba", "AUTHORITY_CHANGED")]
    [InlineData("menu-aba", "AUTHORITY_CHANGED")]
    public async Task Partner_root_rechecks_prefetch_against_committed_changes(string change, string reason)
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        await ProvisionWorkspace(h);
        var fields = 0;
        var permissions = 0;
        var roots = 0;
        var prepared = false;
        var writes = 0;
        hook.Before = async command =>
        {
            var sql = command.CommandText;
            if (sql.Contains("WITH field_subject")) fields++;
            if (sql.Contains("permission_user AS MATERIALIZED")) permissions++;
            if (sql.Contains("INSERT INTO \"T_WebBusinessPartner\"")) writes++;
            if (!sql.Contains("cp6_authentication_v1.acquire()")) return;
            roots++;
            prepared = fields > 0 && permissions > 0;
            await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            switch (change)
            {
                case "cutover":
                    await EnablePartnerUse(writer, h.Tenant);
                    break;
                case "scope":
                    Assert.Equal(1, await writer.Sys_RoleDataScopes.Where(x => x.ResourceKey == PartnerResource)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.ScopeType, 1)));
                    break;
                case "menu-aba":
                    foreach (var code in new[] { "probe-off", "add" })
                        Assert.Equal(1, await writer.Sys_MenuActions.Where(x => x.MenuId == 212 &&
                            x.ActionCode == (code == "add" ? "probe-off" : "add"))
                            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ActionCode, code)));
                    break;
                default:
                    Assert.Equal(1, await writer.Sys_RoleActions.Where(x => x.MenuId == 212 && x.ActionCode == "add")
                        .ExecuteDeleteAsync());
                    if (change == "role-aba")
                    {
                        writer.Sys_RoleActions.Add(new() { RoleId = 72, MenuId = 212, ActionCode = "add" });
                        await writer.SaveChangesAsync();
                    }
                    break;
            }
        };

        var service = new BusinessPartnerService(h.Db, PartnerAuthority(h));
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.CreateAsync(PartnerInput("PAR-CHANGE", "锁前变更"), null, true));
        Assert.Equal(reason, failure.Message);
        Assert.Equal(change == "cutover" ? 503 : 403, failure.Status);
        Assert.True(prepared, "认证根前应已读取字段、角色、动作与数据范围");
        Assert.Equal(1, roots);
        Assert.Equal(0, writes);
        Assert.False(await h.Db.BusinessPartners.AnyAsync());
        Assert.All(await FormalCounts(h), count => Assert.Equal(0, count));
    }

    [CurrentPermissionPostgresFact]
    public async Task Partner_root_concurrent_pre_registration_uses_one_root_per_attempt_and_one_business_key()
    {
        await using var h = await Seed();
        await GrantBusinessPartnerIdentity(h);
        await GrantPartnerActions(h, "add", "profile-query");
        var arrived = 0;
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(bool Prepared, int Roots, string Result)> Submit()
        {
            var roots = 0;
            var prepared = false;
            var hook = new CommandHook();
            hook.Before = async command =>
            {
                if (roots == 0 && command.CommandText.Contains("permission_user AS MATERIALIZED")) prepared = true;
                if (!command.CommandText.Contains("cp6_authentication_v1.acquire()")) return;
                roots++;
                if (Interlocked.Increment(ref arrived) == 2) both.TrySetResult();
                await both.Task.WaitAsync(TimeSpan.FromSeconds(15));
            };
            await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, hook);
            var service = new BusinessPartnerService(db, PartnerAuthority(h, db));
            try
            {
                var result = await service.CreateAsync(PartnerInput("PAR-ONE", "同一意图"), null, true);
                return (prepared, roots, result!.BpCd);
            }
            catch (InvalidOperationException error) when (error.Message.StartsWith("E10035", StringComparison.Ordinal))
            {
                return (prepared, roots, "E10035");
            }
        }
        var attempts = await Task.WhenAll(Submit(), Submit());
        Assert.Equal(new[] { "E10035", "PAR-ONE" }, attempts.Select(x => x.Result).Order(StringComparer.Ordinal));
        Assert.Equal("PAR-ONE", (await h.Db.BusinessPartners.SingleAsync()).BpCd);
        Assert.All(attempts, x => { Assert.True(x.Prepared); Assert.Equal(1, x.Roots); });
    }

    [CurrentPermissionPostgresFact]
    public async Task Partner_root_identical_command_key_returns_the_same_committed_receipt()
    {
        await using var h = await Seed();
        await ProvisionWorkspace(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var options = await WorkspaceCall(host, cookies, "/options?legalEntityKey=JP-A");
        var preview = await WorkspacePreview(host, cookies, WorkspaceInput(options, "PAR-KEY", "同键登记"));
        var key = Guid.NewGuid();
        // 用独立连接持根，保留驱动默认等待时间。先验证已回滚，再用完全相同的键、正文和标签并发重试。
        await using (var blocker = await h.Db.Database.BeginTransactionAsync())
        {
            await AuthenticationCompletionGateV1.AcquireAsync(h.Db);
            using var client = new HttpClient { BaseAddress = host.Origin };
            using var request = OperationsRequest(cookies, HttpMethod.Post, FormalPartnerApi + "/create",
                new { preview = preview.Body.GetProperty("reference") });
            request.Headers.TryAddWithoutValidation("If-Match", preview.ETag);
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key.ToString("D"));
            using var failed = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            var problem = await FormalPartnerJson(failed);
            Assert.Equal("TECHNICAL_RETRY", problem.GetProperty("code").GetString());
            Assert.Equal("RETRY_SAME_KEY", problem.GetProperty("retry").GetString());
            await blocker.RollbackAsync();
        }
        Assert.All(await FormalCounts(h), count => Assert.Equal(0, count));
        var pair = await Task.WhenAll(ApplyWorkspace(host, cookies, preview, key), ApplyWorkspace(host, cookies, preview, key));
        Assert.Single(pair, x => x.Body.GetProperty("replayed").GetBoolean());
        Assert.Equal(pair[0].Body.GetProperty("receipt").GetRawText(), pair[1].Body.GetProperty("receipt").GetRawText());
        Assert.Equal(new[] { 1, 1, 9, 1, 1, 1 }, await FormalCounts(h));
    }

    [TenantManagementPostgresTheory]
    [InlineData("timeout")]
    [InlineData("55P03")]
    [InlineData("57014")]
    [InlineData("40001")]
    [InlineData("40P01")]
    [InlineData("cancel")]
    public async Task Partner_root_transient_wrapper_rolls_back_and_permits_explicit_retry(string fault)
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        await GrantBusinessPartnerIdentity(h);
        await GrantPartnerActions(h, "add", "edit", "profile-query");
        var attempts = 0;
        hook.Before = command =>
        {
            if (!command.CommandText.Contains("cp6_authentication_v1.acquire()") || ++attempts > 1)
                return Task.CompletedTask;
            Exception cause = fault switch
            {
                "timeout" => new NpgsqlException("读取中止", new TimeoutException()),
                "cancel" => new OperationCanceledException(),
                _ => new PostgresException("模拟数据库错误", "ERROR", "ERROR", fault)
            };
            throw new InvalidOperationException("模拟执行策略包装", cause);
        };
        var service = new BusinessPartnerService(h.Db, PartnerAuthority(h));
        var request = PartnerInput("PAR-RETRY", "同体重试");
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CreateAsync(request, null, true));
        Assert.Equal(503, failure.Status);
        Assert.Equal("TECHNICAL_RETRY", failure.Message);
        Assert.Equal(1, attempts);
        Assert.False(await h.Db.BusinessPartners.AnyAsync());
        var saved = (await service.CreateAsync(request, null, true))!;
        Assert.Equal(request.BpCd, saved.BpCd);
        Assert.Equal(2, attempts);
        attempts = 0;
        saved.BpName = "同体重试后修改";
        var editFailure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.UpdateAsync(saved.BpCd, saved, null));
        Assert.Equal(503, editFailure.Status);
        Assert.Equal("TECHNICAL_RETRY", editFailure.Message);
        Assert.Equal(1, attempts);
        Assert.Equal(request.BpName, (await h.Db.BusinessPartners.AsNoTracking().SingleAsync()).BpName);
        Assert.Equal(saved.BpName, (await service.UpdateAsync(saved.BpCd, saved, null))!.BpName);
        Assert.Equal(2, attempts);
        Assert.Equal(saved.BpName, (await h.Db.BusinessPartners.AsNoTracking().SingleAsync()).BpName);
    }

    [CurrentPermissionPostgresFact]
    public async Task Partner_root_lost_commit_acknowledgement_is_unknown_and_never_replayed()
    {
        var fault = new CommitFault();
        await using var h = await Seed(fault);
        await GrantBusinessPartnerIdentity(h);
        await GrantPartnerActions(h, "add", "profile-query");
        var service = new BusinessPartnerService(h.Db, PartnerAuthority(h));
        fault.Armed = true;
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.CreateAsync(PartnerInput("PAR-UNKNOWN", "提交后回包丢失"), null, true));
        Assert.False(fault.Armed);
        Assert.Equal(503, error.Status);
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", error.Message);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        Assert.Equal("PAR-UNKNOWN", (await observer.BusinessPartners.SingleAsync()).BpCd);
    }
}
