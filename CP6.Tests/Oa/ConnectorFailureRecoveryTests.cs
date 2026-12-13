using System.Text.Json;
using System.Data.Common;
using System.Net;
using CP6.Core.Services.Common;
using CP6.Core.Services.Wf;
using CP6.Entity.DomainModels.Wf;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task FailurePeople(Harness h)
    {
        await ConnPeople(h);
        await EngineeringAction(h, "oa-connector-recovery", "conn.history");
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_dispatch_list_hides_originals_without_history()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await ConnPeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "dispatch-history-gate");
        var job = await DispatchJob(h, root, "dispatch-history-gate");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        using var client = DispatchHttp();
        Assert.Equal(1, await DispatchWorker(h.Db, [ResultParticipant(h, root, wire, client)])
            .ScanOnceAsync(DateTime.UtcNow, "dispatch-before-history"));

        var route = DispatchesRoute(root);
        using var before = await maker.Send(route);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var absent = await before.Content.ReadAsByteArrayAsync();
        var assessment = Guid.NewGuid();
        var terminal = Guid.NewGuid();
        var receipt = Guid.NewGuid();
        // 仅追加合成原件，保持原派发、作业和运输观察不变，比较同一列表的原始响应。
        await using (var write = await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_oa_conn_v1.result_assessments(tenant_id,environment_id,job_id,id,attempt,effect_knowledge,retryability,proof_ref)
                SELECT tenant_id,environment_id,job_id,{assessment},attempt,'NO_EFFECT_PROVEN','DO_NOT_RETRY','history-fixture/1'
                FROM cp6_oa_conn_v1.dispatch_observations
                WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND job_id={job.Id};
                INSERT INTO cp6_oa_conn_v1.terminal_failures(tenant_id,environment_id,job_id,id,assessment_id,reason)
                VALUES({h.Tenant},{ScopeEnvironment},{job.Id},{terminal},{assessment},'RELIABLE_REJECTION');
                INSERT INTO cp6_oa_conn_v1.failure_applications(tenant_id,environment_id,job_id,failure_id,receipt_id,
                    state,node_after,attempt,authority_epoch,authority_revision)
                SELECT tenant_id,environment_id,job_id,{terminal},{receipt},'APPLIED_SUSPENDED',node_id,first_attempt,authority_epoch,authority_revision
                FROM cp6_oa_conn_v1.dispatch_admissions
                WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND job_id={job.Id};
                INSERT INTO cp6_oa_conn_v1.failure_outbox(tenant_id,environment_id,job_id,receipt_id)
                VALUES({h.Tenant},{ScopeEnvironment},{job.Id},{receipt})
                """);
            await write.CommitAsync();
        }

        using var hidden = await maker.Send(route);
        Assert.Equal(HttpStatusCode.OK, hidden.StatusCode);
        Assert.Equal(absent, await hidden.Content.ReadAsByteArrayAsync());
        var publicEntry = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("HTTP_ACK", publicEntry.GetProperty("transportState").GetString());
        foreach (var property in new[] { "assessmentId", "effectKnowledge", "retryability", "terminalFailureId",
                     "terminalFailureReason", "failureApplication", "failureReceiptId" })
            Assert.False(publicEntry.TryGetProperty(property, out _), property);

        await EngineeringAction(h, "oa-flow-admin", "conn.history");
        using var wrongCatalog = await maker.Send(route);
        Assert.Equal(HttpStatusCode.OK, wrongCatalog.StatusCode);
        Assert.Equal(absent, await wrongCatalog.Content.ReadAsByteArrayAsync());
        await EngineeringAction(h, "oa-connector-recovery", "conn.history");
        var visible = await ResultDispatch(maker, root, job.Id);
        Assert.Equal(assessment, visible.GetProperty("assessmentId").GetGuid());
        Assert.Equal("NO_EFFECT_PROVEN", visible.GetProperty("effectKnowledge").GetString());
        Assert.Equal("DO_NOT_RETRY", visible.GetProperty("retryability").GetString());
        Assert.Equal(terminal, visible.GetProperty("terminalFailureId").GetGuid());
        Assert.Equal("RELIABLE_REJECTION", visible.GetProperty("terminalFailureReason").GetString());
        Assert.Equal("APPLIED_SUSPENDED", visible.GetProperty("failureApplication").GetString());
        Assert.Equal(receipt, visible.GetProperty("failureReceiptId").GetGuid());
        var detail = await maker.Data($"jobs/{job.Id:D}/context");
        Assert.Equal(receipt, detail.GetProperty("failureReceiptId").GetGuid());
        var historyMenu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "oa-connector-recovery");
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == historyMenu.MenuId && r.RoleId == 72 && r.ActionCode == "conn.history")
            .ExecuteDeleteAsync();
        using var revoked = await maker.Send(route);
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        Assert.Equal(absent, await revoked.Content.ReadAsByteArrayAsync());
        await maker.Reject($"jobs/{job.Id:D}/context", null, HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailure_failed_and_not_observed_are_unknown_and_cannot_retry()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-unknown");
        var job = await DispatchJob(h, root, "failure-unknown");
        await h.Db.Wf_ServiceJobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(rows => rows.SetProperty(j => j.MaxAttempts, 3));
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "provider-failed";
        wire.FirstQueryNotObserved = true;
        using var http = new HttpClient();
        var scanner = DispatchWorker(h.Db, [ResultParticipant(h, root, wire, http)]);
        var now = DateTime.UtcNow;

        Assert.Equal(1, await scanner.ScanOnceAsync(now, "failed-reply"));
        Assert.Equal(1, await scanner.ScanOnceAsync(now.AddMinutes(1), "not-observed"));
        Assert.Single(wire.Sends);
        Assert.Single(wire.Queries);
        Assert.Equal(1, wire.Effects);
        var original = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("NOT_OBSERVED", original.GetProperty("originalQueryState").GetString());
        Assert.Equal("UNKNOWN", original.GetProperty("effectKnowledge").GetString());
        Assert.Equal("HOLD", original.GetProperty("retryability").GetString());
        Assert.Equal("NOT_REQUIRED", original.GetProperty("failureApplication").GetString());
        Assert.Equal(FlowInstanceStatus.Running,
            await h.Db.Wf_FlowInstances.Where(i => i.Id == job.InstanceId).Select(i => i.Status).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_confirmed_partial_effect_blocks_later_contradictory_retry_proof()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "partial-effect-hold");
        var job = await DispatchJob(h, root, "partial-effect-hold");
        await h.Db.Wf_ServiceJobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(rows => rows.SetProperty(j => j.MaxAttempts, 3));
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-effect-occurred/1";
        wire.QueryFailureObservation = "simulated-no-effect-retry/1";
        using var http = DispatchHttp();
        var scanner = DispatchWorker(h.Db, [ResultParticipant(h, root, wire, http)]);
        var now = DateTime.UtcNow;
        Assert.Equal(1, await scanner.ScanOnceAsync(now, "verified-partial-effect"));
        Assert.Equal(1, await scanner.ScanOnceAsync(now.AddMinutes(1), "contradictory-no-effect-proof"));
        var record = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("EFFECT_OCCURRED", record.GetProperty("effectKnowledge").GetString());
        Assert.Equal("HOLD", record.GetProperty("retryability").GetString());
        Assert.Equal(JsonValueKind.Null, record.GetProperty("terminalFailureId").ValueKind);
        Assert.Single(wire.Sends);
        Assert.Single(wire.Queries);
        Assert.Equal(1, wire.Effects);
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailure_pending_job_cannot_bypass_frozen_failure_to_call_or_apply_success()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-pending");
        var job = await DispatchJob(h, root, "failure-pending");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-denied/1";
        using var http = new HttpClient();
        var scanner = DispatchWorker(h.Db, [ResultParticipant(h, root, wire, http)]);
        var now = DateTime.UtcNow;

        Assert.Equal(1, await scanner.ScanOnceAsync(now, "terminal-first"));
        var first = await ResultDispatch(maker, root, job.Id);
        wire.QueryResultPayload = OriginalConnectorResult();
        wire.ReportContradictoryResult = true;
        await h.Db.Wf_ServiceJobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(rows => rows
            .SetProperty(j => j.Status, ServiceJobStatus.Pending)
            .SetProperty(j => j.NextAttemptAtUtc, now));
        await scanner.ScanOnceAsync(now.AddMinutes(1), "forced-pending");

        Assert.Single(wire.Sends);
        Assert.Empty(wire.Queries);
        var second = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("APPLIED_SUSPENDED", second.GetProperty("failureApplication").GetString());
        Assert.Equal(first.GetProperty("terminalFailureId").GetGuid(), second.GetProperty("terminalFailureId").GetGuid());
        Assert.Equal(first.GetProperty("failureReceiptId").GetGuid(), second.GetProperty("failureReceiptId").GetGuid());
        Assert.Null(await ResumeReceipt(h, job.Id));
        Assert.Equal(FlowInstanceStatus.Suspended,
            await h.Db.Wf_FlowInstances.Where(i => i.Id == job.InstanceId).Select(i => i.Status).SingleAsync());
        var token = await h.Db.Wf_FlowTokens.Where(t => t.Id == job.TokenId).Select(t => new { t.Status, t.NodeId }).SingleAsync();
        Assert.Equal((FlowTokenStatus.Active, job.NodeId), (token.Status, token.NodeId));
        Assert.Equal(ServiceJobStatus.Failed,
            await h.Db.Wf_ServiceJobs.Where(j => j.Id == job.Id).Select(j => j.Status).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public Task OaConnFailureRoute_unique_pinned_error_edge_is_applied_once() => CheckErrorEdges(["on-error"], "APPLIED_ERROR_EDGE");

    [CurrentPermissionPostgresFact]
    public Task OaConnFailureRoute_ambiguous_pinned_error_edges_do_not_take_any_edge() =>
        CheckErrorEdges(["error-one", "error-two"], "INTEGRITY_HOLD");

    private async Task CheckErrorEdges(string[] targets, string expected)
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-edge");
        var job = await DispatchJob(h, root, "failure-edge", failureTargets: targets);
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-denied/1";
        using var http = new HttpClient();
        var scanner = DispatchWorker(h.Db, [ResultParticipant(h, root, wire, http)]);
        var now = DateTime.UtcNow;

        await scanner.ScanOnceAsync(now, "failure-route");
        await scanner.ScanOnceAsync(now.AddMinutes(1), "failure-route-rescan");

        var projection = await ResultDispatch(maker, root, job.Id);
        Assert.Equal(expected, projection.GetProperty("failureApplication").GetString());
        Assert.NotEqual(Guid.Empty, projection.GetProperty("terminalFailureId").GetGuid());
        Assert.Equal(targets.Length == 1 ? targets[0] : job.NodeId,
            await h.Db.Wf_FlowTokens.Where(t => t.Id == job.TokenId).Select(t => t.NodeId).SingleAsync());
        Assert.Single(wire.Sends);
        Assert.Empty(wire.Queries);
        Assert.Null(await ResumeReceipt(h, job.Id));
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_confirmed_no_effect_retries_only_the_original_bytes_and_keys()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-retry");
        var job = await DispatchJob(h, root, "failure-retry");
        await h.Db.Wf_ServiceJobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(rows => rows.SetProperty(j => j.MaxAttempts, 2));
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-retry/1";
        using var http = new HttpClient();
        var scanner = DispatchWorker(h.Db, [ResultParticipant(h, root, wire, http)]);
        var now = DateTime.UtcNow;

        Assert.Equal(1, await scanner.ScanOnceAsync(now, "retriable-verdict"));
        var held = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("NO_EFFECT_PROVEN", held.GetProperty("effectKnowledge").GetString());
        Assert.Equal("RETRY_ALLOWED", held.GetProperty("retryability").GetString());
        Assert.Equal(JsonValueKind.Null, held.GetProperty("terminalFailureId").ValueKind);

        wire.FailureObservation = null;
        wire.ResultPayload = OriginalConnectorResult();
        Assert.Equal(1, await scanner.ScanOnceAsync(now.AddMinutes(1), "same-key-retry"));

        var requests = wire.Sends.ToArray();
        Assert.Equal(2, requests.Length);
        Assert.Equal((requests[0].Effect, requests[0].Transport, requests[0].Digest),
            (requests[1].Effect, requests[1].Transport, requests[1].Digest));
        Assert.Equal(requests[0].Body, requests[1].Body);
        Assert.Single(requests.Select(x => x.Effect).Distinct());
        Assert.Equal(1, wire.Effects);
        Assert.Empty(wire.Queries);
        Assert.NotNull(await ResumeReceipt(h, job.Id));
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_refusal_freezes_after_original_attempt_budget_or_retry_window_expires()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-bounds");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-retry/1";
        using var http = DispatchHttp();
        var participant = ResultParticipant(h, root, wire, http);
        var scanner = DispatchWorker(h.Db, [participant]);
        var exhausted = await DispatchJob(h, root, "failure-bounds");
        Assert.Equal(1, await scanner.ScanOnceAsync(DateTime.UtcNow, "one-original-attempt"));
        var budgetResult = await ResultDispatch(maker, root, exhausted.Id);
        Assert.Equal("RETRIES_EXHAUSTED", budgetResult.GetProperty("terminalFailureReason").GetString());
        Assert.Equal("APPLIED_SUSPENDED", budgetResult.GetProperty("failureApplication").GetString());
        Assert.Single(wire.Sends);

        var expiring = await DispatchJob(h, root, "failure-bounds");
        await h.Db.Wf_ServiceJobs.Where(j => j.Id == expiring.Id).ExecuteUpdateAsync(rows => rows.SetProperty(j => j.MaxAttempts, 3));
        participant.RetryRetention = TimeSpan.FromMilliseconds(250);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.HoldReply = release.Task;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var pending = scanner.ScanOnceAsync(DateTime.UtcNow, "expiring-original-window", limit.Token);
        try
        {
            await WaitForResult(() => observer.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_oa_conn_v1.dispatch_admissions
                  WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND job_id={expiring.Id}
                    AND idempotency_until<=clock_timestamp()) AS "Value"
                """).SingleAsync(limit.Token));
        }
        finally { release.TrySetResult(); }
        Assert.Equal(1, await pending);
        var windowResult = await ResultDispatch(maker, root, expiring.Id);
        Assert.Equal("RETRY_WINDOW_EXPIRED", windowResult.GetProperty("terminalFailureReason").GetString());
        Assert.Equal("APPLIED_SUSPENDED", windowResult.GetProperty("failureApplication").GetString());
        Assert.Equal(2, wire.Sends.Count);
        Assert.Empty(wire.Queries);
        Assert.Equal(0, wire.Effects);
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_crash_after_terminal_commit_recovers_without_transport()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-crash");
        var job = await DispatchJob(h, root, "failure-crash");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-denied/1";
        var (initial, firstPid) = StartDispatchProcess(h, root, wire, job.Id, result: true, pauseApply: true);
        Guid? terminal = null;
        using (initial)
        {
            try
            {
                await WaitForResult(async () => (terminal = await h.Db.Database.SqlQuery<Guid?>($"""
                    SELECT id AS "Value" FROM cp6_oa_conn_v1.terminal_failures
                    WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND job_id={job.Id}
                    """).SingleOrDefaultAsync()) != null);
            }
            finally
            {
                if (!initial.HasExited) initial.Kill(entireProcessTree: true);
                await initial.WaitForExitAsync();
            }
        }
        var pending = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("PENDING", pending.GetProperty("failureApplication").GetString());
        Assert.Equal(terminal, pending.GetProperty("terminalFailureId").GetGuid());
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("failureReceiptId").ValueKind);
        Assert.Equal(FlowInstanceStatus.Running,
            await h.Db.Wf_FlowInstances.Where(i => i.Id == job.InstanceId).Select(i => i.Status).SingleAsync());

        await ExpireResultClaim(h, job.Id);
        var (replacement, secondPid) = StartDispatchProcess(h, root, wire, job.Id, result: true);
        using (replacement)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(55));
                await replacement.WaitForExitAsync(limit.Token);
                Assert.Equal(0, replacement.ExitCode);
            }
            finally
            {
                if (!replacement.HasExited) replacement.Kill(entireProcessTree: true);
                await replacement.WaitForExitAsync();
            }
        }
        Assert.NotEqual(await File.ReadAllTextAsync(firstPid), await File.ReadAllTextAsync(secondPid));
        var applied = await ResultDispatch(maker, root, job.Id);
        Assert.Equal(terminal, applied.GetProperty("terminalFailureId").GetGuid());
        Assert.Equal("APPLIED_SUSPENDED", applied.GetProperty("failureApplication").GetString());
        var receipt = applied.GetProperty("failureReceiptId").GetGuid();
        Assert.Equal(receipt, (await ResultDispatch(maker, root, job.Id)).GetProperty("failureReceiptId").GetGuid());
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_oa_conn_v1.failure_outbox
            WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND job_id={job.Id} AND receipt_id={receipt}
            """).SingleAsync());
        Assert.Single(wire.Sends);
        Assert.Empty(wire.Queries);
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_late_success_is_retained_and_quarantined_after_current_epoch_freezes_failure()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-late-success");
        var job = await DispatchJob(h, root, "failure-late-success");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.ResultPayload = OriginalConnectorResult();
        wire.QueryFailureObservation = "simulated-no-effect-denied/1";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.HoldReply = release.Task;
        using var http = DispatchHttp();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        await using var oldDb = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var currentDb = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var provider = ResultParticipant(h, root, wire, http);
        var now = DateTime.UtcNow;
        var old = DispatchWorker(oldDb, [provider]).ScanOnceAsync(now, "late-failure-previous", limit.Token);
        JsonElement applied;
        try
        {
            await wire.Arrived.Task.WaitAsync(limit.Token);
            Assert.Equal(1, await DispatchWorker(currentDb, [provider]).ScanOnceAsync(
                now + WfServiceJobService.LeaseDuration + TimeSpan.FromSeconds(1), "late-failure-current", limit.Token));
            applied = await ResultDispatch(maker, root, job.Id);
            Assert.Equal("APPLIED_SUSPENDED", applied.GetProperty("failureApplication").GetString());
        }
        finally
        {
            release.TrySetResult();
            Assert.Equal(0, await old);
        }

        Assert.Equal(wire.ResultPayload, await ReadConnectorResult(h, job.Id));
        Assert.Equal("RESULT_CONFLICT_QUARANTINED", await h.Db.Database.SqlQuery<string>($"""
            SELECT reason AS "Value" FROM cp6_oa_conn_v1.result_quarantine
            WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND job_id={job.Id}
            """).SingleAsync());
        var after = await ResultDispatch(maker, root, job.Id);
        Assert.Equal(applied.GetProperty("terminalFailureId").GetGuid(), after.GetProperty("terminalFailureId").GetGuid());
        Assert.Equal(applied.GetProperty("failureReceiptId").GetGuid(), after.GetProperty("failureReceiptId").GetGuid());
        Assert.Equal("RESULT_CONFLICT_QUARANTINED", after.GetProperty("resultState").GetString());
        var recoveryMenu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "oa-connector-recovery");
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == recoveryMenu.MenuId && r.RoleId == 72 && r.ActionCode == "conn.history")
            .ExecuteDeleteAsync();
        var quarantined = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("QUARANTINED", quarantined.GetProperty("resultState").GetString());
        Assert.False(quarantined.TryGetProperty("terminalFailureId", out _));
        Assert.Null(await ResumeReceipt(h, job.Id));
        Assert.Single(wire.Sends);
        Assert.Single(wire.Queries);
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_ready_cut_excludes_uncommitted_terminal_evidence_on_both_connections()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-committed-cut");
        var job = await DispatchJob(h, root, "failure-committed-cut");
        await h.Db.Wf_ServiceJobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(rows => rows.SetProperty(j => j.MaxAttempts, 3));
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-retry/1";
        using var http = DispatchHttp();
        Assert.Equal(1, await DispatchWorker(h.Db, [ResultParticipant(h, root, wire, http)])
            .ScanOnceAsync(DateTime.UtcNow, "failure-cut-assessment"));
        var assessment = (await ResultDispatch(maker, root, job.Id)).GetProperty("assessmentId").GetGuid();
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_oa_conn_v1.terminal_failures(tenant_id,environment_id,job_id,id,assessment_id,reason)
            VALUES({h.Tenant},{ScopeEnvironment},{job.Id},{Guid.NewGuid()},{assessment},'RETRY_WINDOW_EXPIRED')
            """);
        Assert.False(await ReadyFailureAtCurrentCut(h.Db, job.Id));
        Assert.False(await ReadyFailureAtCurrentCut(observer, job.Id));
        var cut = await observer.Database.SqlQueryRaw<string>("SELECT pg_current_snapshot()::text AS \"Value\"").SingleAsync();
        await tx.CommitAsync();
        Assert.True(await ReadyFailureAtCurrentCut(observer, job.Id));
        Assert.False(await observer.Database.SqlQuery<bool>($"""
            SELECT pg_visible_in_snapshot(writer_xid,{cut}::pg_snapshot) AS "Value"
            FROM cp6_oa_conn_v1.terminal_failures WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND job_id={job.Id}
            """).SingleAsync());
        Assert.Single(wire.Sends);
    }

    private static Task<bool> ReadyFailureAtCurrentCut(CP6.Core.EFDbContext.CP6Context db, Guid job) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT FROM cp6_oa_conn_v1.pending_result_jobs
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={ScopeEnvironment} AND job_id={job}) AS "Value"
        """).SingleAsync();

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_lost_commit_response_reads_the_existing_failure_receipt()
    {
        var hook = new StartWriteHook();
        var commit = new CommitFault();
        await using var h = await Seed(hook, commit);
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-commit-response");
        var job = await DispatchJob(h, root, "failure-commit-response");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-denied/1";
        using var http = DispatchHttp();
        var scanner = DispatchWorker(h.Db, [ResultParticipant(h, root, wire, http)]);
        var now = DateTime.UtcNow;
        var armed = false;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("INSERT INTO cp6_oa_conn_v1.failure_outbox", StringComparison.Ordinal))
                armed = commit.Armed = true;
            return Task.CompletedTask;
        };

        Assert.Equal(0, await scanner.ScanOnceAsync(now, "lost-failure-commit"));
        hook.Before = null;
        Assert.True(armed);
        Assert.False(commit.Armed);
        var committed = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("APPLIED_SUSPENDED", committed.GetProperty("failureApplication").GetString());
        var receipt = committed.GetProperty("failureReceiptId").GetGuid();
        Assert.Equal(0, await scanner.ScanOnceAsync(now.AddMinutes(10), "observe-original-failure"));
        Assert.Equal(receipt, (await ResultDispatch(maker, root, job.Id)).GetProperty("failureReceiptId").GetGuid());
        Assert.Single(wire.Sends);
        Assert.Empty(wire.Queries);
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_outbox_omission_rolls_back_receipt_job_and_token_then_reuses_the_terminal_fact()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-outbox-rollback");
        var job = await DispatchJob(h, root, "failure-outbox-rollback");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-denied/1";
        using var http = DispatchHttp();
        var scanner = DispatchWorker(h.Db, [ResultParticipant(h, root, wire, http)]);
        var omitted = false;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("INSERT INTO cp6_oa_conn_v1.failure_outbox", StringComparison.Ordinal))
            {
                omitted = true;
                command.CommandText = "SELECT 1";
            }
            return Task.CompletedTask;
        };

        Assert.Equal(0, await scanner.ScanOnceAsync(DateTime.UtcNow, "omit-failure-outbox"));
        hook.Before = null;
        Assert.True(omitted);
        var pending = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("PENDING", pending.GetProperty("failureApplication").GetString());
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("failureReceiptId").ValueKind);
        Assert.Equal(FlowInstanceStatus.Running,
            await h.Db.Wf_FlowInstances.Where(i => i.Id == job.InstanceId).Select(i => i.Status).SingleAsync());
        Assert.Equal(ServiceJobStatus.Running, await h.Db.Wf_ServiceJobs.Where(j => j.Id == job.Id).Select(j => j.Status).SingleAsync());
        await ExpireResultClaim(h, job.Id);
        Assert.Equal(1, await scanner.ScanOnceAsync(DateTime.UtcNow, "recover-failure-outbox"));
        var applied = await ResultDispatch(maker, root, job.Id);
        Assert.Equal(pending.GetProperty("terminalFailureId").GetGuid(), applied.GetProperty("terminalFailureId").GetGuid());
        Assert.Equal("APPLIED_SUSPENDED", applied.GetProperty("failureApplication").GetString());
        Assert.NotEqual(Guid.Empty, applied.GetProperty("failureReceiptId").GetGuid());
        Assert.Single(wire.Sends);
        Assert.Empty(wire.Queries);
    }

    [TenantManagementPostgresTheory]
    [InlineData("40001")]
    [InlineData("40P01")]
    public async Task OaConnFailureRoute_serialization_rollback_reacquires_the_instance_and_reuses_original_failure(string sqlState)
    {
        var monitor = new FailureInstanceLock();
        await using var h = await Seed(monitor);
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-serialization");
        var job = await DispatchJob(h, root, "failure-serialization");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-denied/1";
        using var http = DispatchHttp();
        var provider = ResultParticipant(h, root, wire, http);
        provider.AllowApply = false;
        var diagnostics = new FailureWorkerDiagnostics();
        var scanner = DispatchWorkerWithRecorder(h.Db, [provider], null, logger: diagnostics);
        Assert.Equal(0, await scanner.ScanOnceAsync(DateTime.UtcNow, "freeze-before-serialization"));
        var pending = await ResultDispatch(maker, root, job.Id);
        var earlierLocks = monitor.Calls;
        provider.AllowApply = true;
        var injected = false;
        monitor.BeforeRead = async (command, ct) =>
        {
            if (!injected && command.CommandText.Contains("UPDATE", StringComparison.Ordinal) &&
                command.CommandText.Contains("\"Wf_FlowInstance\"", StringComparison.Ordinal) &&
                !command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal))
            {
                injected = true;
                await using var fault = command.Connection!.CreateCommand();
                fault.Transaction = command.Transaction;
                fault.CommandText = "DO $$ BEGIN RAISE EXCEPTION USING ERRCODE='" + sqlState +
                    "', MESSAGE='failure route transaction probe'; END $$";
                await fault.ExecuteNonQueryAsync(ct);
            }
        };

        var processed = await scanner.ScanOnceAsync(DateTime.UtcNow, "relock-after-serialization");
        monitor.BeforeRead = null;
        Assert.True(injected);
        Assert.True(processed == 1, string.Join(" → ", diagnostics.ExceptionTypes));
        Assert.Equal(2, monitor.Calls - earlierLocks);
        var applied = await ResultDispatch(maker, root, job.Id);
        Assert.Equal(pending.GetProperty("terminalFailureId").GetGuid(), applied.GetProperty("terminalFailureId").GetGuid());
        Assert.NotEqual(Guid.Empty, applied.GetProperty("failureReceiptId").GetGuid());
        Assert.Single(wire.Sends);
        Assert.Empty(wire.Queries);
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_locks_the_same_physical_instance_once_per_application_transaction()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await FailurePeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-instance-lock");
        var job = await DispatchJob(h, root, "failure-instance-lock");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-denied/1";
        using var http = DispatchHttp();
        var provider = ResultParticipant(h, root, wire, http);
        provider.AllowApply = false;
        Assert.Equal(0, await DispatchWorker(h.Db, [provider]).ScanOnceAsync(DateTime.UtcNow, "freeze-for-lock-probe"));
        Assert.Equal("PENDING", (await ResultDispatch(maker, root, job.Id)).GetProperty("failureApplication").GetString());
        await ExpireResultClaim(h, job.Id);
        provider.AllowApply = true;

        var monitor = new FailureInstanceLock();
        await using var holder = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var worker = server.Context(new TenantContext { CurrentTenantId = h.Tenant }, null, monitor);
        await using var tx = await holder.Database.BeginTransactionAsync();
        Assert.Equal(job.InstanceId, await holder.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM public."Wf_FlowInstance"
            WHERE "TenantId"={h.Tenant} AND "Id"={job.InstanceId} FOR UPDATE
            """).SingleAsync());
        var heldBy = ((Npgsql.NpgsqlConnection)holder.Database.GetDbConnection()).ProcessID;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var application = DispatchWorker(worker, [provider]).ScanOnceAsync(DateTime.UtcNow, "apply-after-instance-lock", limit.Token);
        try
        {
            var waiting = await monitor.Backend.Task.WaitAsync(limit.Token);
            await WaitForResult(() => observer.Database.SqlQuery<bool>($"""
                SELECT {heldBy}=ANY(pg_blocking_pids({waiting})) AS "Value"
                """).SingleAsync(limit.Token));
            Assert.Equal(1, monitor.Calls);
        }
        finally
        {
            await tx.RollbackAsync();
        }
        Assert.Equal(1, await application);
        Assert.Equal(1, monitor.Calls);
        Assert.Equal("APPLIED_SUSPENDED", (await ResultDispatch(maker, root, job.Id)).GetProperty("failureApplication").GetString());
        Assert.Single(wire.Sends);
        Assert.Empty(wire.Queries);
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_native_app_waits_for_its_recorder_then_suspends_without_a_decision()
    {
        await using var h = await Seed();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        ConnApi maker = null!;
        ConnResource root = null!;
        var prepared = await IntakeSetup(h, beforeFreeze: async () =>
        {
            await FailurePeople(h);
            await EngineeringAction(h, "oa-inbox", "approve");
            await EngineeringAction(h, "oa-inbox", "query");
            var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "oa-inbox");
            if (!await h.Db.Sys_RoleMenus.AnyAsync(x => x.RoleId == 72 && x.MenuId == menu.MenuId))
            {
                h.Db.Sys_RoleMenus.Add(new() { RoleId = 72, MenuId = menu.MenuId });
                await h.Db.SaveChangesAsync();
                h.Db.ChangeTracker.Clear();
            }
            maker = new ConnApi(host, await Login(host, h));
            root = await CreateResultConnector(h, maker, "app-terminal-failure");
        });
        var schema = JsonSerializer.Serialize(new
        {
            start = "s",
            nodes = new object[]
            {
                new { id = "s", type = "start" },
                new { id = "a", type = "approval", approverStrategy = "Role", approverRoleId = 73, countersign = "all" },
                new { id = "dispatch", type = "serviceTask", serviceKind = "webApi", serviceConnectorName = "app-terminal-failure",
                    serviceConnectorPin = new { sourceKind = "TENANT", rootId = root.Id, versionId = root.Version, operation = "lookup-v1" } },
                new { id = "e", type = "end" }
            },
            edges = new[] { new { from = "s", to = "a" }, new { from = "a", to = "dispatch" }, new { from = "dispatch", to = "e" } }
        });
        var (_, first, second) = await DecisionSetup(h, schema, prepared: prepared);
        foreach (var id in new[] { first, second })
        {
            var actor = DecisionActor(h, id);
            var voted = await Vote(actor, await DecisionInput(actor));
            Assert.Null(voted.Result.DecisionId);
        }

        var job = await h.Db.Wf_ServiceJobs.AsNoTracking().SingleAsync();
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-denied/1";
        using var http = DispatchHttp();
        var participant = ResultParticipant(h, root, wire, http);
        Assert.Equal(0, await DispatchWorker(h.Db, [participant]).ScanOnceAsync(DateTime.UtcNow, "failure-without-app-recorder"));
        var pending = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("PENDING", pending.GetProperty("failureApplication").GetString());
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("failureReceiptId").ValueKind);
        Assert.Equal(FlowInstanceStatus.Running,
            await h.Db.Wf_FlowInstances.Where(i => i.Id == job.InstanceId).Select(i => i.Status).SingleAsync());

        Assert.Equal(1, await DispatchWorkerWithRecorder(h.Db, [participant], Decisions(h))
            .ScanOnceAsync(DateTime.UtcNow, "failure-with-app-recorder"));
        var applied = await ResultDispatch(maker, root, job.Id);
        Assert.Equal("APPLIED_SUSPENDED", applied.GetProperty("failureApplication").GetString());
        Assert.Equal(pending.GetProperty("terminalFailureId").GetGuid(), applied.GetProperty("terminalFailureId").GetGuid());
        var failureReceipt = applied.GetProperty("failureReceiptId").GetGuid();
        Assert.NotEqual(Guid.Empty, failureReceipt);
        Assert.Equal(FlowInstanceStatus.Suspended,
            await h.Db.Wf_FlowInstances.Where(i => i.Id == job.InstanceId).Select(i => i.Status).SingleAsync());
        Assert.Equal(job.Id, await h.Db.Database.SqlQuery<Guid>($"""
            SELECT resource_id AS "Value" FROM cp6_native_tasks_v2.commands
            WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND id={failureReceipt}
              AND completed AND convert_from(raw_body,'UTF8')::jsonb->>'kind'='FAILURE_ROUTE'
            """).SingleAsync());
        Assert.Empty(await h.Db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM cp6_approval_decision_v2.decisions WHERE tenant_id={h.Tenant}
            """).ToArrayAsync());
        Assert.Single(wire.Sends);
        Assert.Empty(wire.Queries);
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_original_lookup_denial_matches_missing_and_job_version_is_bound_to_target()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await ConnPeople(h);
        await EngineeringAction(h, "oa-connector-recovery", "conn.history");
        await EngineeringAction(h, "oa-connector-recovery", "conn.recovery");
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-recovery-rights");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "simulated-no-effect-denied/1";
        using var http = DispatchHttp();
        var scanner = DispatchWorker(h.Db, [ResultParticipant(h, root, wire, http)]);
        var a = await DispatchJob(h, root, "failure-recovery-rights");
        Assert.Equal(1, await scanner.ScanOnceAsync(DateTime.UtcNow, "recover-a"));
        var b = await DispatchJob(h, root, "failure-recovery-rights");
        Assert.Equal(1, await scanner.ScanOnceAsync(DateTime.UtcNow, "recover-b"));

        var aContext = await maker.Data($"jobs/{a.Id:D}/context");
        var bContext = await maker.Data($"jobs/{b.Id:D}/context");
        var aVersion = aContext.GetProperty("version").GetString()!;
        var bVersion = bContext.GetProperty("version").GetString()!;
        var recover = $"jobs/{b.Id:D}/recoveries";
        var query = new { originalInvocationRef = b.Id.ToString("D"), recoveryKind = "QUERY_ORIGINAL",
            basisRef = bContext.GetProperty("originalQueryBasis").GetString(), reason = "从原键核对已冻结终态" };
        await maker.Reject(recover, ConnCmd(aVersion, query), HttpStatusCode.PreconditionFailed, "CONTROL_CHANGED");
        await maker.Reject(recover, ConnCmd(bVersion, query with { originalInvocationRef = b.Id.ToString("B").ToUpperInvariant() }),
            HttpStatusCode.BadRequest, "COMMAND_SHAPE_INVALID");
        var command = ConnCmd(bVersion, query);
        var queried = await maker.Data(recover, command);
        Assert.Equal("OBSERVED", queried.GetProperty("outcome").GetString());
        Assert.Equal(queried.GetRawText(), (await maker.Data(recover, command)).GetRawText());

        var failure = bContext.GetProperty("terminalFailureId").GetGuid();
        await maker.Reject(recover, ConnCmd(bVersion, new
        {
            originalInvocationRef = b.Id.ToString("D"), recoveryKind = "APPLY_KNOWN_RESULT", applicationKind = "TERMINAL_FAILURE",
            terminalFailureRef = failure.ToString("D"), basisRef = failure.ToString("D"), reason = "验证恢复授权不代节点授权"
        }), HttpStatusCode.Forbidden, "ACTION_FORBIDDEN");

        object ApplyFailure(Guid reference) => ConnCmd(bVersion, new
        {
            originalInvocationRef = b.Id.ToString("D"), recoveryKind = "APPLY_KNOWN_RESULT", applicationKind = "TERMINAL_FAILURE",
            terminalFailureRef = reference.ToString("D"), basisRef = reference.ToString("D"), reason = "核对失败原件可见性"
        });
        await EngineeringAction(h, "oa-connector-recovery", "conn.failure.apply");
        using var missingFailure = await maker.Send(recover, ApplyFailure(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, missingFailure.StatusCode);
        using var missing = await maker.Send($"connector-invocations/{Guid.NewGuid():D}/results");
        await using var foreign = await Seed();
        await RegisterScope(foreign);
        await EngineeringAction(foreign, "oa-flow-admin", "conn.read");
        await EngineeringAction(foreign, "oa-connector-recovery", "conn.history");
        var foreignMenu = await foreign.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "oa-flow-admin");
        if (!await foreign.Db.Sys_RoleMenus.AnyAsync(r => r.MenuId == foreignMenu.MenuId && r.RoleId == 72))
        {
            foreign.Db.Sys_RoleMenus.Add(new() { MenuId = foreignMenu.MenuId, RoleId = 72 });
            await foreign.Db.SaveChangesAsync();
        }
        var unrelated = new ConnApi(host, await Login(host, foreign));
        using var crossTenant = await unrelated.Send($"connector-invocations/{b.Id:D}/results");
        Assert.Equal(HttpStatusCode.NotFound, crossTenant.StatusCode);
        Assert.Equal(await missing.Content.ReadAsByteArrayAsync(), await crossTenant.Content.ReadAsByteArrayAsync());

        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "oa-connector-recovery");
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.RoleId == 72 && r.ActionCode == "conn.history").ExecuteDeleteAsync();
        using var revoked = await maker.Send($"connector-invocations/{b.Id:D}/results");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(missing.StatusCode, revoked.StatusCode);
        Assert.Equal(await missing.Content.ReadAsByteArrayAsync(), await revoked.Content.ReadAsByteArrayAsync());
        using var revokedFailure = await maker.Send(recover, ApplyFailure(failure));
        Assert.Equal(missingFailure.StatusCode, revokedFailure.StatusCode);
        Assert.Equal(await missingFailure.Content.ReadAsByteArrayAsync(), await revokedFailure.Content.ReadAsByteArrayAsync());
        Assert.Equal(2, wire.Sends.Count);
        Assert.Empty(wire.Queries);
    }

    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_operator_query_records_original_and_known_application_is_local()
    {
        await using var h = await Seed();
        await RegisterScope(h);
        await ConnPeople(h);
        await EngineeringAction(h, "oa-connector-recovery", "conn.history");
        await EngineeringAction(h, "oa-connector-recovery", "conn.recovery");
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "recovery-query-only");
        var job = await DispatchJob(h, root, "recovery-query-only");
        await using var wire = await OaConnectorDispatchWireFixture.StartAsync();
        wire.FailureObservation = "provider-failed";
        using var http = DispatchHttp();
        var scanner = DispatchWorker(h.Db, [ResultParticipant(h, root, wire, http)]);
        Assert.Equal(1, await scanner.ScanOnceAsync(DateTime.UtcNow, "query-only-initial"));
        Assert.Empty(wire.Queries);
        var context = await maker.Data($"jobs/{job.Id:D}/context");
        var recover = $"jobs/{job.Id:D}/recoveries";
        wire.QueryResultPayload = OriginalConnectorResult();
        var queued = await maker.Data(recover, ConnCmd(context.GetProperty("version").GetString()!, new
        {
            originalInvocationRef = job.Id.ToString("D"), recoveryKind = "QUERY_ORIGINAL",
            basisRef = context.GetProperty("originalQueryBasis").GetString(), reason = "查证原提供方结果"
        }));
        Assert.Equal("PENDING", queued.GetProperty("outcome").GetString());
        Assert.Equal(1, await scanner.ScanOnceAsync(DateTime.UtcNow, "query-only-authorized"));
        Assert.Equal(wire.QueryResultPayload, await ReadConnectorResult(h, job.Id));
        Assert.Null(await ResumeReceipt(h, job.Id));

        var original = await maker.Data($"connector-invocations/{job.Id:D}/results");
        var exact = original.GetProperty("exactResultRef").GetGuid();
        await maker.Data(recover, ConnCmd(original.GetProperty("version").GetString()!, new
        {
            originalInvocationRef = job.Id.ToString("D"), recoveryKind = "APPLY_KNOWN_RESULT", applicationKind = "SUCCESS",
            exactResultRef = exact.ToString("D"), basisRef = exact.ToString("D"), reason = "应用已核对的原件"
        }));
        Assert.Equal(1, await scanner.ScanOnceAsync(DateTime.UtcNow, "query-only-local-application"));
        Assert.NotNull(await ResumeReceipt(h, job.Id));
        var sent = Assert.Single(wire.Sends);
        var queried = Assert.Single(wire.Queries);
        Assert.Equal((sent.Effect, sent.Transport, sent.Digest), (queried.Effect, queried.Transport, queried.Digest));
    }

    private sealed class FailureInstanceLock : DbCommandInterceptor
    {
        private int calls;
        internal int Calls => Volatile.Read(ref calls);
        internal TaskCompletionSource<int> Backend { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Func<DbCommand, CancellationToken, Task>? BeforeRead { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("public.\"Wf_FlowInstance\"", StringComparison.Ordinal) &&
                command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref calls);
                Backend.TrySetResult(((Npgsql.NpgsqlConnection)command.Connection!).ProcessID);
            }
            if (BeforeRead != null) await BeforeRead(command, cancellationToken);
            return result;
        }
    }

    private sealed class FailureWorkerDiagnostics : ILogger<WfServiceJobService>
    {
        internal List<string> ExceptionTypes { get; } = [];
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            for (var error = exception; error != null; error = error.InnerException)
                ExceptionTypes.Add(error is Npgsql.PostgresException pg ? $"PostgresException {pg.SqlState}" : error.GetType().Name);
        }
    }
}
