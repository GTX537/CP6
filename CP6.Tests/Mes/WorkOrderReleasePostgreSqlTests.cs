using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Mes;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0804_created_root_holds_original_reservation_and_rechecks_withdrawal()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        var trace = new WorkOrderAdmissionTrace();
        await using var h = await SeedForDatabase(database, [trace]);
        var fixture = await SignedReservationSource(h);
        var intent = await RegisterIntake(h, fixture);
        var reservation = await ReserveIntake(h, fixture, intent);
        var workOrders = IntakeOwner(h, fixture);
        var context = await workOrders.CreationContextAsync();
        var workOrder = await workOrders.CreateFromIntentAsync(
            new(intent, reservation.Reservation!, context.AuthorityVersion, null), default);
        var reservations = Reservations(h, fixture);
        await using var otherDb = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var peer = h with { Db = otherDb };

        await using (var transaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var lease = await ScopeFence(h).AcquireAsync();
            await transaction.CreateSavepointAsync("before_local_decision");
            var local = Guid.NewGuid();
            await new MainOwnerOperationJournalV1(h.Db).Store("SIMULATED-WP08-04-LOCAL", "SIMULATED-WP08-04-LOCAL", local,
                h.User, MainOwnerOperationJournalV1.Encode(intent), reservation, [intent.ReservedRoot], new { action = "test-local-decision" }, default);
            Assert.Equal("RESOURCE_COMMITTED_SOURCE_REQUIRED", await Denied(
                () => reservations.HoldCreatedForAdmissionAsync(h.Db, lease, reservation, default), 412));
            await transaction.RollbackToSavepointAsync("before_local_decision");

            await transaction.CreateSavepointAsync("before_release_admission");
            var before = trace.IntentLocks;
            var held = await reservations.HoldCreatedForAdmissionAsync(h.Db, lease, reservation, default);
            Assert.Equal(reservation.Reservation, (await held.ConfirmAsync(default)).Reference);
            Assert.Equal(before + 1, trace.IntentLocks);
            await transaction.RollbackToSavepointAsync("before_release_admission");
            held = await reservations.HoldCreatedForAdmissionAsync(h.Db, lease, reservation, default);
            Assert.Equal(reservation.Reservation, (await held.ConfirmAsync(default)).Reference);
            Assert.Equal(before + 2, trace.IntentLocks);
            Assert.Equal("EXECUTION_INTENT_NOT_PENDING", await Denied(
                () => reservations.HoldForAdmissionAsync(h.Db, lease, reservation, default), 409));
            await transaction.CommitAsync();
        }

        Task withdrawal;
        await using (var transaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var lease = await ScopeFence(h).AcquireAsync();
            var held = await reservations.HoldCreatedForAdmissionAsync(h.Db, lease, reservation, default);
            withdrawal = PermitOwner(peer, fixture.Files, fixture.Clock).Command(
                new(Guid.NewGuid(), fixture.Scope.DispatchId, 3, "SUSPEND", "验证下达不能采用已暂停许可"), default);
            try
            {
                await WaitForWorkOrderSourceBlock(h.Db, withdrawal);
                Assert.Equal(reservation.Reservation, (await held.ConfirmAsync(default)).Reference);
            }
            finally { await transaction.CommitAsync(); }
        }
        await withdrawal;
        await using (var transaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var lease = await ScopeFence(h).AcquireAsync();
            Assert.Equal("REL_SUSPENDED", await Denied(
                () => reservations.HoldCreatedForAdmissionAsync(h.Db, lease, reservation, default), 409));
        }

        Assert.Equal(workOrder, (await workOrders.FindByIntentAsync(intent, default)).Receipt);
    }

    private static async Task WaitForWorkOrderSourceBlock(CP6Context db, Task writer)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        while (!await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS(SELECT FROM pg_catalog.pg_locks waiter WHERE NOT waiter.granted
                AND pg_backend_pid()=ANY(pg_catalog.pg_blocking_pids(waiter.pid))) AS "Value"
            """).SingleAsync(timeout.Token))
        {
            Assert.False(writer.IsCompleted);
            await Task.Delay(25, timeout.Token);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0804_missing_quality_obligation_leaves_no_release_binding_or_handoff()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var fixture = await SignedReservationSource(h, beforeFreeze: async () =>
        {
            await EngineeringAction(h, "mes-work-order", "release");
            await EngineeringAction(h, "mes-quality-inspection", "query");
        });
        var intent = await RegisterIntake(h, fixture);
        var reservation = await ReserveIntake(h, fixture, intent);
        var workOrders = IntakeOwner(h, fixture);
        var context = await workOrders.CreationContextAsync();
        var original = await workOrders.CreateFromIntentAsync(new(intent, reservation.Reservation!, context.AuthorityVersion, null), default);
        var snapshot = await workOrders.ReadManufacturingSnapshotAsync(original.WorkOrderId, original.SnapshotId, default);
        var authority = PolicyAuthority(h);
        var release = new WorkOrderReleaseOwnerV1(h.Db, authority, workOrders, ScopeFence(h), Policies(h, fixture.Files),
            new ResourceWriteGateV1(h.Db, authority, TestResourceSigning(), TimeProvider.System), Documents(h, fixture.Files), []);
        var operation = Assert.Single(snapshot.Operations);
        var missing = new WorkOrderReleaseCommandV1(Guid.NewGuid(), [new(original.WorkOrderId, original.SnapshotId, original.SnapshotDigest,
            [new(operation.Operation.OccurrenceId, new string('a', 64), operation.Operation.Resources.Length > 0 ? Guid.NewGuid() : null)])]);

        Assert.Equal("WORK_ORDER_QUALITY_OBLIGATION_REQUIRED", await Denied(() => release.ReleaseAsync(missing, default), 409));
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => release.OriginalAsync(original.WorkOrderId, missing.OperationId, default), 404));
        var draft = await release.ContextAsync(original.WorkOrderId, original.SnapshotId, default);
        Assert.Equal("DRAFT", draft.Lifecycle);
        Assert.Equal("NOT_RELEASED", draft.ExecutionAdmission);

        await using var other = await SeedForDatabase(database);
        await RegisterScope(other);
        await EngineeringAction(other, "mes-work-order", "query");
        await EngineeringAction(other, "mes-work-order", "release");
        var outsideWorkOrders = new WorkOrderService(other.Db, new MesSequenceService(other.Db), new NoOpWmsBridgeHook());
        var outsideAuthority = PolicyAuthority(other);
        var outsideRelease = new WorkOrderReleaseOwnerV1(other.Db, outsideAuthority, outsideWorkOrders, ScopeFence(other),
            Policies(other, fixture.Files), new(other.Db, outsideAuthority, TestResourceSigning(), TimeProvider.System),
            Documents(other, fixture.Files), []);
        var outsideController = new WorkOrderController(outsideWorkOrders);
        var foreign = await IntakeHttpDenied(outsideController, () => outsideController.Release(missing, outsideRelease, default));
        Assert.Equal(foreign, await IntakeHttpDenied(outsideController,
            () => outsideController.ReleaseOriginal(Guid.NewGuid(), missing.OperationId, outsideRelease, default)));

        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "mes-work-order");
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "release").ExecuteDeleteAsync();
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => release.ReleaseAsync(missing, default), 404));
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_mes_work_order_release_v1.handoffs
            """).SingleAsync());
        Assert.Equal(original, (await workOrders.FindByIntentAsync(intent, default)).Receipt);
    }

    private sealed class SimulatedWorkOrderResourceEvidence(Harness h, EngineeringSourceRefV1 original)
        : IWorkOrderResourceEvidenceSourceV1
    {
        public Task<WorkOrderResourceEvidenceCutV1?> HoldCurrentAsync(CP6Context transaction, Guid actor, Guid root,
            ResourceAdoptionCandidateV1 candidate, CancellationToken ct) => Task.FromResult<WorkOrderResourceEvidenceCutV1?>(
                ReferenceEquals(transaction, h.Db) && actor == h.User && transaction.Database.CurrentTransaction is { } tx
                    ? new(tx, h.Tenant, ScopeEnvironment, "DEMO", root, candidate, original, original, original,
                        new(original, "EMPTY_REQUIREMENTS", [])) : null);
    }

    private sealed record SimulatedShopFloorPackage(Guid Root, Guid Slot, EngineeringSourceRefV1 Site,
        EngineeringSourceRefV1 Baseline, EngineeringSourceRefV1[] Members);

    [CurrentPermissionPostgresFact]
    public async Task Wp0804_release_reuses_query_plans_and_rechecks_permissions_after_revocation()
    {
        var trace = new EngineeringAuthorityTrace();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [trace, new ReleasePlans()]);
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        await h.Db.Database.OpenConnectionAsync();
        var owner = PolicyAuthority(h);
        async Task Read()
        {
            await using var transaction = await h.Db.Database.BeginTransactionAsync();
            var authority = await owner.AuthorityAsync(OperationsOwnerV1.Mes, "query", default);
            Assert.Equal(h.User, authority.Source.SubjectId);
            await transaction.CommitAsync();
        }

        await Read();
        trace.Begin();
        for (var i = 0; i < 64; i++) await Read();
        Assert.Equal(64, trace.Report(output, "独立事务逐次授权"));
        var uses = await h.Db.Database.SqlQueryRaw<long>("""
            SELECT coalesce(sum(generic_plans + custom_plans), 0)::bigint AS "Value"
            FROM pg_catalog.pg_prepared_statements
            WHERE NOT from_sql AND statement LIKE '%WITH field_subject AS MATERIALIZED%'
            """).SingleAsync();
        output.WriteLine($"授权预编译执行次数 {uses}");
        await h.Db.Sys_Menus.Where(m => m.MenuKey == "mes-work-order")
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false));
        Assert.Equal("ACTION_FORBIDDEN", await Denied(Read, 403));
        Assert.True(uses > 1);
    }

    // 仅在本卡的隔离连接复用 SQL 执行计划。授权、原件和逐对象回调仍逐次访问 PostgreSQL。
    private sealed class ReleasePlans : DbConnectionInterceptor
    {
        public override DbConnection ConnectionCreated(ConnectionCreatedEventData eventData, DbConnection connection)
        {
            connection.ConnectionString += ";Max Auto Prepare=512;Auto Prepare Min Usages=2";
            return connection;
        }
    }

    private sealed class WorkOrderReleaseAbort : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public int Attempts { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Armed || !command.CommandText.Contains("INSERT INTO cp6_mes_work_order_release_v1.handoffs", StringComparison.Ordinal) ||
                ++Attempts != 1) return result;

            await using var abort = command.Connection!.CreateCommand();
            abort.Transaction = command.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001' USING MESSAGE = '模拟下达整笔中止'; END $$";
            await abort.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }

    private sealed class SimulatedWorkOrderPackages(Harness h) : IWorkOrderTechnicalPackageSourceV1
    {
        public string Owner => "SIMULATED-WP08-04-PLM-PACKAGE";

        public Task<EngineeringSourceRefV1> RegisterAsync(SimulatedShopFloorPackage original) => QualityNative(h, async (access, ct) =>
        {
            var id = Guid.NewGuid();
            var body = MainOwnerOperationJournalV1.Encode(original);
            await new MainOwnerOperationJournalV1(h.Db).Store(Owner, Owner, id, access.ActorId, body, original, [original.Root],
                new { action = "test-only-package-source" }, ct);
            return new EngineeringSourceRefV1(Owner, id, "1", MainOwnerOperationJournalV1.Digest(body));
        });

        public async Task<WorkOrderTechnicalPackageCutV1?> HoldAuthorizedCopyAsync(CP6Context db, Guid actor,
            EngineeringSourceRefV1 package, Guid rootId, Guid copySlot, bool current, CancellationToken ct)
        {
            if (!ReferenceEquals(h.Db, db) || db.CurrentTenantId != h.Tenant || actor != h.User ||
                db.Database.CurrentTransaction is not { } transaction) return null;
            var saved = await new MainOwnerOperationJournalV1(db).ReadCommitted(Owner, package.Id, ct);
            if (saved is null || saved.Digest != package.Digest || saved.State != "COMMITTED") return null;
            var original = JsonSerializer.Deserialize<SimulatedShopFloorPackage>(saved.Result)!;
            return original.Root == rootId && original.Slot == copySlot
                ? new(transaction, h.Tenant, ScopeEnvironment, "DEMO", rootId, copySlot, original.Site, original.Baseline, package, original.Members)
                : null;
        }
    }

    [CurrentPermissionPostgresFact(Timeout = 4_500_000)]
    public async Task Wp0804_release_recovers_committed_original_and_keeps_execution_separate()
    {
        var fault = new WorkOrderIntakeLostCommit();
        var retry = new WorkOrderReleaseAbort();
        var database = await server.CreateIsolatedDatabaseAsync();
        var trace = new EngineeringAuthorityTrace();
        await using var h = await SeedForDatabase(database, [fault, retry, new ReleasePlans(), trace]);
        await h.Db.Database.OpenConnectionAsync();
        trace.Begin();
        async Task Stage(string title)
        {
            trace.Report(output, title);
            await ReleaseCheckpoint(title);
            trace.Begin();
        }
        var fixture = await SignedReservationSource(h, beforeFreeze: async () =>
        {
            foreach (var action in new[] { "release", "start", "release.suspend", "technical-copy.apply" })
                await EngineeringAction(h, "mes-work-order", action);
            foreach (var action in new[] { "query", "add", "edit", "policy-draft", "plan-approve", "policy-approve", "policy-control" })
                await EngineeringAction(h, "mes-quality-inspection", action);
            await EngineeringAction(h, "mes-planning-board", "arrange");
            await EngineeringAction(h, "plm-controlled-document", "availability");
            foreach (var action in new[] { "effect-manage", "effect-activate" })
                await EngineeringAction(h, "mes-work-center", action);
        }, validity: TimeSpan.FromHours(4));
        await Stage("冻结基线和独立许可已签署");
        var intent = await RegisterIntake(h, fixture);
        var reservation = await ReserveIntake(h, fixture, intent);
        var workOrders = IntakeOwner(h, fixture);
        var creation = await workOrders.CreationContextAsync();
        var original = await workOrders.CreateFromIntentAsync(new(intent, reservation.Reservation!, creation.AuthorityVersion, null), default);
        // 第二根使用同一真实许可的剩余份额与相邻坐标，完整组的第二个缺口必须撤掉整笔下达。
        var nextIntent = await RegisterIntake(h, fixture with
        {
            Request = fixture.Request with { ExecutionRequestKey = "EXEC-002", ScopeFrom = "2", ScopeTo = "4" }
        });
        var reservationOwner = Reservations(h, fixture);
        var nextCommand = ReservationCommand(fixture, nextIntent);
        nextCommand.Measures[2] = nextCommand.Measures[2] with { Maximum = "1" };
        var nextBytes = ReservationBytes(nextCommand);
        await reservationOwner.BindAsync(nextBytes, default);
        var nextReservation = (await reservationOwner.ReserveAsync(nextBytes, default)).Receipt!.Reference;
        var next = await workOrders.CreateFromIntentAsync(new(nextIntent, nextReservation, creation.AuthorityVersion, null), default);
        if (original.WorkOrderId.CompareTo(next.WorkOrderId) > 0) (original, next) = (next, original);
        await Stage("两根原生工单均已建单");
        var snapshot = await workOrders.ReadManufacturingSnapshotAsync(original.WorkOrderId, original.SnapshotId, default);
        var occurrence = Assert.Single(snapshot.Operations);
        var root = new WorkOrderReleaseRootV1(snapshot.RootId, snapshot.Id, original.SnapshotDigest, []);
        var (quality, qualityControl) = await RegisterWorkOrderQuality(h, fixture, root, snapshot, occurrence);
        await Stage("原生质量政策及目录已登记");
        var resourceAuthority = ResourceTestAuthority(h);
        // 固定本场景资源时钟，隔离长时间装载专业原件与真实准入的时间条件。
        var gate = new ResourceWriteGateV1(h.Db, resourceAuthority, TestResourceSigning(), fixture.Clock);
        var scope = await ResourceTestScope(h, resourceAuthority, gate, snapshot.Source.Site,
            DateTimeOffset.FromUnixTimeSeconds(fixture.Scope.From.ToUnixTimeSeconds()));
        var center = Assert.Single(occurrence.Operation.Resources);
        var source = await gate.ReadAsync(center.Kind, center.Id);
        await gate.RegisterDraftAsync(center.Kind, center.Id, Guid.NewGuid(), new(snapshot.Source.Site, "模拟现场设备归属"), source.WriteToken);
        var draft = await gate.ReadAsync(center.Kind, center.Id);
        var activation = new ResourceLifecycleCandidateV1("ACTIVATE", null, scope.Id, "模拟现场启用");
        var activate = await gate.PrepareLifecycleAsync(center.Kind, center.Id, activation, draft.WriteToken);
        await gate.ChangeLifecycleAsync(center.Kind, center.Id, Guid.NewGuid(), new(activation, activate.Id), draft.WriteToken);

        var authority = PolicyAuthority(h);
        var evidence = new SimulatedWorkOrderResourceEvidence(h,
            new("SIMULATED-WP08-04-RESOURCE", Guid.NewGuid(), "1", new string('a', 64)));
        var packages = new SimulatedWorkOrderPackages(h);
        var release = new WorkOrderReleaseOwnerV1(h.Db, authority, workOrders, ScopeFence(h), quality, gate, Documents(h, fixture.Files),
            [packages], [evidence]);
        var qualityDigest = await release.PrepareQualityAsync(new(root.RootId, root.SnapshotId, root.SnapshotDigest,
            occurrence.Operation.OccurrenceId, qualityControl), default);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_quality_policy_v1.task_contexts
                WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND digest={qualityDigest}
                  AND digest=encode(sha256(body),'hex')) AS "Value"
            """).SingleAsync());
        var now = DateTimeOffset.FromUnixTimeSeconds(fixture.Clock.GetUtcNow().ToUnixTimeSeconds());
        var candidate = new WorkOrderResourceCandidateV1(root.RootId, root.SnapshotId, root.SnapshotDigest,
            occurrence.Operation.OccurrenceId, scope.Id, scope.Version, now.AddMinutes(10), now.AddMinutes(20), now.AddMinutes(8));
        await Stage("质量义务已登记");
        var preflight = await release.PrepareResourceAsync(candidate, default);
        var claim = await release.ClaimResourceAsync(new(Guid.NewGuid(), preflight.Id, candidate), default);
        var request = new WorkOrderReleaseCommandV1(Guid.NewGuid(), [root with
        {
            Occurrences = [new(occurrence.Operation.OccurrenceId, qualityDigest, claim.CommandId)]
        }]);
        await Stage("资源预检和 Claim 已完成");
        var second = await workOrders.ReadManufacturingSnapshotAsync(next.WorkOrderId, next.SnapshotId, default);
        var secondOccurrence = Assert.Single(second.Operations).Operation;
        var partial = request with { Roots = [request.Roots[0], new(next.WorkOrderId, next.SnapshotId, next.SnapshotDigest,
            [new(secondOccurrence.OccurrenceId, new string('a', 64), Guid.NewGuid())])] };
        Assert.Equal("WORK_ORDER_QUALITY_OBLIGATION_REQUIRED", await Denied(() => release.ReleaseAsync(partial, default), 409));
        Assert.Equal("DRAFT", (await release.ContextAsync(root.RootId, root.SnapshotId, default)).Lifecycle);
        Assert.Equal("DRAFT", (await release.ContextAsync(next.WorkOrderId, next.SnapshotId, default)).Lifecycle);
        Assert.Equal("QAP_SOURCE_MISMATCH", await Denied(() => release.ReleaseAsync(request with
        {
            Roots = [partial.Roots[1] with { Occurrences = [new(secondOccurrence.OccurrenceId, qualityDigest, claim.CommandId)] }]
        }, default), 409));
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => release.ReleaseAsync(request with
        {
            Roots = [request.Roots[0] with { SnapshotId = Guid.NewGuid() }]
        }, default), 404));

        await Stage("开始注入序列化冲突及提交回包丢失");
        retry.Armed = true;
        fault.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => release.ReleaseAsync(request, default), 503));
        retry.Armed = false;
        Assert.Equal(2, retry.Attempts);
        await Stage("两次下达尝试及提交回包丢失已验证");
        var recovered = await release.OriginalAsync(root.RootId, request.OperationId, default);
        await Stage("同键恢复已读取提交原件");
        var decision = Assert.Single(recovered.Receipt!.Roots);
        Assert.Equal("RELEASED", decision.Lifecycle);
        Assert.Equal("REQUIRES_CURRENT_ADMISSION", decision.ExecutionAdmission);
        Assert.Equal(new[] { "EXEC", "MAT", "SUP" }, decision.Handoffs.Select(o => o.Owner));
        Assert.Equal(WorkOrderStatus.Draft, await h.Db.WorkOrders.Where(w => w.Id == root.RootId).Select(w => w.Status).SingleAsync());
        Assert.Empty(await h.Db.ProductionResults.ToArrayAsync());
        Assert.Equal(request.OperationId, (await release.ReleaseAsync(request, default)).OperationId);
        await Stage("原键原体重放已验证");
        var altered = request.Roots[0].Occurrences[0] with { ResourceClaimId = Guid.NewGuid() };
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() => release.ReleaseAsync(request with
        {
            Roots = [request.Roots[0] with { Occurrences = [altered] }]
        }, default), 409));
        await Stage("原键改载荷拒绝已验证");
        Assert.Equal("WORK_ORDER_RELEASE_STATE_CHANGED", await Denied(
            () => release.ReleaseAsync(request with { OperationId = Guid.NewGuid() }, default), 409));
        await Stage("换键拒绝已验证");
        Assert.Equal(3, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM cp6_mes_work_order_release_v1.handoffs
            """).SingleAsync());
        Assert.Equal(decision.SnapshotId, (await authority.ExecuteAsync(OperationsOwnerV1.Mes, "start", true,
            (a, token) => release.HoldCurrentExecutionAsync(h.Db, a, root.RootId, request.OperationId, token))).SnapshotId);

        await Stage("独立执行准入已验证");
        var suspended = await release.SuspendAsync(new(Guid.NewGuid(), root.RootId, request.OperationId), default);
        await Stage("暂停已提交");
        var suspendedContext = await release.ContextAsync(root.RootId, root.SnapshotId, default);
        Assert.Equal("SUSPENDED", suspendedContext.ExecutionAdmission);
        Assert.Equal(suspended.Handoffs, suspendedContext.Handoffs);
        Assert.Equal("SUSPENDED", (await release.OriginalSuspensionAsync(root.RootId, suspended.OperationId, default)).ExecutionAdmission);
        await Stage("暂停上下文与原件已核");
        Assert.Equal("WORK_ORDER_EXECUTION_SUSPENDED", await Denied(() => authority.ExecuteAsync(OperationsOwnerV1.Mes, "start", true,
            (a, token) => release.HoldCurrentExecutionAsync(h.Db, a, root.RootId, request.OperationId, token)), 409));
        Assert.Equal("RELEASED", Assert.Single((await release.OriginalAsync(root.RootId, request.OperationId, default)).Receipt!.Roots).Lifecycle);

        await Stage("暂停后拒执行且原下达仍可读");
        var copySlot = Guid.NewGuid();
        var shopFloor = new SimulatedShopFloorPackage(root.RootId, copySlot, snapshot.Source.Site,
            snapshot.Source.Baseline, [occurrence.FrozenUse.Document]);
        var firstCopy = new WorkOrderTechnicalCopyCommandV1(Guid.NewGuid(), root.RootId, root.SnapshotId, root.SnapshotDigest,
            copySlot, null, await packages.RegisterAsync(shopFloor));
        var applied = await release.ApplyTechnicalCopyAsync(firstCopy, default);
        Assert.Equal("APPLIED", applied.Application);
        var anotherSlot = Guid.NewGuid();
        var anotherCopy = firstCopy with { OperationId = Guid.NewGuid(), CopySlot = anotherSlot,
            Package = await packages.RegisterAsync(shopFloor with { Slot = anotherSlot }) };
        Assert.Equal(applied.Revision, (await release.ApplyTechnicalCopyAsync(anotherCopy, default)).Revision);
        Assert.Equal("WORK_ORDER_TECHNICAL_COPY_CHANGED", await Denied(() => release.ApplyTechnicalCopyAsync(anotherCopy with
        {
            OperationId = Guid.NewGuid(), ExpectedPrevious = firstCopy.OperationId
        }, default), 412));
        var replacement = firstCopy with { OperationId = Guid.NewGuid(), ExpectedPrevious = firstCopy.OperationId,
            Package = await packages.RegisterAsync(shopFloor) };
        var replaced = await release.ApplyTechnicalCopyAsync(replacement, default);
        Assert.Equal(firstCopy.OperationId, replaced.SealedPrevious);
        Assert.Equal(2, replaced.Revision);
        Assert.Equal("WORK_ORDER_TECHNICAL_COPY_ALREADY_APPLIED", await Denied(() => release.ApplyTechnicalCopyAsync(firstCopy with
        {
            OperationId = Guid.NewGuid(), ExpectedPrevious = replacement.OperationId
        }, default), 409));
        Assert.Equal(applied, await release.OriginalTechnicalCopyAsync(root.RootId, firstCopy.OperationId, default));

        await Stage("现场副本应用及封止已验证");
        // 下达事务还持有平台授权锁。用撤回触发器的同一物理锁验证工程围栏，
        // 避免把正常命令先到达的平台授权锁误判为工程文档锁。
        var readyDocument = await Documents(h, fixture.Files).ReadAsync(occurrence.FrozenUse.Document.Id);
        await using var peerDb = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var peerDocuments = Documents(h with { Db = peerDb }, fixture.Files);
        using var withdrawalDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var withdrawalToken = withdrawalDeadline.Token;
        await using (var transaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, withdrawalToken))
        {
            var lease = await ScopeFence(h).AcquireAsync(withdrawalToken);
            var access = new OperationsAccessV1(h.Db, authority,
                await authority.AuthorityAsync(OperationsOwnerV1.Mes, "release", withdrawalToken));
            await workOrders.HoldReleasedIntakeWithinOwner(access, lease, original, snapshot, withdrawalToken);
            Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS(SELECT FROM pg_catalog.pg_locks
                    WHERE pid=pg_backend_pid() AND relation='cp6_engineering_baseline_v1.source_guard_document'::regclass
                      AND locktype='relation' AND mode='ShareLock' AND granted) AS "Value"
                """).SingleAsync(withdrawalToken));
            await using var peer = await peerDb.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, withdrawalToken);
            var peerPid = await peerDb.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"")
                .SingleAsync(withdrawalToken);
            var physicalWriter = peerDb.Database.ExecuteSqlRawAsync("""
                LOCK TABLE cp6_engineering_baseline_v1.source_guard_document IN ROW EXCLUSIVE MODE
                """, withdrawalToken);
            try
            {
                await OwnedTestTimeout.WaitForDatabaseAsync(t => h.Db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM pg_catalog.pg_locks
                        WHERE pid={peerPid} AND relation='cp6_engineering_baseline_v1.source_guard_document'::regclass
                          AND locktype='relation' AND mode='RowExclusiveLock' AND NOT granted
                          AND pg_backend_pid()=ANY(pg_catalog.pg_blocking_pids({peerPid}))) AS "Value"
                    """).SingleAsync(t), "撤回的工程文档源锁等待", physicalWriter);
                await authority.ValidateFinalAuthorityAsync(access, h.User, withdrawalToken);
            }
            finally
            {
                // 无论探针结果如何，先释放持有方，再收敛等待方和连接。
                try { await transaction.CommitAsync(withdrawalToken); }
                finally { await physicalWriter; }
            }
            await peer.CommitAsync(withdrawalToken);
        }
        await peerDocuments.AvailabilityAsync(AvailabilityCommand(readyDocument, "WITHDRAW"), withdrawalToken);
        await Stage("工程文档物理锁及撤回已验证");
        Assert.Equal("ENGINEERING_BASELINE_SOURCES_CHANGED", await Denied(
            () => release.ReleaseAsync(request with { OperationId = Guid.NewGuid() }, default), 412));

        var controller = new WorkOrderController(workOrders);
        var absent = await IntakeHttpDenied(controller, () => controller.ReleaseOriginal(root.RootId, Guid.NewGuid(), release, default));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.ReleaseContext(root.RootId, Guid.NewGuid(), release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller,
            () => controller.ReleaseResourceOriginal(root.RootId, root.SnapshotId, Guid.NewGuid(), release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.TechnicalCopyOriginal(root.RootId, Guid.NewGuid(), release, default)));
        var workOrderMenu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "mes-work-order");
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == workOrderMenu.MenuId && a.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.ReleaseOriginal(root.RootId, request.OperationId, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.ReleaseContext(root.RootId, root.SnapshotId, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller,
            () => controller.ReleaseResourceOriginal(root.RootId, root.SnapshotId, occurrence.Operation.OccurrenceId, release, default)));
        Assert.Equal(absent, await IntakeHttpDenied(controller, () => controller.TechnicalCopyOriginal(root.RootId, firstCopy.OperationId, release, default)));
        await Stage("工程撤回与子键撤权同体已验证");
    }

    private static Task ReleaseCheckpoint(string milestone)
    {
        var root = Environment.GetEnvironmentVariable(CurrentPermissionPostgresFactAttribute.RootVariable)!;
        return File.AppendAllTextAsync(Path.Combine(root, "wp0804-release-checkpoints.log"),
            $"{DateTimeOffset.UtcNow:O} {milestone}{Environment.NewLine}");
    }

    private async Task<(QualityPolicyOwnerV1 Owner, EngineeringSourceRefV1 Control)> RegisterWorkOrderQuality(Harness h,
        ReservationFixture fixture, WorkOrderReleaseRootV1 root, WorkOrderManufacturingSnapshotV1 snapshot,
        WorkOrderOperationOccurrenceV1 occurrence)
    {
        var b = System.Text.Json.JsonSerializer.Deserialize<EngineeringBaselineOriginalV1>(snapshot.BaselineOriginal, EngineeringProductStoreV1.Json)!;
        var pin = Assert.Single(b.Check.Sources.Where(p => p.NativeSchema == "cp6_quality_specification_v1").DistinctBy(p => p.Reference));
        var documents = Documents(h, fixture.Files);
        var document = await documents.ReadAsync(occurrence.FrozenUse.Document.Id);
        var specifications = Specifications(h, fixture.Files);
        var template = await specifications.ReadAsync(pin.Reference.Id);
        var reviewers = template.Votes.Where(vote => vote.Body.Approved).Select(vote => vote.Body.ActorId).Distinct().ToArray();
        Assert.Equal(2, reviewers.Length);
        var create = new QualitySpecificationCommandV1(Guid.NewGuid(), Guid.NewGuid(), "CREATE", null, "登记模拟工序质检规格",
            template.Version.Body with { Name = "试制工序质量规格", Stage = "IPQC", Purposes = [snapshot.Source.Purpose] });
        var professional = new QualityFixture(fixture.Files, reviewers[0], reviewers[1], document, create);
        var spec = await QualityApprove(h, professional);
        var unit = await MakeUnit(Units(h), BaseUnit("WP0804-COUNT", "COUNT", 0));
        var now = DateTimeOffset.UtcNow;
        var scope = new QualityPolicyScopeV1(spec.Version.Body.Product, snapshot.Source.Site, "IPQC", "OPERATION",
            snapshot.Source.Purpose, unit.Reference, "1", "2", now.AddHours(-1), now.AddHours(3), null, document.Reference,
            snapshot.Configuration, occurrence.Operation.OccurrenceId, null);
        var binding = new QualityTechnicalBindingV1(scope, spec.Version.Reference, spec.ControlReference, snapshot.Source.Baseline,
            null, snapshot.Source.DispatchId, snapshot.Reservation.Authorization);
        var term = new QualityCharacteristicV1(spec.Version.Body.Requirements.Single().Id, "FULL_COUNT", document.Reference, "ALL", [], null);
        var original = new QualitySourceOriginalV1(scope.Product, scope.Site, scope.Stage, scope.SourceKind, scope.Purpose,
            now.AddDays(-1), now.AddDays(1), [document.Reference], document.Reference, document.Reference, "NONCONSUMPTIVE", [term], null, scope);
        var terms = await PublishedQualitySource(h, "QUALITY", "QAP-STANDARD-1", original);
        var planInput = new QualityPolicyInputV1("试制工序待检义务", "REQUIRED", [binding], terms, [term], null, null, null);
        // 质量审批方也必须能读取基线所属项目，采用隔离夹具已有的独立项目成员。
        var policyReviewer = fixture.Signed.Snapshot!.PolicyActor!.Value;
        var fixturePolicy = new PolicyFixture(professional, planInput, original, Policies(h, fixture.Files),
            Policies(DecisionActor(h, policyReviewer), fixture.Files));
        var plan = await PolicyStep(fixturePolicy.Author, await PolicyApproved(fixturePolicy, "PLAN", planInput), "FREEZE");
        await PolicyStep(fixturePolicy.Author, await PolicyApproved(fixturePolicy, "POLICY",
            planInput with { ProfessionalTerms = null, Characteristics = null, Plan = plan.Reference }), "ACTIVATE");

        var source = WorkOrderReleaseIdentityV1.Snapshot(root);
        var part = WorkOrderReleaseIdentityV1.Occurrence(root.RootId, root.SnapshotId, occurrence.Operation.OccurrenceId);
        var map = Leaf(binding, document.Reference, document.Reference, part, "0", "2");
        var members = new[] { new QualityMemberV1("模拟件一", new("0", "1"), document.Reference),
            new QualityMemberV1("模拟件二", new("1", "2"), document.Reference) };
        var population = new QualityPopulationV1(binding, now, "2", document.Reference, [new("0", "2")], "DISCRETE",
            document.Reference, members, document.Reference, true, QualityPolicyOwnerV1.Membership(members));
        var provider = new FinalSources(h, "IPQC", source.Owner)
        {
            Source = new(new(h.Tenant, ScopeEnvironment, "DEMO", source, document.Reference, population), map, null!)
        };
        var quality = Policies(h, fixture.Files, mappedSource: provider, familySource: provider);
        provider.Change = RegisterEmpty(map, document.Reference);
        await QualityNative(h, (access, token) => quality.CommitFamilyControlAsync(h.Db, access, provider.Owner, provider.Change, token));
        return (quality, document.Reference);
    }
}
