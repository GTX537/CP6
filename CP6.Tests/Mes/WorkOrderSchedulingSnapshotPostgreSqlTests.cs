using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes.Scheduling;
using Microsoft.Extensions.Options;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [Fact]
    public void Wp0810_candidate_routes_preserve_all_rejection_results_and_prevent_caching()
    {
        // 单独经过结果阶段，不能靠动作已执行时设置的响应头通过。
        foreach (var name in new[] { nameof(SchedulingController.WorkOrderCapture),
                     nameof(SchedulingController.FreezeWorkOrderCandidate), nameof(SchedulingController.WorkOrderCandidate) })
        {
            var filter = Assert.Single(typeof(SchedulingController).GetMethod(name)!
                .GetCustomAttributes(false).OfType<IAlwaysRunResultFilter>());
            foreach (var status in new[] { 400, 401, 403, 404, 409, 415, 422, 503 })
            {
                var http = new DefaultHttpContext();
                var action = new ActionContext(http, new(), new());
                var body = new { code = status, message = "保留原拒绝" };
                var result = new ObjectResult(body) { StatusCode = status };
                var context = new ResultExecutingContext(action, [], result, new object());
                filter.OnResultExecuting(context);
                Assert.Equal("no-store", http.Response.Headers.CacheControl.ToString());
                Assert.Same(result, context.Result);
                Assert.Equal(status, result.StatusCode);
                Assert.Same(body, result.Value);
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0810_candidate_routes_prevent_caching_before_mvc_without_changing_challenges_or_errors()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            await DocumentHostSettings(new()));
        const string root = "/api/mes/scheduling/";

        // 不带登录信息，直接比较同一宿主上新旧入口在进入 MVC 前的响应。
        async Task<(byte[] Body, string Challenge)> Reject(HttpMethod method, string path,
            HttpStatusCode status, bool candidate)
        {
            using var request = new HttpRequestMessage(method, root + path);
            using var response = await host.Send(request);
            Assert.Equal(status, response.StatusCode);
            if (candidate)
                Assert.True(response.Headers.CacheControl?.NoStore);
            else
                Assert.Null(response.Headers.CacheControl);
            return (await response.Content.ReadAsByteArrayAsync(), response.Headers.WwwAuthenticate.ToString());
        }

        var board = await Reject(HttpMethod.Get, "board", HttpStatusCode.Unauthorized, false);
        Assert.Empty(board.Body);
        Assert.Equal("Bearer", board.Challenge);
        foreach (var path in new[] { "work-order-captures", $"work-order-candidates/{Guid.NewGuid():D}" })
        {
            var denied = await Reject(HttpMethod.Get, path, HttpStatusCode.Unauthorized, true);
            Assert.Equal(board.Body, denied.Body);
            Assert.Equal(board.Challenge, denied.Challenge);
        }

        var plan = await Reject(HttpMethod.Post, "change-plans", HttpStatusCode.Forbidden, false);
        using var error = JsonDocument.Parse(plan.Body);
        Assert.Equal("E-SEC-010", error.RootElement.GetProperty("errorCode").GetString());
        Assert.Empty(plan.Challenge);
        var freeze = await Reject(HttpMethod.Post, "work-order-candidates", HttpStatusCode.Forbidden, true);
        Assert.Equal(plan.Body, freeze.Body);
        Assert.Equal(plan.Challenge, freeze.Challenge);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0810_route_and_current_scope_distinguish_validation_from_hidden_originals()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        await RegisterScope(h);
        await GrantSnapshotPlanning(h);
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        var header = new CP6.Entity.DomainModels.Mes.WorkOrder
        {
            WorkOrderNo = "WO-SCHED-READ", ProductCd = "P", Creator = "price-owner", ProductionQty = 1
        };
        h.Db.WorkOrders.Add(header);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await SchedAuthority(h).ExecuteAsync(OperationsOwnerV1.Planning, "query", false, async (a, ct) =>
        {
            Assert.True(await (await a.PlanningOrders(ct)).AnyAsync(w => w.Id == header.Id, ct));
            Assert.Null(await new MainOwnerOperationJournalV1(h.Db).ReadCommitted(WorkOrderService.IntakeJournal, header.Id, ct));
            return true;
        }, default);

        var settings = await DocumentHostSettings(new());
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings);
        var cookies = await Login(host, h);
        const string route = "/api/mes/scheduling/work-order-captures?rootIds=";
        async Task<byte[]> Get(string ids, HttpStatusCode expected)
        {
            using var request = OperationsRequest(cookies, HttpMethod.Get, route + ids);
            using var response = await host.Send(request);
            Assert.Equal(expected, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        await Get("invalid", HttpStatusCode.BadRequest);
        var invalid = await Get($"{header.Id}&rootIds={header.Id}", HttpStatusCode.BadRequest);
        Assert.Contains("SCHED_ROOT_SELECTION_INVALID", System.Text.Encoding.UTF8.GetString(invalid));
        var missing = await Get(Guid.NewGuid().ToString(), HttpStatusCode.NotFound);
        Assert.Contains("RESOURCE_NOT_FOUND", System.Text.Encoding.UTF8.GetString(missing));
        Assert.Equal(missing, await Get(header.Id.ToString(), HttpStatusCode.NotFound));
        await h.Db.Sys_RoleActions.Where(x => x.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(missing, await Get(header.Id.ToString(), HttpStatusCode.NotFound));
    }

    private static async Task GrantSnapshotPlanning(Harness h)
    {
        foreach (var action in new[] { "query", "plan.prepare", "arrange.preview", "preview.read", "queue.read" })
            await EngineeringAction(h, "mes-planning-board", action);
        await EngineeringAction(h, "mes-production-result", "query");
        foreach (var key in new[] { "mes-planning-board", "mes-production-result" })
            if (!await h.Db.Sys_RoleDataScopes.AnyAsync(s => s.RoleId == 72 && s.ResourceKey == key))
                h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = key, ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0810_local_candidate_recovers_committed_document_and_refuses_stale_or_hidden_intent()
    {
        var hook = new CreationWriteHook();
        var fault = new WorkOrderIntakeLostCommit();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [hook, fault]);
        var f = await PrepareExecutionTargets(h, [Guid.NewGuid()], sameCode: true);
        await GrantSnapshotPlanning(h);
        var authority = ReleaseAuthority(h, includeWorkOrder: true, includePlanning: true);
        var intake = new WorkOrderService(h.Db, new MesSequenceService(h.Db), new NoOpWmsBridgeHook(), authority, ScopeFence(h), new("DEMO"));
        var owner = new SchedulingOwnerV1(h.Db, authority, ScopeFence(h), Options.Create(new SchedulingSimulationOptionsV1()), intake, f.Owner);
        // 本地参加者单独核验，不模拟上游放行。快照、资源、权限与报工均取本库已提交记录。
        async Task<WorkOrderScheduleRootV1> Current(OperationsAccessV1 a, CancellationToken ct)
        {
            var header = await (await a.PlanningOrders(ct)).SingleAsync(w => w.Id == f.Root, ct);
            var journal = new MainOwnerOperationJournalV1(h.Db);
            var row = await journal.ReadCommitted(WorkOrderService.IntakeJournal, f.Root, ct);
            var receipt = WorkOrderService.DecodeIntake(row!, f.Root, a.ActorId);
            Assert.True(await intake.SchedulingOriginalsCommitted(f.Root, receipt.SnapshotId, ct));
            var snapshot = await WorkOrderService.ReadIntakeSnapshot(journal, receipt, a.ActorId, ct, committedOnly: true);
            var root = await intake.ProjectSchedulingRoot(a, header, receipt, snapshot, ct);
            var facts = await ProductionExecutionOwnerV1.ReadSchedulingActualsAsync(h.Db, f.Owner, a, f.Root, root.SnapshotRef, ct);
            return root with { Operations = root.Operations.Select(op => facts.TryGetValue(op.OccurrenceId, out var actual)
                ? SchedulingOwnerV1.WithActual(op, actual) : op).ToArray() };
        }
        Task<int> Count() => h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_scheduling_v1.arrangement_documents
            WHERE tenant_id={h.Tenant} AND kind='wo-candidate'
            """).SingleAsync();
        Task<WorkOrderScheduleCaptureV1> Capture() => owner.CandidateTransaction(true, async (a, ct) =>
            await owner.SaveCapture(a, [await Current(a, ct)], ct), default);
        var capture = await Capture();
        var root = Assert.Single(capture.Roots);
        Assert.Equal(2, root.Operations.Length);
        Assert.Single(root.Operations.Select(o => o.ProcessCode).Distinct());
        await CheckDamagedSnapshots(owner, root.RootId, root.SnapshotRef.Id, hook);
        var input = new WorkOrderCandidateRequestV1(Guid.NewGuid(), capture.CaptureId,
            [new(root.RootId, WorkOrderSnapshotPinV1.From(root.SnapshotRef), "URGENT", [])], "同码双发生整根冻结", Span(7, 16), 40);
        Task<WorkOrderCandidateV1> Freeze(WorkOrderCandidateRequestV1 request) =>
            owner.CandidateTransaction(true, async (a, ct) =>
            {
                var old = await owner.CandidateDocument(a, request.CommandId, ct);
                if (old != null) return SchedulingOwnerV1.Replay(old, request);
                var saved = await owner.CaptureDocument(a, request, ct);
                return await owner.SaveCandidate(a, saved, request, [await Current(a, ct)], ct);
            }, default);
        Task<WorkOrderCandidateV1?> Find(Guid id) =>
            owner.CandidateTransaction(false, (a, ct) => owner.CandidateDocument(a, id, ct), default);
        var resource = Assert.Single(root.Operations.First().Resources);
        var lockId = CP6.Core.Persistence.DatabaseResourceLocks.PostgreSqlKey(
            $"cp6-mes-res-v1/{h.Tenant:D}/{resource.Kind}/{resource.Id:D}");
        foreach (var schedulingFirst in new[] { false, true })
        {
            var locks = 0;
            hook.Before = sql =>
            {
                if (sql.CommandText.Contains("pg_catalog.pg_try_advisory_xact_lock(", StringComparison.Ordinal) &&
                    sql.Parameters.Cast<System.Data.Common.DbParameter>().Any(p => Equals(p.Value, lockId))) locks++;
                return Task.CompletedTask;
            };
            await owner.CandidateTransaction(false, async (a, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("before_resource", ct);
                Task Hold() => ResourceGateLocksV1.Root(h.Db, resource.Kind, resource.Id, ct);
                if (schedulingFirst) { await Current(a, ct); await Hold(); }
                else { await Hold(); await Current(a, ct); }
                Assert.Equal(1, locks);
                await tx.RollbackToSavepointAsync("before_resource", ct);
                await Current(a, ct);
                Assert.Equal(2, locks);
                return true;
            }, default);
            hook.Before = null;
        }
        Assert.Null(await Find(input.CommandId));
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => Freeze(input with { CaptureId = Guid.NewGuid() }), 404));
        Assert.Equal("SCHED_INTERVAL_INVALID", await Denied(() => Freeze(input with { Window = Span(11, 9) }), 422));
        var expired = capture with { CaptureId = Guid.NewGuid(), ExpiresAt = SchedulingValuesV1.Now().AddMinutes(-1) };
        await new SchedulingStoreV1(h.Db, ScopeFence(h).EnvironmentId)
            .SaveArrangement(expired.CaptureId, root.SiteRef.Id, "wo-capture", h.User, expired, default);
        Assert.Equal("SCHED_CAPTURE_EXPIRED", await Denied(() => Freeze(input with { CaptureId = expired.CaptureId }), 409));
        var menu = await h.Db.Sys_Menus.Where(m => m.MenuKey == OperationsOwnerV1.Planning).Select(m => m.MenuId).SingleAsync();
        var revoked = false;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_scheduling_v1.arrangement_documents", StringComparison.Ordinal)) return;
            hook.Before = null;
            revoked = true;
            await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu && r.ActionCode == "query").ExecuteDeleteAsync();
        };
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => Freeze(input), 404));
        Assert.True(revoked);
        Assert.Equal(0, await Count());
        int attempts = 0;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_scheduling_v1.arrangement_documents", StringComparison.Ordinal) || ++attempts != 1) return;
            await using var abort = sql.Connection!.CreateCommand();
            abort.Transaction = sql.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001'; END $$";
            await abort.ExecuteNonQueryAsync();
        };
        fault.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => Freeze(input), 503));
        hook.Before = null;
        Assert.Equal(2, attempts);
        Assert.Equal(1, await Count());
        var result = Assert.IsType<WorkOrderCandidateV1>(await Find(input.CommandId));
        Assert.Equal(input.CommandId, result.CommandId);
        Assert.Equal(2, Assert.Single(result.Groups).Items.Length);
        Assert.Equal(2, Assert.Single(result.Queues).Positions.Length);
        Assert.False(result.Eligible);
        Assert.False(result.CanStart);
        Assert.Equal(result.ManifestDigest, (await Freeze(input)).ManifestDigest);
        Assert.Equal("SCHED_COMMAND_CONFLICT", await Denied(() => Freeze(input with { Reason = "异体" }), 409));
        Assert.Equal(result.ManifestDigest, (await Freeze(input with { CommandId = Guid.NewGuid() })).ManifestDigest);
        Assert.Equal(2, await Count());
        await using var other = await SeedForDatabase(database);
        await RegisterScope(other);
        await GrantSnapshotPlanning(other);
        await EngineeringAction(other, OperationsOwnerV1.Mes, "query");
        var outsider = new SchedulingOwnerV1(other.Db, ReleaseAuthority(other, includeWorkOrder: true, includePlanning: true),
            ScopeFence(other), Options.Create(new SchedulingSimulationOptionsV1()));
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => outsider.WorkOrderCandidateAsync(input.CommandId), 404));
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => outsider.FreezeWorkOrderCandidateAsync(input), 404));
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu && r.ActionCode == "plan.prepare").ExecuteDeleteAsync();
        Assert.Equal(result.ManifestDigest, (await Find(input.CommandId))!.ManifestDigest);
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => Freeze(input with { CommandId = Guid.NewGuid() }), 404));
        await EngineeringAction(h, OperationsOwnerV1.Planning, "plan.prepare");
        await f.Owner.RecordAsync(await f.Next(0, "START"));
        Assert.Equal("SCHED_CAPTURE_STALE", await Denied(() => Freeze(input with { CommandId = Guid.NewGuid() }), 409));
        Assert.Equal(result.ManifestDigest, (await Find(input.CommandId))!.ManifestDigest);
        var active = await Capture();
        var locked = await Freeze(input with { CaptureId = active.CaptureId, CommandId = Guid.NewGuid() });
        Assert.Equal("LOCKED_IN_EXECUTION", Assert.Single(locked.Queues).Positions[0].State);
        Assert.All(Assert.Single(locked.Groups).Items, i => Assert.Null(i.ProposedInterval));
        var settings = await DocumentHostSettings(new());
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        settings["RequirementEvaluation__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings);
        var session = await Login(host, h);
        async Task<byte[]> Http(Guid? id, object? body = null, HttpStatusCode expected = HttpStatusCode.NotFound)
        {
            const string path = "/api/mes/scheduling/work-order-candidates";
            using var request = OperationsRequest(session, body == null ? HttpMethod.Get : HttpMethod.Post,
                id == null ? path : $"{path}/{id:D}", body);
            using var response = await host.Send(request);
            Assert.Equal(expected, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var extra = JsonSerializer.SerializeToNode(input, SchedulingValuesV1.Json)!.AsObject();
        extra["machineCd"] = "M";
        var invalid = JsonSerializer.Deserialize<JsonElement>(await Http(null, extra, HttpStatusCode.BadRequest));
        Assert.Equal(400, invalid.GetProperty("status").GetInt32());
        Assert.Equal(JsonValueKind.Object, invalid.GetProperty("errors").ValueKind);
        await Http(null, input with { CommandId = Guid.Empty }, HttpStatusCode.BadRequest);
        var absent = await Http(Guid.NewGuid());
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu && r.ActionCode == "preview.read").ExecuteDeleteAsync();
        Assert.Equal(absent, await Http(input.CommandId));
        Assert.Equal(absent, await Http(null, input with { Reason = "不可见异体" }));
        var hidden = await Denied(() => Find(input.CommandId), 404);
        Assert.Equal(hidden, await Denied(() => Find(Guid.NewGuid()), 404));
        Assert.Equal(hidden, await Denied(() => Freeze(input with { Reason = "不可见冲突" }), 404));
        Assert.Equal(hidden, await Denied(() => owner.WorkOrderCandidateAsync(input.CommandId), 404));
        Assert.Equal(hidden, await Denied(() => owner.WorkOrderCandidateAsync(Guid.NewGuid()), 404));
        await EngineeringAction(h, OperationsOwnerV1.Planning, "preview.read");
        await h.Db.Sys_Menus.Where(m => m.MenuId == menu).ExecuteUpdateAsync(m => m.SetProperty(x => x.Enable, false));
        Assert.Equal(hidden, await Denied(() => Find(input.CommandId), 404));
        Assert.Equal(hidden, await Denied(() => Find(Guid.NewGuid()), 404));
        Assert.Equal(3, await Count());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0810_committed_execution_keeps_same_code_occurrences_and_start_separate_from_completion()
    {
        var hook = new CreationWriteHook();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [hook]);
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        // 复用报工提供方的双发生夹具，只消费实际提交的工单、执行和资源事实。
        var f = await PrepareExecutionTargets(h, [Guid.NewGuid()], sameCode: true);
        await GrantSnapshotPlanning(h);
        var authority = ReleaseAuthority(h, includeWorkOrder: true, includePlanning: true);
        var first = await f.Next(0, "START");
        var pin = new SchedRefV1("Main.Mes.WorkOrderSnapshot.v1", first.Intent.SnapshotId, "1", first.Intent.SnapshotDigest);
        Task<Dictionary<Guid, SchedulingActualV1>> Read(SchedRefV1? expected = null) =>
            authority.ExecuteAsync(OperationsOwnerV1.Planning, "query", false, async (a, ct) =>
            {
                Assert.True(await (await a.PlanningOrders(ct)).AnyAsync(w => w.Id == f.Root, ct));
                return await ProductionExecutionOwnerV1.ReadSchedulingActualsAsync(h.Db, f.Owner, a, f.Root, expected ?? pin, ct);
            }, default);
        Assert.Empty(await Read());
        var observed = false;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("FROM cp6_mes_exec_v1.events e JOIN cp6_main_owner_v1.operations", StringComparison.Ordinal))
                return;
            hook.Before = null;
            var a = new OperationsAccessV1(h.Db, authority, await authority.AuthorityAsync(OperationsOwnerV1.Planning, "query", default));
            Assert.Empty(await ProductionExecutionOwnerV1.ReadSchedulingActualsAsync(h.Db, f.Owner, a, f.Root, pin, default));
            Assert.Null(await new ProductionExecutionLedgerV1(peer).Head(f.Root, f.Operations[0], default));
            observed = true;
        };
        await f.Owner.RecordAsync(first);
        Assert.True(observed);
        var started = (await Read())[f.Operations[0]];
        Assert.Equal("STARTED", started.State);
        Assert.Equal(f.Source.Current!.Time.Instant(), started.Start);
        Assert.Null(started.End);
        Assert.Null(started.Good);
        Assert.Null(started.Defect);
        await Denied(() => Read(pin with { Digest = new string('0', 64) }), 404);
        var report = await f.Next(0, "REPORT", "40");
        await f.Owner.RecordAsync(report);
        var running = (await Read())[f.Operations[0]];
        Assert.Equal("40", running.Good);
        Assert.Equal("0", running.Defect);
        Assert.Null(running.End);
        Assert.Equal(started.Start, running.Start);
        var waiting = new WorkOrderScheduleOperationV1(f.Operations[0], "OP10", "裁切", 1, [], [], "UNKNOWN",
            null, null, "UNPLANNED", "EXECUTION_UNKNOWN", null, null, null, null, null, null);
        var live = SchedulingOwnerV1.WithActual(waiting, running);
        Assert.Equal("EXECUTION_END_UNKNOWN", live.ActualReason);
        Assert.Null(live.ActualInterval);
        Assert.Null(live.PlannedInterval);
        Assert.Equal(running.Start, live.ActualStart);
        await f.Owner.RecordAsync(await f.Next(0, "REPORT", "100"));
        var end = await f.Owner.RecordAsync(await f.Next(0, "COMPLETE"));
        var finishedAt = f.Source.Current!.Time.Instant();
        await f.Owner.RecordAsync(await f.Next(1, "START"));
        var facts = await Read();
        Assert.Equal(2, facts.Count);
        var finished = facts[f.Operations[0]];
        Assert.Equal("COMPLETED", finished.State);
        Assert.Equal(finishedAt, finished.End);
        Assert.Equal(end.Revision, finished.Revision);
        Assert.Equal("100", finished.Good);
        var projected = SchedulingOwnerV1.WithActual(waiting, finished);
        Assert.Equal(new SchedIntervalV1(started.Start, finishedAt), projected.ActualInterval);
        Assert.Null(projected.ActualReason);
        Assert.Null(projected.PlannedInterval);
        Assert.NotEqual(finished.Generation, facts[f.Operations[1]].Generation);
        Assert.Null(facts[f.Operations[1]].End);
        Assert.Null(facts[f.Operations[1]].Good);
        Assert.Equal(report.OperationId, (await f.Owner.RecordAsync(report)).OperationId);
        Assert.Equal(finished, (await Read())[f.Operations[0]]);
        f.Source.Visible = false;
        await Denied(() => Read(), 404);
        f.Source.Visible = true;
        var menuId = await h.Db.Sys_Menus.Where(m => m.MenuKey == OperationsOwnerV1.Production).Select(m => m.MenuId).SingleAsync();
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menuId && a.ActionCode == "report").ExecuteDeleteAsync();
        await Denied(() => Read(), 403);
    }

    private async Task<(ReservationFixture Source, WorkOrderIntakeReceiptV1 Receipt, Harness Scheduler)> ScheduledIntake(Harness h)
    {
        BaselineTrace("wp0810-sign-start");
        var source = await SignedReservationSource(h, beforeFreeze: () => GrantSnapshotPlanning(h));
        BaselineTrace("wp0810-signed");
        var intent = await RegisterIntake(h, source);
        BaselineTrace("wp0810-registered");
        var expected = await ReserveIntake(h, source, intent);
        BaselineTrace("wp0810-reserved");
        var intake = IntakeOwner(h, source);
        var command = new WorkOrderIntakeCommandV1(intent, expected.Reservation!, (await intake.CreationContextAsync()).AuthorityVersion, null);
        var receipt = await intake.CreateFromIntentAsync(command, default);
        BaselineTrace("wp0810-created");
        var scheduler = DecisionActor(h, source.Signed.Snapshot!.PolicyActor!.Value);
        Assert.NotEqual(h.User, scheduler.User);
        var other = IntakeOwner(scheduler, source);
        await Denied(() => other.ReadManufacturingSnapshotAsync(receipt.WorkOrderId, receipt.SnapshotId, default), 404);
        await Denied(() => other.FindByIntentAsync(intent, default), 404);
        await Denied(() => other.CreateFromIntentAsync(command, default), 404);
        return (source, receipt, scheduler);
    }

    // 完整签署至查回实测约 808 秒，预留约三分之一波动，单次 HTTP 仍限 120 秒。
    [CurrentPermissionPostgresFact(Timeout = 1_080_000)]
    public async Task Wp0810_real_intake_cross_operator_capture_freeze_replay_and_hidden_results_over_HTTP()
    {
        BaselineTrace("wp0810-db-start");
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var (source, receipt, scheduler) = await ScheduledIntake(h);
        var settings = await DocumentHostSettings(source.Files);
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        const string route = "/api/mes/scheduling/";
        const string candidates = "work-order-candidates";
        var path = "work-order-captures?rootIds=" + receipt.WorkOrderId.ToString("D").ToUpperInvariant();
        settings["RequirementEvaluation__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings,
            requestTimeout: TimeSpan.FromSeconds(120));
        var cookies = await DocumentReviewerLogin(host, h, scheduler.User);
        async Task<byte[]> Send(string url, HttpStatusCode status, object? body = null)
        {
            BaselineTrace(body == null ? "wp0810-get" : "wp0810-post");
            using var request = OperationsRequest(cookies, body == null ? HttpMethod.Get : HttpMethod.Post, route + url, body);
            using var response = await host.Send(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            BaselineTrace($"wp0810-response-{(int)response.StatusCode}");
            Assert.True(response.StatusCode == status, $"期望 {status}，实际 {response.StatusCode}");
            Assert.True(response.Headers.CacheControl?.NoStore);
            return bytes;
        }

        var data = await Send(path, HttpStatusCode.OK);
        BaselineTrace("wp0810-capture-http-200");
        var capture = JsonSerializer.Deserialize<JsonElement>(data);
        Assert.DoesNotContain("baselineOriginal", capture.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("reservation", capture.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var root = Assert.Single(capture.GetProperty("roots").EnumerateArray());
        var snapshotRef = root.GetProperty("snapshotRef");
        Assert.Equal(receipt.WorkOrderId, root.GetProperty("rootId").GetGuid());
        Assert.Equal("Main.Mes.WorkOrderSnapshot.v1", snapshotRef.GetProperty("owner").GetString());
        Assert.Equal("1", snapshotRef.GetProperty("version").GetString());
        Assert.Equal(receipt.SnapshotId, snapshotRef.GetProperty("id").GetGuid());
        Assert.Equal(receipt.SnapshotDigest, snapshotRef.GetProperty("digest").GetString());
        var operation = Assert.Single(root.GetProperty("operations").EnumerateArray());
        Assert.Equal(source.Scope.Meter.OccurrenceId, operation.GetProperty("occurrenceId").GetGuid());
        Assert.Equal(JsonValueKind.Null, operation.GetProperty("actualInterval").ValueKind);
        Assert.Equal(JsonValueKind.Null, operation.GetProperty("plannedInterval").ValueKind);
        Assert.Equal("EXECUTION_UNKNOWN", operation.GetProperty("actualReason").GetString());
        Assert.Equal(source.Request.Unit, root.GetProperty("unit").GetString());
        var missing = await Send("work-order-captures?rootIds=" + Guid.NewGuid(), HttpStatusCode.NotFound);
        var key = Guid.NewGuid();
        var draft = new
        {
            commandId = key, captureId = capture.GetProperty("captureId").GetGuid(),
            roots = new[] { new { rootId = receipt.WorkOrderId, snapshotRef, priority = "URGENT", changes = Array.Empty<object>() } },
            reason = "核对完整工单和真实快照"
        };
        foreach (var (field, value) in new (string, string?)[] { ("owner", "MES"), ("id", Guid.NewGuid().ToString()),
            ("version", "2"), ("digest", new string('0', 64)), ("digest", ""), ("owner", null), ("version", null) })
        {
            var wrong = JsonSerializer.SerializeToNode(draft)!.AsObject();
            var reference = wrong["roots"]![0]!["snapshotRef"]!.AsObject();
            if (field == "version" && value == null) reference.Remove(field);
            else reference[field] = value;
            Assert.Equal(missing, await Send(candidates, HttpStatusCode.NotFound, wrong));
        }
        var original = await Send(candidates, HttpStatusCode.OK, draft);
        BaselineTrace("wp0810-frozen");
        var result = JsonSerializer.Deserialize<JsonElement>(original);
        Assert.False(result.GetProperty("eligible").GetBoolean());
        Assert.False(result.GetProperty("canStart").GetBoolean());
        Assert.Contains("UNKNOWN_CONSTRAINT", result.GetRawText());
        var lookup = candidates + "/" + key;
        Assert.Equal(missing, await Send(candidates, HttpStatusCode.NotFound,
            draft with { commandId = Guid.NewGuid(), captureId = Guid.NewGuid() }));
        var forged = JsonSerializer.SerializeToNode(draft)!.AsObject();
        forged["machineCd"] = "M";
        await Send(candidates, HttpStatusCode.BadRequest, forged);
        Assert.Equal(missing, await Send(candidates + "/" + Guid.NewGuid(), HttpStatusCode.NotFound));
        var planningMenuId = await h.Db.Sys_Menus.Where(m => m.MenuKey == OperationsOwnerV1.Planning)
            .Select(m => m.MenuId).SingleAsync();
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == planningMenuId && a.ActionCode == "plan.prepare").ExecuteDeleteAsync();
        await h.Db.Sys_RoleDataScopes.Where(s => s.ResourceKey == "mes-work-order").ExecuteUpdateAsync(s => s.SetProperty(x => x.ScopeType, 1));
        Assert.Equal(missing, await Send(lookup, HttpStatusCode.NotFound));
        Assert.Equal(missing, await Send(path, HttpStatusCode.NotFound));
        await h.Db.Sys_RoleDataScopes.Where(s => s.ResourceKey == "mes-work-order").ExecuteUpdateAsync(s => s.SetProperty(x => x.ScopeType, 5));
        Assert.Equal(original, await Send(lookup, HttpStatusCode.OK));
        BaselineTrace("wp0810-original-restored");
        Assert.Equal(missing, await Send(candidates, HttpStatusCode.NotFound, draft with { commandId = Guid.NewGuid() }));
        await EngineeringAction(h, OperationsOwnerV1.Planning, "plan.prepare");
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "mes-production-result");
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(missing, await Send(path, HttpStatusCode.NotFound));
        Assert.Equal(missing, await Send(lookup, HttpStatusCode.NotFound));
        Assert.Equal(missing, await Send(candidates, HttpStatusCode.NotFound, draft with { reason = "隐藏冲突" }));
        Assert.Equal(missing, await Send(candidates, HttpStatusCode.NotFound, draft with { commandId = Guid.NewGuid() }));
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_scheduling_v1.arrangement_documents
            WHERE tenant_id={h.Tenant} AND kind='wo-candidate'
            """).SingleAsync());
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_scheduling_v1.openings WHERE tenant_id={h.Tenant}
              UNION ALL SELECT FROM cp6_scheduling_v1.wo_roots WHERE tenant_id={h.Tenant}
              UNION ALL SELECT FROM cp6_scheduling_v1.applications WHERE tenant_id={h.Tenant}
              UNION ALL SELECT FROM cp6_scheduling_v1.queue_revisions WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
        var process = await h.Db.WorkOrderProcesses.AsNoTracking().SingleAsync();
        Assert.Null(process.MachineCd);
        Assert.Null(process.ActualStartTime);
        Assert.Null(process.PlanStartTime);
        Assert.Equal(0, (await h.Db.WorkOrders.AsNoTracking().SingleAsync()).Status);
        BaselineTrace("wp0810-recovered");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0810_savepoints_and_second_connection_do_not_turn_staged_journals_into_committed_sources()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var reader = new WorkOrderService(h.Db, new MesSequenceService(h.Db), new NoOpWmsBridgeHook());
        var observer = new WorkOrderService(peer, new MesSequenceService(peer), new NoOpWmsBridgeHook());
        var journal = new MainOwnerOperationJournalV1(h.Db);
        var root = Guid.NewGuid();
        var snapshot = Guid.NewGuid();
        Task<bool> Check() => reader.SchedulingOriginalsCommitted(root, snapshot, default);
        Task<bool> Observe() => observer.SchedulingOriginalsCommitted(root, snapshot, default);
        async Task Stage()
        {
            const string source = "Main.Mes.WorkOrderSnapshot.v1";
            await journal.Store(source, source, snapshot, h.User, [1], new { root }, [root], new { }, default);
            await journal.Store(WorkOrderService.IntakeJournal, WorkOrderService.IntakeJournal, root, h.User,
                [2], new { snapshot }, [root, snapshot], new { }, default);
        }

        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("before_pair");
            await Stage();
            Assert.False(await Check());
            await tx.RollbackToSavepointAsync("before_pair");
            Assert.False(await Check());
            await Stage();
            await tx.ReleaseSavepointAsync("before_pair");
            Assert.False(await Check());
            Assert.False(await Observe());
            await tx.RollbackAsync();
        }
        Assert.False(await Observe());
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await Stage();
            Assert.False(await Check());
            Assert.False(await Observe());
            await tx.CommitAsync();
        }
        Assert.True(await Observe());
    }

    private static async Task CheckDamagedSnapshots(SchedulingOwnerV1 owner, Guid rootId, Guid snapshotId, CreationWriteHook hook)
    {
        const string missing = "RESOURCE_NOT_FOUND";
        foreach (var mutation in new[] { "缺件", "错摘要", "错主体" })
        {
            var fired = false;
            hook.Before = sql =>
            {
                if (!sql.CommandText.Contains("result_bytes AS \"Result\"", StringComparison.Ordinal) ||
                    !sql.Parameters.Cast<System.Data.Common.DbParameter>().Any(p => Equals(p.Value, snapshotId)))
                    return Task.CompletedTask;
                fired = true;
                sql.CommandText = mutation switch
                {
                    "缺件" => sql.CommandText.Replace("WHERE tenant_id=", "WHERE false AND tenant_id=", StringComparison.Ordinal),
                    "错主体" => sql.CommandText.Replace("actor_id AS \"Actor\"", "gen_random_uuid() AS \"Actor\"", StringComparison.Ordinal),
                    _ => sql.CommandText.Replace("result_bytes AS \"Result\"", "result_bytes || 'x'::bytea AS \"Result\"", StringComparison.Ordinal)
                };
                return Task.CompletedTask;
            };
            Assert.Equal(missing, await Denied(() => owner.WorkOrderCaptureAsync([rootId]), 404));
            Assert.True(fired);
            hook.Before = null;
        }
    }

    [Fact]
    public void Wp0810_same_code_and_shared_route_keep_independent_occurrences_units_conflicts_and_resource_positions()
    {
        var site = SchedReference("SITE");
        var resource = new ResourceSourceRefV1(ResourceSourceStoreV1.Owner, "MACHINE", Guid.NewGuid(), "1", new string('a', 64));
        var first = Guid.NewGuid();
        var next = Guid.NewGuid();
        WorkOrderScheduleOperationV1 Step(Guid occurrence, int order, Guid[] predecessors) =>
            new(occurrence, "CUT", "同码工序", order, predecessors, [resource], "UNKNOWN", null, null, "UNPLANNED",
                "EXECUTION_UNKNOWN", null, null, null, null, "1", null);
        WorkOrderScheduleRootV1 Root(string unit) => new(Guid.NewGuid(), "显示号",
            SchedReference("Main.Mes.WorkOrderSnapshot.v1"), site, "2", unit, "NORMAL", null,
            [Step(first, 1, []), Step(next, 2, [first])]);
        var one = Root("件");
        var two = Root("kg");
        var capture = new WorkOrderScheduleCaptureV1(Guid.NewGuid(), SchedDay, SchedDay.AddMinutes(30), site, [one, two], "模拟捕获");
        var draft = new WorkOrderCandidateRequestV1(Guid.NewGuid(), capture.CaptureId,
            [new(one.RootId, WorkOrderSnapshotPinV1.From(one.SnapshotRef), "EXPEDITE", []), new(two.RootId, WorkOrderSnapshotPinV1.From(two.SnapshotRef), "NORMAL", [])],
            "显式估算", Span(7, 18), 45);
        var plan = ArrangementAlgorithmV1.PrepareWorkOrders(capture, draft);
        Assert.Equal(plan.ManifestDigest, ArrangementAlgorithmV1.PrepareWorkOrders(capture, draft with { CommandId = Guid.NewGuid() }).ManifestDigest);
        Assert.Equal(new[] { "件", "kg" }, plan.Capture.Roots.Select(r => r.Unit));
        Assert.All(plan.Groups, g => Assert.Equal(new[] { first, next }, g.Items.Select(i => i.OccurrenceId)));
        Assert.Equal(SchedDay.AddHours(7), plan.Groups[0].Envelope!.Start);
        Assert.Equal(SchedDay.AddHours(8.5), plan.Groups[1].Envelope!.Start);
        var queue = Assert.Single(plan.Queues);
        Assert.False(queue.CompleteForWrite);
        Assert.Equal(4, queue.Positions.DistinctBy(p => p.OccurrenceKey).Count());
        Assert.Equal(WorkOrderReleaseIdentityV1.Occurrence(one.RootId, one.SnapshotRef.Id, first), queue.Positions[0].OccurrenceKey);
        Assert.All(plan.Groups.SelectMany(g => g.Items), item =>
        {
            Assert.Contains("UNKNOWN_CONSTRAINT", item.Reasons);
            Assert.Equal("EXPLICIT_ESTIMATE", item.Basis);
        });
        var noWindow = ArrangementAlgorithmV1.PrepareWorkOrders(capture, draft with { Window = null, EstimateMinutes = null });
        Assert.All(noWindow.Groups.SelectMany(g => g.Items), item => Assert.Null(item.ProposedInterval));
        var conflict = ArrangementAlgorithmV1.PrepareWorkOrders(capture, draft with
        {
            Roots = [draft.Roots[0] with { Changes = [new(first, Span(12, 14)), new(next, Span(11, 13))] }, draft.Roots[1]]
        });
        Assert.Contains("ROUTE_PREDECESSOR_VIOLATED", conflict.Groups[0].Items[1].Reasons);
        Assert.All(conflict.Groups[0].Items, item => Assert.Contains("RESOURCE_INTERVAL_CONFLICT", item.Reasons));
        Assert.False(conflict.Eligible);
        Assert.False(conflict.CanStart);
        // 同一物理资源的不同版本不能拆成两个看似互不占用的队列。
        var revised = resource with { Version = "2", Digest = new string('b', 64) };
        var changed = two with { Operations = two.Operations.Select(o => o with { Resources = [revised] }).ToArray() };
        var mixed = ArrangementAlgorithmV1.PrepareWorkOrders(capture with { Roots = [one, changed] }, draft);
        Assert.Single(mixed.Queues);
        Assert.All(mixed.Groups.SelectMany(g => g.Items), item => Assert.Contains("RESOURCE_VERSION_CONFLICT", item.Reasons));
        Assert.All(mixed.Groups.SelectMany(g => g.Items), item => Assert.Null(item.ProposedInterval));
        var inProgress = one with { Operations = [one.Operations[0] with { ExecutionState = "STARTED" }, one.Operations[1]] };
        var busy = ArrangementAlgorithmV1.PrepareWorkOrders(capture with { Roots = [inProgress, two] }, draft);
        Assert.Equal("LOCKED_IN_EXECUTION", Assert.Single(busy.Queues).Positions[0].State);
        Assert.All(busy.Groups.SelectMany(g => g.Items), item => Assert.Null(item.ProposedInterval));
        Assert.Contains("RESOURCE_BUSY_UNKNOWN", busy.Groups[1].Items[0].Reasons);
        var unchanged = one with { Operations = [one.Operations[0], one.Operations[1] with { PlannedInterval = Span(14, 16) }],
            RootInterval = Span(8, 17) };
        var keep = ArrangementAlgorithmV1.PrepareWorkOrders(capture with { Roots = [unchanged, two] },
            draft with { Roots = [draft.Roots[0] with { Changes = [new(first, Span(9, 11))] }, draft.Roots[1]] });
        Assert.Equal(Span(8, 17), keep.Groups[0].Envelope);
        Assert.Equal("UNCHANGED", keep.Groups[0].Items[1].Basis);
        Assert.Equal(Span(14, 16), keep.Groups[0].Items[1].ProposedInterval);
        var limited = one with { Operations = [one.Operations[0] with
        {
            ResourceWindows = [new(resource, [new(SchedDay.AddHours(12), SchedDay.AddHours(14))])]
        }, one.Operations[1]] };
        var outside = ArrangementAlgorithmV1.PrepareWorkOrders(capture with { Roots = [limited, two] },
            draft with { Roots = [draft.Roots[0] with { Changes = [new(first, Span(9, 11))] }, draft.Roots[1]] });
        Assert.Contains("RESOURCE_WINDOW_VIOLATED", outside.Groups[0].Items[0].Reasons);
        Assert.False(outside.Eligible);
        var auto = ArrangementAlgorithmV1.PrepareWorkOrders(capture with { Roots = [limited, two] }, draft);
        Assert.Equal(SchedDay.AddHours(12), auto.Groups[0].Items[0].ProposedInterval!.Start);
    }

}
