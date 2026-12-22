using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes.Scheduling;
using Microsoft.Extensions.Options;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task GrantSnapshotPlanning(Harness h)
    {
        foreach (var action in new[] { "query", "plan.prepare", "arrange.preview", "preview.read", "queue.read" })
            await EngineeringAction(h, "mes-planning-board", action);
        await EngineeringAction(h, "mes-production-result", "query");
        foreach (var key in new[] { "mes-planning-board", "mes-production-result" })
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = key, ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
    }

    private async Task<(ReservationFixture Source, WorkOrderIntakeReceiptV1 Receipt, Harness Scheduler)> ScheduledIntake(Harness h)
    {
        var source = await SignedReservationSource(h, beforeFreeze: () => GrantSnapshotPlanning(h));
        var intent = await RegisterIntake(h, source);
        var expected = await ReserveIntake(h, source, intent);
        var intake = IntakeOwner(h, source);
        var command = new WorkOrderIntakeCommandV1(intent, expected.Reservation!, (await intake.CreationContextAsync()).AuthorityVersion, null);
        var receipt = await intake.CreateFromIntentAsync(command, default);
        var scheduler = DecisionActor(h, source.Signed.Snapshot!.PolicyActor!.Value);
        Assert.NotEqual(h.User, scheduler.User);
        var other = IntakeOwner(scheduler, source);
        await Denied(() => other.ReadManufacturingSnapshotAsync(receipt.WorkOrderId, receipt.SnapshotId, default), 404);
        await Denied(() => other.FindByIntentAsync(intent, default), 404);
        await Denied(() => other.CreateFromIntentAsync(command, default), 404);
        return (source, receipt, scheduler);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0810_real_intake_cross_operator_capture_freeze_replay_and_hidden_results_over_HTTP()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        var hook = new CreationWriteHook();
        var fault = new WorkOrderIntakeLostCommit();
        await using var h = await SeedForDatabase(database, [hook, fault]);
        var (source, receipt, scheduler) = await ScheduledIntake(h);
        var settings = await DocumentHostSettings(source.Files);
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings);
        var cookies = await DocumentReviewerLogin(host, h, scheduler.User);
        const string route = "/api/mes/scheduling/";
        const string candidates = "work-order-candidates";
        var path = "work-order-captures?rootIds=" + receipt.WorkOrderId.ToString("D").ToUpperInvariant();
        async Task<byte[]> Send(string url, HttpStatusCode status, object? body = null)
        {
            using var request = OperationsRequest(cookies, body == null ? HttpMethod.Get : HttpMethod.Post, route + url, body);
            using var response = await host.Send(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.True(response.StatusCode == status, $"期望 {status}，实际 {response.StatusCode}，{(response.IsSuccessStatusCode ? "" : System.Text.Encoding.UTF8.GetString(bytes))}");
            Assert.True(response.Headers.CacheControl?.NoStore);
            return bytes;
        }

        var data = await Send(path, HttpStatusCode.OK);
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
        var result = JsonSerializer.Deserialize<JsonElement>(original);
        Assert.False(result.GetProperty("eligible").GetBoolean());
        Assert.False(result.GetProperty("canStart").GetBoolean());
        Assert.Contains("UNKNOWN_CONSTRAINT", result.GetRawText());
        Assert.Equal(original, await Send(candidates, HttpStatusCode.OK, draft));
        var lookup = candidates + "/" + key;
        Assert.Equal(original, await Send(lookup, HttpStatusCode.OK));
        await Send(candidates, HttpStatusCode.Conflict, draft with { reason = "同键异体" });
        var second = await Send(candidates, HttpStatusCode.OK, draft with { commandId = Guid.NewGuid() });
        Assert.Equal(result.GetProperty("manifestDigest").GetString(),
            JsonSerializer.Deserialize<JsonElement>(second).GetProperty("manifestDigest").GetString());
        var forged = JsonSerializer.SerializeToNode(draft)!.AsObject();
        forged["machineCd"] = "M";
        await Send(candidates, HttpStatusCode.BadRequest, forged);
        Assert.Equal(missing, await Send(candidates + "/" + Guid.NewGuid(), HttpStatusCode.NotFound));
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "mes-production-result");
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(missing, await Send(path, HttpStatusCode.NotFound));
        Assert.Equal(missing, await Send(lookup, HttpStatusCode.NotFound));
        Assert.Equal(missing, await Send(candidates, HttpStatusCode.NotFound, draft with { reason = "隐藏冲突" }));
        Assert.Equal(missing, await Send(candidates, HttpStatusCode.NotFound, draft with { commandId = Guid.NewGuid() }));
        Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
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
        await EngineeringAction(h, "mes-production-result", "query");
        await CheckCandidateRecovery(database, h, scheduler, source, receipt, hook, fault);
    }

    private static SchedulingOwnerV1 RealPlanning(Harness h, ReservationFixture source) => new(h.Db,
        ReleaseAuthority(h, includeWorkOrder: true, includePlanning: true), ScopeFence(h),
        Options.Create(new SchedulingSimulationOptionsV1()), IntakeOwner(h, source));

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

    private async Task CheckCandidateRecovery(string database, Harness h, Harness scheduler, ReservationFixture source,
        WorkOrderIntakeReceiptV1 receipt, CreationWriteHook hook, WorkOrderIntakeLostCommit fault)
    {
        var owner = RealPlanning(scheduler, source);
        var rootId = receipt.WorkOrderId;
        var capture = await owner.WorkOrderCaptureAsync([rootId]);
        var root = Assert.Single(capture.Roots);
        var occurrence = Assert.Single(root.Operations);
        var input = new WorkOrderCandidateRequestV1(Guid.NewGuid(), capture.CaptureId,
            [new(rootId, WorkOrderSnapshotPinV1.From(root.SnapshotRef), "EXPEDITE", [new(occurrence.OccurrenceId, Span(9, 11))])], "修改候选时间");
        Task<int> Count() => h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_scheduling_v1.arrangement_documents
            WHERE tenant_id={h.Tenant} AND kind='wo-candidate'
            """).SingleAsync();
        var missing = await Denied(() => owner.WorkOrderCandidateAsync(Guid.NewGuid()), 404);
        Assert.Equal("RESOURCE_NOT_FOUND", missing);
        foreach (var mutation in new[] { "缺件", "错摘要", "错主体" })
        {
            var fired = false;
            hook.Before = sql =>
            {
                if (!sql.CommandText.Contains("result_bytes AS \"Result\"", StringComparison.Ordinal) ||
                    !sql.Parameters.Cast<System.Data.Common.DbParameter>().Any(p => Equals(p.Value, receipt.SnapshotId)))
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
        var planningMenu = await h.Db.Sys_Menus.Where(m => m.MenuKey == "mes-planning-board").Select(m => m.MenuId).SingleAsync();
        var injected = false;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_scheduling_v1.arrangement_documents", StringComparison.Ordinal)) return;
            injected = true;
            hook.Before = null;
            await h.Db.Sys_RoleActions.Where(a => a.MenuId == planningMenu && a.ActionCode == "query").ExecuteDeleteAsync();
        };
        Assert.Equal(missing, await Denied(() => owner.FreezeWorkOrderCandidateAsync(input), 404));
        Assert.True(injected);
        Assert.Equal(2, await Count());

        int attempts = 0;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO cp6_scheduling_v1.arrangement_documents", StringComparison.Ordinal) || ++attempts != 1)
                return;
            await using var abort = sql.Connection!.CreateCommand();
            abort.Transaction = sql.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001'; END $$";
            await abort.ExecuteNonQueryAsync();
        };
        fault.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => owner.FreezeWorkOrderCandidateAsync(input), 503));
        hook.Before = null;
        Assert.Equal(2, attempts);
        var recovered = await owner.WorkOrderCandidateAsync(input.CommandId);
        Assert.Equal(input.CommandId, recovered.CommandId);
        Assert.Equal(Span(9, 11), Assert.Single(recovered.Groups).Envelope);
        Assert.False(recovered.CanStart);
        Assert.False(recovered.Eligible);
        Assert.Equal(3, await Count());
        Assert.Equal(missing, await Denied(() => RealPlanning(h, source).WorkOrderCandidateAsync(input.CommandId), 404));
        await using var other = await SeedForDatabase(database);
        await RegisterScope(other);
        await GrantSnapshotPlanning(other);
        await EngineeringAction(other, OperationsOwnerV1.Mes, "query");
        var outsider = RealPlanning(other, source);
        Assert.Equal(missing, await Denied(() => outsider.WorkOrderCaptureAsync([rootId]), 404));
        Assert.Equal(missing, await Denied(() => outsider.WorkOrderCandidateAsync(input.CommandId), 404));
        Assert.Equal(missing, await Denied(() => outsider.FreezeWorkOrderCandidateAsync(input), 404));

        await h.Db.Sys_RoleDataScopes.Where(s => s.ResourceKey == "mes-work-order").ExecuteUpdateAsync(s => s.SetProperty(x => x.ScopeType, 1));
        Assert.Equal(missing, await Denied(() => owner.WorkOrderCandidateAsync(input.CommandId), 404));
        Assert.Equal(missing, await Denied(() => owner.WorkOrderCaptureAsync([rootId]), 404));
        await h.Db.Sys_RoleDataScopes.Where(s => s.ResourceKey == "mes-work-order").ExecuteUpdateAsync(s => s.SetProperty(x => x.ScopeType, 5));
        Assert.Equal(recovered.ManifestDigest, (await owner.WorkOrderCandidateAsync(input.CommandId)).ManifestDigest);
        await CheckReadLocksInBothOrders(h, source, receipt, hook);
        await h.Db.Sys_Menus.Where(m => m.MenuId == planningMenu).ExecuteUpdateAsync(m => m.SetProperty(x => x.Enable, false));
        Assert.Equal(missing, await Denied(() => owner.WorkOrderCandidateAsync(input.CommandId), 404));
        Assert.Equal(missing, await Denied(() => owner.WorkOrderCandidateAsync(Guid.NewGuid()), 404));
        Assert.Equal(3, await Count());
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
    }

    private static async Task CheckReadLocksInBothOrders(Harness h, ReservationFixture source,
        WorkOrderIntakeReceiptV1 receipt, CreationWriteHook hook)
    {
        var service = IntakeOwner(h, source);
        var owner = ReleaseAuthority(h, includeWorkOrder: true, includePlanning: true);
        foreach (var scheduleFirst in new[] { true, false })
        {
            var locks = new List<string>();
            int rootLocks = 0;
            hook.Before = sql =>
            {
                if (sql.CommandText.Contains("SELECT cp6_engineering_baseline_v1.hold_source(", StringComparison.Ordinal))
                    locks.Add(sql.Parameters[0].Value!.ToString()!);
                if (sql.CommandText.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase)
                    && sql.CommandText.Contains("T_WorkOrder", StringComparison.Ordinal)) rootLocks++;
                return Task.CompletedTask;
            };
            await owner.ExecuteAsync(OperationsOwnerV1.Planning, "query", false, async (access, ct) =>
            {
                var mes = await access.SourceAsync(OperationsOwnerV1.Mes, ct);
                Task Scheduling() => service.ReadSchedulingSnapshotWithinOwnerAsync(access, receipt.WorkOrderId, null, ct);
                Task Manufacturing() => service.ReadIntakeWithinOwner(mes, receipt.WorkOrderId, receipt.SnapshotId, ct, committedOnly: true);
                var transaction = h.Db.Database.CurrentTransaction!;
                await transaction.CreateSavepointAsync("before_reads", ct);
                if (scheduleFirst) { await Scheduling(); await Manufacturing(); }
                else { await Manufacturing(); await Scheduling(); }
                Assert.Equal(0, rootLocks);
                Assert.NotEmpty(locks);
                Assert.Equal(locks.Count, locks.Distinct().Count());
                var once = locks.Order().ToArray();
                locks.Clear();
                await transaction.RollbackToSavepointAsync("before_reads", ct);
                await Scheduling();
                Assert.Equal(once, locks.Order().ToArray());
                return true;
            });
            hook.Before = null;
        }
    }
}
