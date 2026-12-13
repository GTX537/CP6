using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Tests.Erp.CommercialOriginalWireTests;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;

namespace CP6.Tests.Erp;

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Shared_journal_follows_owner_commit_and_persisted_waiter_resumes_after_needs_info()
    {
        var f = await Seed();
        f.Db.Clock.Utc = Start.AddMinutes(3);
        var second = FixtureOriginal("handoff-supplement");
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ReceiveAsync(f.Caller, second.OriginalBytes()));
        // 按恢复顺序先重放后继，再恢复更早的真实缺件决定。
        f.Db.Clock.Utc = Start;
        var first = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first, true));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from cp6_main_owner_v1.operations where owner='Main.Commercial.Intake' and state='COMMITTED'"));
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(5);
        Assert.Equal("RECEIVED", await f.Owner.ResumeWaitingAsync(f.Caller, Guid.Parse(second.Coordinates.EventId)));
        var directory = (IIntegrationOpsSourceV1)f.Owner;
        Assert.True(await directory.CanReadAsync(FixtureTenant, f.Actor.Actor, default));
        var row = Assert.Single((await f.Owner.QueryAsync(f.Actor, Pending)).Items);
        Assert.Equal(second.BodyHash, row.RequestBodyHash);
        Assert.Equal("2", row.Locator.RequestVersion);
    }

    [CurrentPermissionPostgresFact]
    public async Task Concurrent_cross_legal_first_event_binds_one_root_and_the_other_gets_safe_conflict()
    {
        var f = await Seed();
        var second = new Source(f.Db)
        {
            Route = FixtureRoute("handoff") with { LegalEntityKey = "MAIN-CN-02" },
            Legal = ["MAIN-CN-02"]
        };
        var peer = new CommercialIntakeService(new Queue(f.Db.Connection), Protection(f.Db), second, f.Db.Clock);
        var a = f.Owner.ReceiveAsync(f.Caller, FixtureBytes("handoff"));
        var b = peer.ReceiveAsync(f.Caller, Variant("MAIN-CN-02"));
        Assert.Equal(["HANDOFF_IDENTITY_BINDING_CONFLICT", "RECEIVED"], (await Task.WhenAll(a, b)).Order().ToArray());
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_handoff_v1"));
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_slot_v1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Candidate_cursor_is_invalidated_by_scope_or_cut_and_operation_directory_lists_waiters()
    {
        var f = await Seed();
        for (int i = 0; i < 31; i++)
            await f.Owner.ReceiveAsync(f.Caller, Variant("MAIN-CN-01", h: Guid.NewGuid()));
        var page = await f.Owner.QueryAsync(f.Actor, Pending);
        Assert.Equal(30, page.Items.Length);
        var more = Pending with { Cursor = page.NextCursor };
        Assert.Single((await f.Owner.QueryAsync(f.Actor, more)).Items);
        f.Source.Scope = "scope-2";
        Assert.Equal("CURSOR_STALE", (await Assert.ThrowsAsync<CommercialProtocolException>(() => f.Owner.QueryAsync(f.Actor, more))).Code);
        f.Source.Scope = "scope-1";
        f.Db.Clock.Utc = Start.AddMinutes(4);
        await f.Owner.ReceiveAsync(f.Caller, FixtureBytes("handoff-supplement"));
        Assert.Equal("CURSOR_STALE", (await Assert.ThrowsAsync<CommercialProtocolException>(() => f.Owner.QueryAsync(f.Actor, more))).Code);
        var directory = (IIntegrationOpsSourceV1)f.Owner;
        var records = await directory.ReadAsync(FixtureTenant, f.Actor.Actor, new(Start, Start.AddMinutes(5), Start.AddMinutes(5)), null, 30, default);
        Assert.Equal("WAITING_PREDECESSOR", Assert.Single(records!).NativeStatus);
    }

    [CurrentPermissionPostgresFact]
    public async Task Commit_holds_execution_until_abort_observes_actual_intake_and_source_settles()
    {
        var f = await Seed();
        var first = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first, true));
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(10);
        var ctx = await f.Open("handoff-supplement");
        var entered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IcProtectionGrantV1? grant = null;
        f.Source.AfterGrant = g => { grant = g; return Task.CompletedTask; };
        f.Source.OnDecision = async pid => { entered.SetResult(pid); await release.Task.WaitAsync(TimeSpan.FromSeconds(20)); };
        var op = Guid.NewGuid();
        f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(19);
        var work = f.Owner.DecideAsync(f.Actor, op, ctx.EditEtag, Decision(ctx));
        var blocker = await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Task<IcExecutionOriginalV1> abort;
        var proof = CommercialProtectionScenario.Decision;
        try
        {
            f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(20);
            var revoked = await f.Db.Owner.RevokeAsync(FixtureTenant, grant!.ProtectedControls.Single(x => x.Kind == "SUBJECT"),
                new(Guid.NewGuid(), "subject-2", "revoke", proof));
            Assert.Equal("PENDING_TERMINAL", revoked.ExistingGrants);
            f.Db.Clock.Utc = Start.AddMinutes(3).AddSeconds(21);
            abort = f.Db.Owner.AbortAsync(grant.Execution, "SOURCE_REVOKE_REQUESTED", proof);
            await using var observer = await f.Db.OpenAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (true)
            {
                await using var check = new NpgsqlCommand("select @b=any(pg_blocking_pids(@w))", observer);
                check.Parameters.AddWithValue("b", blocker);
                check.Parameters.AddWithValue("w", f.Db.Gate.AbortPid);
                if (await check.ExecuteScalarAsync(timeout.Token) is true) break;
                await Task.Delay(20, timeout.Token);
            }
            Assert.False(abort.IsCompleted);
            f.Db.Clock.Utc = Start.AddMinutes(4);
        }
        finally { release.TrySetResult(); }
        var committed = await work;
        Assert.Equal("INTAKE-SUP-2", committed.IntakeId);
        Assert.Equal(Start.AddMinutes(4), committed.CompletedAt);
        var terminal = (await abort).State.Terminal!;
        Assert.Equal("COMMITTED", terminal.Outcome);
        f.Db.Clock.Utc = Start.AddMinutes(4).AddSeconds(2);
        Assert.Equal("SETTLED", (await f.Db.Owner.SettleAsync("CRM_HO", grant.ProtectionKey, grant.Execution, terminal)).Knowledge);
        Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_intake_v1"));
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Same_H_and_operation_and_display_receipt_are_independent_between_real_tenants()
    {
        var f = await Seed();
        var t = Guid.NewGuid();
        var actor = new IcOperatorV1(t, Guid.NewGuid());
        var service = f.Caller with { TenantId = t, TokenId = Guid.NewGuid() };
        await using var core = fixture.Context(t, new NpgsqlConnectionStringBuilder(f.Db.Connection).Database!);
        core.Sys_Tenants.Add(new() { Id = t, TenantCode = "INTAKE-B", TenantName = "模拟 B" });
        core.Sys_Roles.Add(new() { RoleId = 73, RoleName = "受理 B" });
        core.Sys_Users.Add(new() { Id = actor.Actor, UserName = "intakeB", RoleId = 73, Password = "模拟凭据" });
        core.Sys_RoleDataScopes.Add(new() { ResourceKey = "commercial-intake", RoleId = 73, ScopeType = 5 });
        var menu = await core.Sys_Menus.SingleAsync(x => x.MenuKey == "commercial-intake");
        foreach (var action in new[] { "query", "decide", "result" })
        {
            core.Sys_MenuActions.Add(new() { MenuId = menu.MenuId, ActionCode = action, ActionName = action });
            core.Sys_RoleActions.Add(new() { RoleId = 73, MenuId = menu.MenuId, ActionCode = action });
        }
        core.CrmServiceTokenRecords.Add(new()
        {
            TenantId = t,
            Issuer = service.Issuer,
            ClientId = service.ClientId,
            Jti = service.TokenId.ToString("D"),
            ExpiresAtUtc = service.ExpiresAt
        });
        await core.SaveChangesAsync();
        var op = Guid.NewGuid();
        var first = await f.Open("handoff");
        var a = await f.Owner.DecideAsync(f.Actor, op, first.EditEtag, Decision(first, true));
        var second = new Source(f.Db) { Route = FixtureRoute("handoff") with { TenantId = t } };
        var peer = new CommercialIntakeService(new Queue(f.Db.Connection), Protection(f.Db), second, f.Db.Clock);
        var body = Variant("MAIN-CN-01", tenant: t);
        var request = CommercialOriginalV1.Capture(second.Route, CommercialOriginalV1.Hash(body), body);
        await using (var db = await f.Db.OpenAsync())
        await using (var tx = await db.BeginTransactionAsync())
        {
            await using var setup = new NpgsqlCommand("""
                insert into ic_fixture.authority select @t,action,true from ic_fixture.authority where tenant_id=@a;
                insert into ic_fixture.source_fact values(@t,@hash)
                """, db, tx);
            setup.Parameters.AddWithValue("t", t);
            setup.Parameters.AddWithValue("a", FixtureTenant);
            setup.Parameters.AddWithValue("hash", request.BodyHash);
            await setup.ExecuteNonQueryAsync();
            await f.Db.Owner.PublishWithinAsync(db, tx, request, new("CRM_HO", "1", "fixture-writers-v1", "subject-1", "purpose", "policy-1", null));
            await tx.CommitAsync();
        }
        Assert.Equal("NOT_OBSERVED", (await peer.ReadAsync(actor, op)).Knowledge);
        await peer.ReceiveAsync(service, body);
        var h = first.Locator.HandoffId;
        var detail = await peer.DetailAsync(actor, new(h, "1", request.BodyHash));
        var prepared = await peer.ContextAsync(actor, new(h, "1", detail.Reference));
        var b = await peer.DecideAsync(actor, op, prepared.EditEtag, Decision(prepared, true));
        Assert.Equal(a.MainReceiptId, b.MainReceiptId);
        Assert.Equal(t, b.Locator.TenantId);
        Assert.Equal(FixtureTenant, (await f.Owner.ReadAsync(f.Actor, op)).Result!.Locator.TenantId);
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_handoff_v1"));
        Assert.Equal(2, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0223_current_Main_directory_reads_only_declared_Intake_work_and_enforces_current_ops_right()
    {
        var f = await Seed();
        await using var core = fixture.Context(FixtureTenant, new NpgsqlConnectionStringBuilder(f.Db.Connection).Database!);
        var source = (IIntegrationOpsSourceV1)f.Owner;
        var http = new Microsoft.AspNetCore.Http.HttpContextAccessor
        {
            HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
            {
                User = CurrentPermissionContextTests.Principal(f.Actor.Actor, FixtureTenant)
            }
        };
        var options = new ErpIntegrationOptions
        {
            Enabled = true,
            Tenants = new() { [FixtureTenant] = "local" },
            ReaderClientIds = [f.Caller.ClientId],
            OpsOwners = [IntegrationOpsContractV1.Owner, source.OwnerId],
            DaprAppToken = Guid.NewGuid().ToString("N"),
            DaprApiToken = Guid.NewGuid().ToString("N")
        };
        var bundle = CP6.Platform.Messaging.Cp6ContractBundle.Load(Path.Combine(AppContext.BaseDirectory, "contracts/events/erp"));
        var runtime = new ErpIntegrationRuntime(options, new(bundle), f.Db.Clock);
        var directory = new IntegrationOpsDirectoryV1(new Queue(f.Db.Connection), runtime, http, Protection(f.Db), [source]);
        Task<IntegrationFailurePageV1> Read() =>
            directory.ReadAsync(FixtureTenant, source.OwnerId, Start, null, 10, null, default);
        f.Db.Clock.Utc = Start.AddMinutes(3);
        await f.Owner.ReceiveAsync(f.Caller, FixtureBytes("handoff-supplement"));
        await Assert.ThrowsAsync<IntegrationOpsExceptionV1>(Read);
        var menu = await core.Sys_Menus.SingleAsync(x => x.MenuKey == "integration-ops");
        core.Sys_MenuActions.Add(new() { MenuId = menu.MenuId, ActionCode = "query", ActionName = "查询" });
        core.Sys_RoleActions.Add(new() { RoleId = 72, MenuId = menu.MenuId, ActionCode = "query" });
        await core.SaveChangesAsync();
        var page = await Read();
        Assert.False(page.Partial);
        Assert.Equal("WAITING_PREDECESSOR", Assert.Single(page.Items).NativeStatus);
        f.Source.Legal = ["MAIN-CN-02"];
        Assert.Empty((await Read()).Items);
        http.HttpContext = null;
    }
}
