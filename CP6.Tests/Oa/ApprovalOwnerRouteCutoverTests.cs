using System.Net;
using System.Text.Json;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Wf;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static byte[] RouteCommand(string action, Guid? command = null) =>
        BindingBytes(new { commandId = command ?? Guid.NewGuid(), action, reason = "核对原始版本和在途决定" });

    private async Task<(ApprovalBindingOwnerV2 Owner, ApprovalOwnerRouteView View)> IterationRoute(Harness harness)
    {
        var owner = BindingOwner(harness, Authoring(harness));
        var row = (await owner.ListAsync()).Items.Single(item => item.Owner == ApprovalBusinessProfileV2.IterationOwner);
        return (owner, await owner.OwnerRouteAsync(row.BindingId));
    }

    [OaNativeBrowserPostgresFact]
    public async Task Wp1212_browser_actual_oa_binding_diagnostics_reads_paused_original_pin()
    {
        await using var harness = await Seed();
        await IterationDecisionSetup(harness);
        var (owner, view) = await IterationRoute(harness);
        await owner.ChangeOwnerRouteAsync(view.BindingId, view.Etag, RouteCommand("PAUSE"));
        await harness.Db.Sys_Menus.Where(item => item.MenuKey == ApprovalBindingOwnerV2.Menu)
            .ExecuteUpdateAsync(edit => edit.SetProperty(item => item.RoutePath, "/oa/flow-admin"));
        var menu = await harness.Db.Sys_Menus.SingleAsync(item => item.MenuKey == ApprovalBindingOwnerV2.Menu);
        if (!await harness.Db.Sys_RoleMenus.AnyAsync(item => item.MenuId == menu.MenuId && item.RoleId == 72))
            harness.Db.Sys_RoleMenus.Add(new() { MenuId = menu.MenuId, RoleId = 72 });
        await harness.Db.SaveChangesAsync();
        using var browser = await BrowserScenario(harness, harness.User, "oa-iteration-browser.mjs", "wp1212-route",
            new() { ["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D") },
            new() { ["CP6_OA_BROWSER_MODE"] = "route" });
        var accepted = browser.RootElement.GetProperty("accepted");
        Assert.Equal(view.BindingId, accepted.GetProperty("bindingId").GetGuid());
        Assert.Equal("PAUSED", accepted.GetProperty("state").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_h2_absent_head_missing_command_revoked_read_and_stale_conflict_are_identical()
    {
        await using var harness = await Seed();
        var fixture = await IterationReviewSetup(harness, 1);
        await PrepareIterationFlow(harness, fixture);
        var (owner, view) = await IterationRoute(harness);
        var prepared = await owner.ChangeOwnerRouteAsync(view.BindingId, view.Etag, RouteCommand("PREPARE"));
        await using var host = await AuthenticationApiProcess.Start(harness.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D") });
        var cookies = await Login(host, harness);
        var path = $"/api/oa/app/v2/bindings/{view.BindingId:D}/owner-route";
        var original = $"{path}/commands/{prepared.CommandId:D}";
        async Task<byte[]> Missing(string url, Guid? change = null)
        {
            using var request = change == null ? BoundRequest(cookies, url) :
                BoundRequest(cookies, url, new { commandId = change.Value, action = "PAUSE", reason = "不可见" });
            if (change != null) request.Headers.TryAddWithoutValidation("If-Match", view.Etag);
            using var response = await host.Send(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var absent = await Missing($"/api/oa/app/v2/bindings/{Guid.NewGuid():D}/owner-route");
        Assert.Equal(absent, await Missing($"{path}/commands/{Guid.NewGuid():D}"));
        using var allowed = await host.Send(BoundRequest(cookies, original));
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        var menu = harness.Db.Sys_Menus.Where(item => item.MenuKey == ApprovalBindingOwnerV2.Menu);
        Assert.Equal(1, await menu.Where(item => item.Enable).ExecuteUpdateAsync(edit => edit.SetProperty(item => item.Enable, false)));
        try
        {
            Assert.Equal(absent, await Missing(path));
            Assert.Equal(absent, await Missing(original));
            Assert.Equal(absent, await Missing(path, prepared.CommandId));
            Assert.Equal(absent, await Missing(path, Guid.NewGuid()));
        }
        finally
        {
            await menu.ExecuteUpdateAsync(edit => edit.SetProperty(item => item.Enable, true));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_h4_equal_versions_cross_target_weak_multiple_and_closed_command_fail_without_writes()
    {
        await using var harness = await Seed();
        var fixture = await IterationReviewSetup(harness, 1);
        await PrepareIterationFlow(harness, fixture);
        var (owner, view) = await IterationRoute(harness);
        var version = (await ExistingReviewBinding(harness)).Version;
        var other = (await owner.SaveAsync(null, null, BindingBytes(BindingInput(version)))).Result;
        var foreign = await owner.OwnerRouteAsync(other.BindingId);
        Assert.Equal("UNMIGRATED", foreign.State);
        Assert.Equal(view.Sequence, foreign.Sequence);
        foreach (var tag in new[] { foreign.Etag, "W/" + view.Etag, view.Etag + "," + view.Etag, "*" })
            Assert.Equal(412, (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
                owner.ChangeOwnerRouteAsync(view.BindingId, tag, RouteCommand("PREPARE")))).Status);
        Assert.Equal(428, (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
            owner.ChangeOwnerRouteAsync(view.BindingId, null, RouteCommand("PREPARE")))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
            owner.ChangeOwnerRouteAsync(other.BindingId, foreign.Etag, RouteCommand("PREPARE")))).Status);
        var upper = BindingBytes(new { commandId = "ABCDABCD-1111-2222-3333-111122223333", action = "PREPARE", reason = "拒绝非规范命令" });
        var extra = BindingBytes(new { commandId = Guid.NewGuid(), action = "PREPARE", reason = "禁止伪造", primaryWriter = "LEGACY" });
        foreach (var bytes in new[] { upper, extra })
            Assert.Equal(422, (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
                owner.ChangeOwnerRouteAsync(view.BindingId, view.Etag, bytes))).Status);
        Assert.Equal(view, await owner.OwnerRouteAsync(view.BindingId));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_h1_uncommitted_activation_in_savepoint_invisible_to_self_and_prior_snapshot()
    {
        await using var harness = await Seed();
        var fixture = await IterationReviewSetup(harness, 1);
        await PrepareIterationFlow(harness, fixture);
        var (owner, view) = await IterationRoute(harness);
        var prepared = await owner.ChangeOwnerRouteAsync(view.BindingId, view.Etag, RouteCommand("PREPARE"));
        var activation = prepared with { CommandId = Guid.NewGuid(), State = "ACTIVE", Sequence = 2 };
        await using var other = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = harness.Tenant });
        await using var write = await harness.Db.Database.BeginTransactionAsync();
        await write.CreateSavepointAsync("before_activation");
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_binding_v2.commands(tenant_id,environment_id,actor_id,command_id,binding_id,operation,digest,raw_body,result_json,evidence_json,recorded_at)
            SELECT tenant_id,environment_id,actor_id,{activation.CommandId},binding_id,operation,digest,raw_body,
              {ApprovalBindingOwnerV2.Serialize(activation)},jsonb_build_object('writerXid',pg_current_xact_id()::text)::text,recorded_at - interval '1 day'
            FROM cp6_approval_binding_v2.commands WHERE tenant_id={harness.Tenant} AND environment_id={ScopeEnvironment}
              AND command_id={prepared.CommandId} AND actor_id={harness.User}
            """);
        Assert.False(await ApprovalOwnerRouteCutoverService.AllowsAsync(harness.Db, ScopeEnvironment, default));
        await using var snapshot = await other.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        Assert.False(await ApprovalOwnerRouteCutoverService.AllowsAsync(other, ScopeEnvironment, default));
        await write.CommitAsync();
        Assert.False(await ApprovalOwnerRouteCutoverService.AllowsAsync(other, ScopeEnvironment, default));
        await snapshot.CommitAsync();
        Assert.True(await ApprovalOwnerRouteCutoverService.AllowsAsync(other, ScopeEnvironment, default));
        Assert.Equal(activation, await owner.OwnerRouteOriginalAsync(view.BindingId, activation.CommandId));
        var peer = harness with { Db = other };
        var current = await owner.OwnerRouteAsync(view.BindingId);
        async Task<string> Compete(ApprovalBindingOwnerV2 service, string action)
        {
            try { return (await service.ChangeOwnerRouteAsync(view.BindingId, current.Etag, RouteCommand(action))).State; }
            catch (ScopeAuthorizationExceptionV1 error) when (error.Status == 412) { return error.Message; }
        }
        var outcomes = await Task.WhenAll(Compete(owner, "PREPARE"), Compete(BindingOwner(peer, Authoring(peer)), "PAUSE"));
        Assert.Single(outcomes, outcome => outcome == "VERSION_CHANGED");
        Assert.Equal(3, (await owner.OwnerRouteAsync(view.BindingId)).Sequence);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_final_configure_revoke_whole_40001_retry_and_lost_commit_recover_only_original()
    {
        var fault = new CommitFault();
        await using var harness = await Seed(fault);
        var fixture = await IterationReviewSetup(harness, 1);
        await PrepareIterationFlow(harness, fixture);
        var (owner, view) = await IterationRoute(harness);
        var calls = 0;
        var command = Guid.NewGuid();
        var body = RouteCommand("PREPARE", command);
        var revoked = BindingOwner(harness, Authoring(harness), async cancellation =>
        {
            if (++calls == 2)
                await harness.Db.Sys_RoleActions.Where(item => item.ActionCode == ApprovalBindingOwnerV2.ConfigureAction).ExecuteDeleteAsync(cancellation);
            return harness.User;
        });
        Assert.Equal("COMMAND_FORBIDDEN", (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
            revoked.ChangeOwnerRouteAsync(view.BindingId, view.Etag, body))).Message);
        Assert.Equal(view, await owner.OwnerRouteAsync(view.BindingId));
        calls = 0;
        var interrupted = BindingOwner(harness, Authoring(harness), async cancellation =>
        {
            if (++calls == 2)
                await harness.Db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE EXCEPTION '模拟事务中止' USING ERRCODE='40001'; END $$;", cancellation);
            return harness.User;
        });
        fault.Armed = true;
        Assert.Equal("OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
            interrupted.ChangeOwnerRouteAsync(view.BindingId, view.Etag, body))).Message);
        Assert.Equal(4, calls);
        var saved = await owner.OwnerRouteOriginalAsync(view.BindingId, command);
        Assert.Equal(1, saved.Sequence);
        Assert.Equal(saved, await owner.ChangeOwnerRouteAsync(view.BindingId, view.Etag, body));
        Assert.Equal(404, (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => owner.CommandAsync(command))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_dual_writer_unverified_legacy_backlog_and_prepared_submit_fail_closed()
    {
        await using var harness = await Seed();
        var fixture = await IterationReviewSetup(harness, 1);
        await PrepareIterationFlow(harness, fixture);
        var (owner, view) = await IterationRoute(harness);
        await owner.ChangeOwnerRouteAsync(view.BindingId, view.Etag, RouteCommand("PREPARE"));
        var reviews = IterationReviews(harness, fixture.Files);
        fixture = fixture with { Context = await reviews.ContextAsync(fixture.Context.IterationId) };
        var submit = IterationSubmit(fixture);
        var blocked = await Record.ExceptionAsync(() => reviews.SubmitAsync(fixture.Context.IterationId, fixture.Context.Etag, submit));
        Assert.Equal("ITERATION_REVIEW_ROUTE_PAUSED", blocked?.Message);
        harness.Db.Wf_ApprovalBindings.Add(new() { BizType = view.BizType, FlowKey = "legacy", Enable = true });
        await harness.Db.SaveChangesAsync();
        async Task<ApprovalOwnerRouteView> Reject()
        {
            var current = await owner.OwnerRouteAsync(view.BindingId);
            Assert.Equal("QUARANTINED", current.State);
            Assert.Equal("NONE", current.PrimaryWriter);
            await owner.ChangeOwnerRouteAsync(view.BindingId, current.Etag, RouteCommand("PREPARE"));
            var tag = (await owner.OwnerRouteAsync(view.BindingId)).Etag;
            Assert.Equal(409, (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
                owner.ChangeOwnerRouteAsync(view.BindingId, tag, RouteCommand("ACTIVATE")))).Status);
            return current;
        }
        Assert.Equal(0, (await Reject()).PendingLegacy);
        await harness.Db.Wf_ApprovalBindings.Where(item => item.BizType == view.BizType)
            .ExecuteUpdateAsync(edit => edit.SetProperty(item => item.Enable, false));
        foreach (var status in new[] { FlowInstanceStatus.Approved, FlowInstanceStatus.Suspended })
            harness.Db.Wf_FlowInstances.Add(new() { FlowKey = "legacy", BizType = view.BizType, BizId = Guid.NewGuid().ToString("D"),
                StarterId = harness.User, Status = status });
        await harness.Db.SaveChangesAsync();
        var quarantined = await Reject();
        Assert.Equal(2, quarantined.UnverifiedLegacy);
        Assert.Equal(1, quarantined.PendingLegacy);
        Assert.Equal(0, quarantined.PinnedSubmissions);
        Assert.False(await ApprovalOwnerRouteCutoverService.AllowsAsync(harness.Db, ScopeEnvironment, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_pause_between_query_and_post_stops_send_keeps_owner_bytes_and_original_key()
    {
        await using var harness = await Seed();
        var fixture = await IterationReviewSetup(harness, 1);
        await PrepareIterationFlow(harness, fixture);
        var (owner, view) = await IterationRoute(harness);
        var reviews = IterationReviews(harness, fixture.Files);
        fixture = fixture with { Context = await reviews.ContextAsync(fixture.Context.IterationId) };
        var command = IterationSubmit(fixture);
        var frozen = await reviews.SubmitAsync(fixture.Context.IterationId, fixture.Context.Etag, command);
        var submission = frozen.Submission!.SubmissionId;
        var payload = await harness.Db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_iteration_review_v1.outbox WHERE tenant_id={harness.Tenant} AND submission_id={submission}
            """).SingleAsync();
        var route = new ToolApprovalDeliveryRouteV1(ScopeEnvironment, harness.Tenant, fixture.Principal, "iteration-owner",
            "https://issuer.example", "https://main.example", "SIMULATED", "DEMO");
        var transport = new DeliveryTransport(route, async (key, bytes, query, cancellation) =>
        {
            Assert.Null(harness.Db.Database.CurrentTransaction);
            Assert.True(query);
            Assert.Equal(payload, bytes);
            var current = await owner.OwnerRouteAsync(view.BindingId, cancellation);
            await owner.ChangeOwnerRouteAsync(view.BindingId, current.Etag, RouteCommand("PAUSE"), cancellation);
            return new(404, []);
        });
        var worker = new ToolApprovalDeliveryV1(harness.Db, ScopeFence(harness), transport, view.Owner);
        Assert.Equal("OUTCOME_UNKNOWN", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal("IDLE_OR_DISABLED", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal(1, transport.Queries);
        Assert.Equal(0, transport.Posts);
        Assert.Equal(frozen, await reviews.SubmitAsync(fixture.Context.IterationId, fixture.Context.Etag, command));
        var authority = new IntakeAuthority(new(ScopeEnvironment, harness.Tenant, fixture.Principal, "iteration-owner",
            "CP6.Services", "test-registration", true, "DEMO"));
        var intake = new ApprovalIntakeOwnerV2(harness.Db, ScopeFence(harness), authority, ToolApproval(harness), Authoring(harness),
            new(ToolApproval(harness), null, null, reviews)) { ReceiveClock = () => BindingTime().AddSeconds(2) };
        Assert.Equal("ITERATION_REVIEW_ROUTE_PAUSED", (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
            intake.SubmitAsync(payload))).Message);
        Assert.Equal(0, (await owner.OwnerRouteAsync(view.BindingId)).PinnedSubmissions);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_pause_preserves_withdrawal_queue_until_reconciled_and_resumed()
    {
        await using var harness = await Seed();
        var fixture = await IterationDecisionSetup(harness);
        await GrantIterationWithdrawRelay(harness, fixture);
        var (owner, view) = await IterationRoute(harness);
        var iteration = fixture.Source.Context.IterationId;
        var reviews = IterationReviews(harness, fixture.Source.Files);
        var context = await reviews.ApplicationAsync(iteration, fixture.Submission);
        var result = await reviews.WithdrawAsync(iteration, fixture.Submission, "\"" + context.ControlRowVersion + "\"",
            new ApprovalUserWithdrawV2(Guid.NewGuid(), "保留本轮撤回原件"));
        var workflow = IterationWithdrawals(harness, fixture);
        var transport = new NativeIterationWithdrawalTransport(harness, workflow, fixture.Source.Principal) { LoseFirstResponse = false };
        var worker = new IterationWithdrawalDeliveryV1(harness.Db, ScopeFence(harness), transport);
        async Task Change(string action) => await owner.ChangeOwnerRouteAsync(view.BindingId,
            (await owner.OwnerRouteAsync(view.BindingId)).Etag, RouteCommand(action));
        await Change("PAUSE");
        Assert.Equal("IDLE_OR_DISABLED", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal(0, transport.Queries + transport.Posts);
        await Change("PREPARE");
        await Change("ACTIVATE");
        Assert.Equal("WITHDRAWN", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal(1, transport.Posts);
        Assert.Equal("WITHDRAWN", (await workflow.OriginalAsync(result.TransportCommandId!.Value)).Ack.State);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_h3_participants_reuse_outer_scope_root_and_savepoint_rollback_requires_new_lock()
    {
        var hook = new CommandHook();
        await using var harness = await Seed(hook);
        var fixture = await IterationReviewSetup(harness, 1);
        await PrepareIterationFlow(harness, fixture);
        var locks = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("cp6_scope_authorization_v1.fences") && command.CommandText.Contains("FOR UPDATE")) locks++;
            return Task.CompletedTask;
        };
        var scope = ScopeFence(harness);
        await using var transaction = await harness.Db.Database.BeginTransactionAsync();
        await transaction.CreateSavepointAsync("before_root");
        async Task Admit(bool pinFirst)
        {
            await scope.AcquireAsync();
            if (pinFirst) Assert.NotNull(await ApprovalOwnerRouteCutoverService.DispatchPin(harness.Db, ScopeEnvironment, default));
            await ApprovalOwnerRouteCutoverService.RequireAsync(harness.Db, ScopeEnvironment, default);
            if (!pinFirst) Assert.NotNull(await ApprovalOwnerRouteCutoverService.DispatchPin(harness.Db, ScopeEnvironment, default));
        }
        await Admit(false);
        Assert.Equal(1, locks);
        await transaction.RollbackToSavepointAsync("before_root");
        await Admit(true);
        Assert.Equal(2, locks);
    }

    private sealed class IterationReceiptRelay(Harness harness, ApprovalReceiptIngestionV2 projection, Guid principal)
        : IIterationApplicationTransportV1
    {
        public int Queries, Posts;
        public ToolApprovalDeliveryRouteV1? Route(Guid tenant) => new(ScopeEnvironment, tenant, principal, "iteration-owner",
            "https://issuer.example", "https://main.example", "SIMULATED", "DEMO");
        public async Task<ToolApprovalDeliveryResponseV1> SendAsync(ToolApprovalDeliveryRouteV1 route, Guid eventId,
            byte[] original, bool query, CancellationToken ct)
        {
            Assert.Null(harness.Db.Database.CurrentTransaction);
            if (query) Queries++; else Posts++;
            var result = query ? await projection.OriginalAsync(eventId, ct) : await projection.ReceiveAsync(original, ct);
            return new(result.Status, ApprovalCanonicalV2.Bytes(result.Body));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_h5_after_cut_new_round_receipt_two_before_one_recovers_original_unit_and_decision()
    {
        await using var harness = await Seed();
        var old = await IterationDecisionSetup(harness);
        var iteration = old.Source.Context.IterationId;
        var reviews = IterationReviews(harness, old.Source.Files);
        await IterationVote(harness, old, "reject");
        var first = await IterationReceiver(harness, old);
        FactAck(await first.Receiver.ReceiveAsync(first.Payload));
        var previous = await reviews.ApplicationAsync(iteration, old.Submission);
        await reviews.ApplyAsync(iteration, previous.Etag, new(Guid.NewGuid(), old.Submission, null, "退回后按原始版本核对"));
        var (owner, view) = await IterationRoute(harness);
        async Task Change(string action) => await owner.ChangeOwnerRouteAsync(view.BindingId,
            (await owner.OwnerRouteAsync(view.BindingId)).Etag, RouteCommand(action));
        await Change("PREPARE");
        await Change("ACTIVATE");
        var current = await SubmitIterationDecision(harness, old.Source, old.Service, Authoring(harness), BindingTime().AddSeconds(2));
        Assert.NotEqual(old.Submission, current.Submission);
        var issues = await reviews.IssuesAsync(iteration);
        var issue = Guid.NewGuid();
        await reviews.IssueAsync(iteration, issues.Etag, new(Guid.NewGuid(), current.Submission, issue, "CREATE", null,
            "复核当前评审轮次", new("PROCESS", null, null), harness.User, new(2026, 11, 2), null, "核实本轮原件"));
        await IterationVote(harness, current);
        var receiver = await IterationReceiver(harness, current);
        FactAck(await receiver.Receiver.ReceiveAsync(receiver.Payload));
        var pending = await reviews.ApplicationAsync(iteration, current.Submission);
        var blocked = (await reviews.ApplyAsync(iteration, pending.Etag,
            new(Guid.NewGuid(), current.Submission, null, "未验证时不应用"))).Receipt;
        Assert.Equal("BLOCKED", blocked.Application);
        issues = await reviews.IssuesAsync(iteration);
        await reviews.IssueAsync(iteration, issues.Etag, new(Guid.NewGuid(), current.Submission, issue, "RESPOND", 1,
            "补充原件依据", null, null, null, [], "回复本轮问题"));
        var reviewer = IterationReviews(DecisionActor(harness, current.Source.Iteration.Reviewer), current.Source.Files);
        issues = await reviewer.IssuesAsync(iteration);
        await reviewer.IssueAsync(iteration, issues.Etag, new(Guid.NewGuid(), current.Submission, issue, "VERIFY", 2,
            "独立复核通过", null, null, null, null, "确认原件"));
        var ready = await reviews.ApplicationAsync(iteration, current.Submission);
        var applied = (await reviews.ApplyAsync(iteration, ready.Etag,
            new(Guid.NewGuid(), current.Submission, blocked.ReceiptId, "问题已独立验证"))).Receipt;
        Assert.Equal("APPLIED", applied.Application);
        Assert.Equal(blocked.DecisionId, applied.DecisionId);
        Assert.Equal("2", applied.ReceiptRevision);
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_receipt_v2.registrations(environment_id,tenant_id,principal_id,owner,revision,enabled,can_receive,can_query,evidence_mode)
            VALUES({ScopeEnvironment},{harness.Tenant},{current.Source.Principal},{view.Owner},{Guid.NewGuid()},true,true,true,'DEMO');
            INSERT INTO cp6_approval_receipt_v2.subject_grants(environment_id,tenant_id,principal_id,submission_id,owner,revision,enabled,can_receive,can_query)
            VALUES({ScopeEnvironment},{harness.Tenant},{current.Source.Principal},{current.Submission},{view.Owner},{Guid.NewGuid()},true,true,true)
            """);
        var projection = new ApprovalReceiptIngestionV2(harness.Db, ScopeFence(harness), current.Service);
        Assert.Equal(202, (await projection.ReceiveAsync(ReceiptBytes(applied))).Status);
        Assert.Null((await projection.CurrentAsync(applied.ReceiptStreamId)).Receipt);
        var page = Assert.IsType<ApprovalReceiptChainPageV2>(await receiver.Receiver.ReceiptChainAsync(applied.ReceiptStreamId, limit: 1));
        Assert.Equal(ApprovalBusinessProfileV2.For(view.Owner).ApplicationUnit(applied.Subject), page.ApplicationUnitId);
        Assert.Equal(blocked, Assert.Single(page.Items));
        var relay = new IterationReceiptRelay(harness, projection, current.Source.Principal);
        var worker = new IterationApplicationDeliveryV1(harness.Db, ScopeFence(harness), relay);
        await Change("PAUSE");
        Assert.Equal("IDLE_OR_DISABLED", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal(0, relay.Queries + relay.Posts);
        await Change("PREPARE");
        await Change("ACTIVATE");
        Assert.Equal("RECORDED", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal(applied, (await projection.CurrentAsync(applied.ReceiptStreamId)).Receipt);
        Assert.Equal("RECORDED", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal(1, relay.Posts);
        Assert.Equal(2, (await owner.OwnerRouteAsync(view.BindingId)).PinnedSubmissions);
    }

    private sealed class LegacyIterationCallback : IApprovalCallback
    {
        public string BizType => IterationReviewStoreV1.BizType;
        public int Calls { get; private set; }
        public Task OnApprovedAsync(ApprovalCallbackContext context) { Calls++; return Task.CompletedTask; }
        public Task OnRejectedAsync(ApprovalCallbackContext context) { Calls++; return Task.CompletedTask; }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_legacy_submit_pinned_start_task_and_both_callbacks_cannot_write_iteration()
    {
        await using var harness = await Seed();
        var callback = new LegacyIterationCallback();
        var dispatcher = new ApprovalDispatcher([callback]);
        var engine = new FlowEngine(harness.Db, new ApproverResolver(harness.Db), dispatcher: dispatcher);
        var service = new ApprovalService(harness.Db, engine);
        var business = new FlowBusinessRef(callback.BizType, Guid.NewGuid().ToString("D"));
        var instance = new Wf_FlowInstance { Id = Guid.NewGuid(), BizType = business.BizType, BizId = business.BizId };
        async Task Reject(Func<Task> action) => Assert.Equal("APP_DECISION_OWNER_REQUIRED",
            (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(action)).Message);
        await Reject(() => service.SubmitAsync(business.BizType, business.BizId, harness.User));
        await Reject(() => engine.SubmitAsync("missing", harness.User, "{}", business.BizType, business.BizId));
        await Reject(() => engine.StartPinnedAsync(Guid.NewGuid(), harness.User, "{}", business, null));
        await Reject(() => dispatcher.OnInstanceFinishedAsync(instance, true, harness.User, null));
        await Reject(() => dispatcher.OnInstanceFinishedAsync(instance, false, harness.User, null));
        Assert.Throws<ScopeAuthorizationExceptionV1>(() => FlowEngine.RequireLegacyRuntime(instance));
        Assert.Equal(0, callback.Calls);
        Assert.False(await harness.Db.Wf_FlowInstances.AnyAsync(item => item.BizType == business.BizType));
        instance.FlowKey = "legacy";
        instance.StarterId = harness.User;
        instance.Status = FlowInstanceStatus.Draft;
        harness.Db.Wf_FlowInstances.Add(instance);
        await harness.Db.SaveChangesAsync();
        await Reject(() => engine.StartDraftAsync(instance.Id, harness.User));
        Assert.Equal(FlowInstanceStatus.Draft, instance.Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp1212_actual_http_pause_reconcile_resume_original_decision_worker_and_one_application()
    {
        await using var harness = await Seed();
        await using var host = await AuthenticationApiProcess.Start(harness.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D") });
        var cookies = await Login(host, harness);
        var fixture = await IterationDecisionSetup(harness);
        var (routeOwner, binding) = await IterationRoute(harness);
        var path = $"/api/oa/app/v2/bindings/{binding.BindingId:D}/owner-route";
        async Task CheckSource()
        {
            var context = await IterationReviews(harness, fixture.Source.Files).ContextAsync(fixture.Source.Context.IterationId);
            Assert.Empty(Assert.Single(context.Candidates).Findings);
        }
        await CheckSource();
        async Task<JsonElement> ReadRoute()
        {
            using var read = await host.Send(BoundRequest(cookies, path));
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            Assert.True(read.Headers.CacheControl?.NoStore);
            return JsonSerializer.Deserialize<JsonElement>(await read.Content.ReadAsByteArrayAsync());
        }
        async Task<JsonElement> Change(string action, JsonElement view, Guid commandId, HttpStatusCode expected = HttpStatusCode.OK)
        {
            using var request = BoundRequest(cookies, path, new { commandId, action, reason = "核对迭代路由和原决定" });
            request.Headers.TryAddWithoutValidation("If-Match", view.GetProperty("etag").GetString());
            using var response = await host.Send(request);
            Assert.Equal(expected, response.StatusCode);
            return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsByteArrayAsync());
        }
        var before = await ReadRoute();
        await Change("ACTIVATE", before, Guid.NewGuid(), HttpStatusCode.Conflict);
        var prepare = Guid.NewGuid();
        var receipt = await Change("PREPARE", before, prepare);
        Assert.Equal("PREPARED", receipt.GetProperty("state").GetString());
        Assert.Equal(receipt.GetRawText(), (await Change("PREPARE", before, prepare)).GetRawText());
        await Change("PAUSE", before, prepare, HttpStatusCode.Conflict);
        await Change("ACTIVATE", before, Guid.NewGuid(), HttpStatusCode.PreconditionFailed);
        await Change("ACTIVATE", await ReadRoute(), Guid.NewGuid());
        await CheckSource();
        Assert.Equal("ACTIVE", (await routeOwner.OwnerRouteAsync(binding.BindingId)).State);
        await IterationVote(harness, fixture);
        var receiver = await IterationReceiver(harness, fixture);
        var identity = receiver.Authority.Identity;
        var transport = new DecisionTransport(new(ScopeEnvironment, harness.Tenant, identity.Principal, identity.Client,
            "https://workflow.example", "https://iteration.example", "SIMULATED", "DEMO", ApprovalBusinessProfileV2.IterationOwner),
            async (eventId, bytes, query, cancellation) =>
            {
                Assert.Equal(receiver.Payload, bytes);
                var result = query ? await receiver.Receiver.ReceivedAsync(eventId, cancellation) : await receiver.Receiver.ReceiveAsync(bytes, cancellation);
                return new(result.Status, ApprovalCanonicalV2.Bytes(result.Body));
            });
        var worker = new ApprovalDecisionDeliveryV2(harness.Db, ScopeFence(harness), transport, ApprovalBusinessProfileV2.IterationOwner);
        await Change("PAUSE", await ReadRoute(), Guid.NewGuid());
        Assert.Equal("IDLE_OR_DISABLED", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal(0, transport.Queries + transport.Posts);
        await Change("PREPARE", await ReadRoute(), Guid.NewGuid());
        await Change("ACTIVATE", await ReadRoute(), Guid.NewGuid());
        Assert.Equal("RECEIVED", (await worker.RunAsync(harness.Tenant)).State);
        Assert.Equal(1, transport.Posts);
        var owner = IterationReviews(harness, fixture.Source.Files);
        var iteration = fixture.Source.Context.IterationId;
        var context = await owner.ApplicationAsync(iteration, fixture.Submission);
        var apply = new IterationApplicationCommandV1(Guid.NewGuid(), fixture.Submission, null, "核对原业务应用");
        var applied = await owner.ApplyAsync(iteration, context.Etag, apply);
        Assert.Equal("APPLIED", applied.Receipt.Application);
        for (var count = 0; count < 10; count++)
        {
            Assert.Equal(200, (await receiver.Receiver.ReceiveAsync(receiver.Payload)).Status);
            Assert.Equal(applied, await owner.ApplyAsync(iteration, context.Etag, apply));
        }
        Assert.Equal("REVIEW_APPROVED", (await Iterations(harness, fixture.Source.Files).ReadAsync(iteration)).Body.Iteration!.Stage);
        Assert.Equal("1", applied.Receipt.ReceiptRevision);
        Assert.Equal("ACTIVE", (await ReadRoute()).GetProperty("state").GetString());
    }
}
