using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Mes;
using CP6.Entity.DTOs.Mes;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class WorkOrderAdmissionTrace : DbCommandInterceptor
    {
        internal int IntentLocks { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("SELECT cp6_mes_execution_v1.hold(", StringComparison.Ordinal))
                IntentLocks++;
            return ValueTask.FromResult(result);
        }
    }

    private sealed class WorkOrderIntakeLostCommit : DbTransactionInterceptor
    {
        internal bool Armed { get; set; }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken ct = default)
        {
            if (Armed)
            {
                Armed = false;
                throw new TimeoutException("模拟数据库提交后确认丢失。");
            }
            return Task.CompletedTask;
        }
    }

    private static WorkOrderService IntakeOwner(Harness h, ReservationFixture fixture) =>
        new(h.Db, new MesSequenceService(h.Db), new NoOpWmsBridgeHook(), ReleaseAuthority(h, includeWorkOrder: true), ScopeFence(h),
            new("DEMO"), Reservations(h, fixture), intakeBaselines: Baselines(h, fixture.Files));

    private static async Task<ExecutionIntentIdentity> RegisterIntake(Harness h, ReservationFixture source) =>
        (await ExecutionOwner(h).RegisterAsync(JsonSerializer.SerializeToUtf8Bytes(source.Request, JsonSerializerOptions.Web),
            default)).Original!.Identity;

    private static async Task<ReleaseReservationExpected> ReserveIntake(Harness h, ReservationFixture fixture,
        ExecutionIntentIdentity intent)
    {
        var owner = Reservations(h, fixture);
        var input = ReservationBytes(ReservationCommand(fixture, intent));
        await owner.BindAsync(input, default);
        return new(intent, (await owner.ReserveAsync(input, default)).Receipt!.Reference);
    }

    private sealed class SimulatedCp22Portion(CP6Context db, Guid actor, Guid portion, ExecutionIntentIdentity intent)
        : ICp22WorkOrderSourceBudgetV1
    {
        private const string Journal = "Test.SIMULATED.CP22.SourcePortion";
        public Guid OriginalSourcePortionId => portion;
        internal bool RejectSecondLeg { get; set; } = true;

        public async Task<Cp22WorkOrderAdmissionV1> HoldAsync(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
            ExecutionIntentOriginal original, CancellationToken ct)
        {
            Assert.Same(db, transaction);
            Assert.NotNull(db.Database.CurrentTransaction);
            Assert.Equal(intent, original.Identity);
            var journal = new MainOwnerOperationJournalV1(db);
            var approved = await journal.Read(Journal + ".Approved", portion, ct);
            Assert.NotNull(approved);
            Assert.True(MainOwnerOperationJournalV1.Matches(approved, MainOwnerOperationJournalV1.Encode(intent)));
            return new Held(this, journal);
        }

        private sealed class Held(SimulatedCp22Portion binding, MainOwnerOperationJournalV1 journal) : Cp22WorkOrderAdmissionV1
        {
            internal override Task ConfirmAsync(CancellationToken ct) => Task.CompletedTask;

            internal override async Task RecordCreatedAsync(WorkOrderIntakeReceiptV1 receipt, CancellationToken ct)
            {
                Assert.Equal(binding.Intent, receipt.Intent);
                await journal.Store(Journal, Journal, binding.Portion, binding.Actor,
                    MainOwnerOperationJournalV1.Encode(receipt.Intent), receipt, [receipt.WorkOrderId],
                    new { simulated = true }, ct);
                if (binding.RejectSecondLeg)
                    throw new OrderPriceCorrectionException("WORK_ORDER_SOURCE_BUDGET_EXCEEDED", 409);
            }
        }

        private Guid Actor => actor;
        private Guid Portion => portion;
        private ExecutionIntentIdentity Intent => intent;
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0803_admission_locks_each_root_once_and_reacquires_after_savepoint()
    {
        var trace = new WorkOrderAdmissionTrace();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var harness = await SeedForDatabase(database, [trace]);
        var source = await SignedReservationSource(harness);
        var intent = await RegisterIntake(harness, source);
        var reservationOwner = Reservations(harness, source);
        var expected = await ReserveIntake(harness, source, intent);
        await using var observer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = harness.Tenant });
        async Task<bool> CanHoldReservation()
        {
            await using var probe = await observer.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var lockIdentity = $"{ReleaseReservationStore.ReserveJournal}/{harness.Tenant}/{intent.ReservedRoot}";
            return await observer.Database.SqlQuery<bool>($"""
                SELECT pg_catalog.pg_try_advisory_xact_lock(pg_catalog.hashtextextended({lockIdentity}, 0)) AS "Value"
                """).SingleAsync();
        }

        await using var tx = await harness.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        var lease = await ScopeFence(harness).AcquireAsync();
        var before = trace.IntentLocks;
        await tx.CreateSavepointAsync("before_admission");
        var admission = await reservationOwner.HoldForAdmissionAsync(harness.Db, lease, expected, default);
        Assert.False(await CanHoldReservation());
        Assert.Equal(expected.Reservation, (await admission.ConfirmAsync(default)).Reference);
        Assert.Equal(before + 1, trace.IntentLocks);
        await tx.RollbackToSavepointAsync("before_admission");
        Assert.True(await CanHoldReservation());
        admission = await reservationOwner.HoldForAdmissionAsync(harness.Db, lease, expected, default);
        Assert.False(await CanHoldReservation());
        Assert.Equal(expected.Reservation, (await admission.ConfirmAsync(default)).Reference);
        Assert.Equal(before + 2, trace.IntentLocks);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0803_owner_close_waits_for_admission_and_late_commit_is_observed()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var harness = await SeedForDatabase(database);
        var fixture = await SignedReservationSource(harness, beforeFreeze: () => EnableClaims(harness));
        await using var peerDb = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = harness.Tenant });
        var peer = harness with { Db = peerDb };
        var (claimIntent, claimReservation) = await ReserveForClaim(harness, fixture, "WP08-03-DEV", 0, 1, "1");
        var (relIntent, relReservation) = await ReserveForClaim(harness, fixture, "WP08-03-REL", 1, 1, "1");
        var (mesIntent, mesReservation) = await ReserveForClaim(harness, fixture, "WP08-03-MES", 2, 1, "1");
        var (policy, _) = await ClaimPolicy(harness, fixture, fixture.Scope.Meter, "AFFECTED_UNIT", "10");
        fixture.Clock.Current = DateTimeOffset.UtcNow;
        var claims = Claims(harness, fixture);
        var preview = await claims.PreviewAsync(claimIntent, default);
        var seals = (await claims.ClaimAsync(ClaimBytes(preview.Command), default)).Receipt.Seals;
        Assert.NotEmpty(seals);
        var claimExpected = new ReleaseReservationExpected(claimIntent, claimReservation.Reference);
        var relExpected = new ReleaseReservationExpected(relIntent, relReservation.Reference);
        var mesExpected = new ReleaseReservationExpected(mesIntent, mesReservation.Reference);
        await ObserveIntakeAdmission(harness, fixture, claimExpected, "DEV_CLAIM_POLICY_INACTIVE",
            () => DevSend(DevOwner(peer), policy, 5, "STOP"), seals);
        await ObserveIntakeAdmission(harness, fixture, relExpected, "REL_RESERVATION_CLOSED",
            () => Reservations(peer, fixture).CloseAsync(relExpected, default));
        await ObserveIntakeAdmission(harness, fixture, mesExpected, "EXECUTION_INTENT_NOT_PENDING",
            () => ExecutionOwner(peer).CloseAsync(mesIntent, default));
        await ObserveIntakeAdmission(harness, fixture, claimExpected, "REL_SUSPENDED",
            () => PermitOwner(peer, fixture.Files, fixture.Clock).Command(
                new(Guid.NewGuid(), fixture.Scope.DispatchId, 3, "SUSPEND", "验证准入事务持锁"), default));
        Assert.Empty(await harness.Db.WorkOrders.ToArrayAsync());
    }

    private static async Task ObserveIntakeAdmission(Harness harness, ReservationFixture fixture,
        ReleaseReservationExpected expected, string rejection, Func<Task> write,
        CP6.Entity.DomainModels.Plm.DeviationClaimSeal[]? seals = null)
    {
        var reservations = Reservations(harness, fixture);
        var claims = Claims(harness, fixture);
        Task writer;
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var lease = await ScopeFence(harness).AcquireAsync();
            var held = seals == null ? await reservations.HoldForAdmissionAsync(harness.Db, lease, expected, default) : null;
            var claim = seals != null ? await claims.HoldForAdmissionAsync(harness.Db, lease, expected, seals, default) : null;
            // 先完成正常决策，再观察竞争者停在未提交的事务上。等待期间不重复运行整套工程核验。
            if (held != null) Assert.Equal(expected.Reservation, (await held.ConfirmAsync(default)).Reference);
            else Assert.Equal(seals, (await claim!.ConfirmAsync(default)).Seals);
            writer = write();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                while (!await harness.Db.Database.SqlQueryRaw<bool>("""
                    SELECT EXISTS(SELECT FROM pg_catalog.pg_locks waiter WHERE NOT waiter.granted
                      AND pg_backend_pid()=ANY(pg_catalog.pg_blocking_pids(waiter.pid))) AS "Value"
                    """).SingleAsync(timeout.Token))
                {
                    Assert.False(writer.IsCompleted);
                    await Task.Delay(25, timeout.Token);
                }
                Assert.False(writer.IsCompleted);
            }
            finally { await transaction.CommitAsync(); }
        }
        await writer;
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var lease = await ScopeFence(harness).AcquireAsync();
            Assert.Equal(rejection, await Denied(() => seals != null
                ? claims.HoldForAdmissionAsync(harness.Db, lease, expected, seals, default)
                : reservations.HoldForAdmissionAsync(harness.Db, lease, expected, default), 409));
        }
    }

    [TenantManagementPostgresTheory]
    [InlineData("TRIAL")]
    [InlineData("ENGINEERING")]
    public async Task Wp0803_work_order_adopts_original_intent_and_recovers_lost_commit(string purpose)
    {
        var fault = new WorkOrderIntakeLostCommit();
        var retries = new CommandHook();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var harness = await SeedForDatabase(database, [fault, retries]);
        var fixture = await SignedReservationSource(harness,
            beforeFreeze: () => EngineeringAction(harness, "plm-engineering-baseline", "successor"));
        if (purpose != fixture.Scope.Purpose)
            fixture = await AnotherPermit(harness, fixture with
            {
                Request = fixture.Request with { Purpose = purpose },
                Scope = fixture.Scope with { Purpose = purpose }
            });
        var intent = await RegisterIntake(harness, fixture);
        var owner = IntakeOwner(harness, fixture);
        var context = await owner.CreationContextAsync();
        var missingReservation = new WorkOrderIntakeCommandV1(intent, new(Guid.NewGuid(), 1, new string('a', 64)),
            context.AuthorityVersion, null);

        Assert.Equal("REL_RESERVATION_REQUIRED", await Denied(() => owner.CreateFromIntentAsync(missingReservation, default), 409));
        Assert.Empty(await harness.Db.WorkOrders.ToArrayAsync());
        var available = await ReserveIntake(harness, fixture, intent);
        var command = missingReservation with { Reservation = available.Reservation! };

        await using (var dirty = await harness.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            // 模拟参加方先写入本事务。在已有事务上发起建单必须拒绝，测试写入随外层回滚。
            await harness.Db.Database.ExecuteSqlRawAsync("CREATE TEMP TABLE wp0803_uncommitted_probe (id integer)");
            await harness.Db.Database.ExecuteSqlRawAsync("INSERT INTO wp0803_uncommitted_probe VALUES (1)");
            Assert.Equal("AUTHORITY_FENCE_UNAVAILABLE", await Denied(() => owner.CreateFromIntentAsync(command, default), 503));
            await dirty.RollbackAsync();
        }
        Assert.Empty(await harness.Db.WorkOrders.ToArrayAsync());

        var attempts = 0;
        retries.Before = async sql =>
        {
            if (!sql.CommandText.Contains("INSERT INTO", StringComparison.Ordinal)
                || !sql.CommandText.Contains("\"T_WorkOrder\"", StringComparison.Ordinal))
                return;
            if (++attempts != 1) return;
            await using var abort = sql.Connection!.CreateCommand();
            abort.Transaction = sql.Transaction;
            abort.CommandText = purpose == "TRIAL"
                ? "DO $$ BEGIN RAISE SQLSTATE '40001' USING MESSAGE = '模拟整笔序列化中止'; END $$"
                : "DO $$ BEGIN RAISE SQLSTATE '40P01' USING MESSAGE = '模拟整笔死锁中止'; END $$";
            await abort.ExecuteNonQueryAsync();
        };
        fault.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => owner.CreateFromIntentAsync(command, default), 503));
        retries.Before = null;
        Assert.Equal(2, attempts);
        var result = await owner.FindByIntentAsync(intent, default);
        Assert.Equal("COMMITTED", result.State);
        var original = Assert.IsType<WorkOrderIntakeReceiptV1>(result.Receipt);
        Assert.Equal(intent.ReservedRoot, original.WorkOrderId);
        Assert.Equal(original, await owner.CreateFromIntentAsync(command, default));
        var workOrder = Assert.Single(await harness.Db.WorkOrders.AsNoTracking().ToArrayAsync());
        Assert.Equal((original.WorkOrderId, 0, 2m), (workOrder.Id, workOrder.Status, workOrder.ProductionQty));
        var rebound = await ExecutionOwner(harness).ReadAsync(intent.ExecutionRequestKey, default);
        Assert.Equal(("CREATED", original.WorkOrderNo), (rebound.State, rebound.CreationReceipt?.WorkOrderNo));
        var before = await owner.ReadManufacturingSnapshotAsync(original.WorkOrderId, original.SnapshotId, default);
        Assert.Equal(purpose, before.Source.Purpose);
        Assert.Equal(available.Reservation, before.Reservation.Reference);
        Assert.NotEmpty(before.Operations);
        Assert.Equal(original.SnapshotDigest, MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(before)));
        var baselines = Baselines(harness, fixture.Files);
        var parent = await baselines.ReadAsync(before.Source.Baseline.Id);
        var technicalSuccessor = await baselines.SuccessorAsync(new(Guid.NewGuid(), parent.Reference,
            parent.Original.Command.Revision, parent.Original.Command.ExpectedEtag, "追加技术后继以核对制造快照"));
        Assert.Equal(parent.Reference, technicalSuccessor.ParentBaseline);
        var after = await owner.ReadManufacturingSnapshotAsync(original.WorkOrderId, original.SnapshotId, default);
        Assert.Equal(original.SnapshotDigest, MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(after)));

        var controller = new WorkOrderController(owner);
        var absent = await IntakeHttpDenied(controller, () => controller.ReadIntakeSnapshot(original.WorkOrderId, Guid.NewGuid(), default));
        var menu = await harness.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "mes-work-order");
        await harness.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.ActionCode == "query").ExecuteDeleteAsync();
        var revoked = await IntakeHttpDenied(controller, () => controller.ReadIntakeSnapshot(original.WorkOrderId, original.SnapshotId, default));
        var revokedKey = await IntakeHttpDenied(controller, () => controller.ReadExecutionIntake(intent, default));
        Assert.Equal(absent, revoked);
        Assert.Equal(absent, revokedKey);
        Assert.Equal(1, await harness.Db.WorkOrders.CountAsync());
    }

    private static async Task<byte[]> IntakeHttpDenied(WorkOrderController controller, Func<Task<IActionResult>> action)
    {
        var mvc = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var result = new ActionExecutedContext(mvc, [], controller);
        await new OrderOwnerResultAttribute().OnActionExecutionAsync(new ActionExecutingContext(mvc, [],
            new Dictionary<string, object?>(), controller), async () =>
        {
            try { result.Result = await action(); }
            catch (Exception error) { result.Exception = error; }
            return result;
        });
        var denial = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status404NotFound, denial.StatusCode);
        return JsonSerializer.SerializeToUtf8Bytes(denial.Value, JsonSerializerOptions.Web);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0803_cross_tenant_and_revoked_add_cannot_create_an_effect()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var request = await ExecutionSource(h);
        var registered = await ExecutionOwner(h).RegisterAsync(ExecutionBytes(request), default);
        var identity = registered.Original!.Identity;
        var command = new WorkOrderIntakeCommandV1(identity, new(Guid.NewGuid(), 1, new string('a', 64)), "待复核", null);
        var owner = new WorkOrderService(h.Db, new MesSequenceService(h.Db), new NoOpWmsBridgeHook(),
            ReleaseAuthority(h, includeWorkOrder: true), ScopeFence(h), new("DEMO"));

        await using var other = await SeedForDatabase(database);
        await RegisterScope(other);
        await EngineeringAction(other, "mes-work-order", "query");
        await EngineeringAction(other, "mes-work-order", "add");
        other.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "mes-work-order", ScopeType = 5 });
        await other.Db.SaveChangesAsync();
        other.Db.ChangeTracker.Clear();
        var outside = new WorkOrderService(other.Db, new MesSequenceService(other.Db), new NoOpWmsBridgeHook(),
            ReleaseAuthority(other, includeWorkOrder: true), ScopeFence(other), new("DEMO"));
        var outsideController = new WorkOrderController(outside);
        var foreign = await IntakeHttpDenied(outsideController,
            () => outsideController.CreateFromExecutionIntent(command, default));
        var absent = command with { Intent = identity with { ReservedRoot = Guid.NewGuid() } };
        Assert.Equal(foreign, await IntakeHttpDenied(outsideController,
            () => outsideController.ReadExecutionIntake(absent.Intent, default)));

        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "mes-work-order");
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.ActionCode == "add").ExecuteDeleteAsync();
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => owner.CreateFromIntentAsync(command, default), 404));
        Assert.Equal("PENDING", (await owner.FindByIntentAsync(identity, default)).State);
        Assert.Empty(await h.Db.WorkOrders.IgnoreQueryFilters().ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0803_cp22_simulated_budget_and_work_order_roll_back_and_commit_together()
    {
        const string source = "Test.SIMULATED.CP22.SourcePortion";
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var fixture = await SignedReservationSource(h);
        var (intent, rel) = await ReserveForClaim(h, fixture, "WP08-03-CP22", 0, 2, "1");
        var id = Guid.NewGuid();
        var journal = new MainOwnerOperationJournalV1(h.Db);
        await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            await journal.Store(source + ".Approved", source + ".Approved", id, h.User,
                MainOwnerOperationJournalV1.Encode(intent), new { simulated = true, maximum = 2 }, [id],
                new { simulated = true }, default);
            await tx.CommitAsync();
        }
        var budget = new SimulatedCp22Portion(h.Db, h.User, id, intent);
        var owner = IntakeOwner(h, fixture);
        var command = new WorkOrderIntakeCommandV1(intent, rel.Reference, (await owner.CreationContextAsync()).AuthorityVersion, null);
        var (_, otherReservation) = await ReserveForClaim(h, fixture, "WP08-03-CP22-OTHER", 2, 2, "1");
        Assert.Equal(command.Reservation.Version, otherReservation.Reference.Version);
        Assert.NotEqual(command.Reservation.Id, otherReservation.Reference.Id);
        Assert.Equal("REL_RESERVATION_CHANGED", await Denied(() => owner.CreateFromIntentAsync(
            command with { Reservation = otherReservation.Reference }, default), 412));
        Assert.Empty(await h.Db.WorkOrders.ToArrayAsync());

        Assert.Equal("WORK_ORDER_SOURCE_BUDGET_EXCEEDED", await Denied(() => owner.ReceiveCp22Async(command, budget, default), 409));
        Assert.Empty(await h.Db.WorkOrders.ToArrayAsync());
        Assert.Equal("PENDING", (await owner.FindByIntentAsync(intent, default)).State);
        await using (var read = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            Assert.Null(await journal.Read(source, id, default));

        budget.RejectSecondLeg = false;
        var receipt = await owner.ReceiveCp22Async(command, budget, default);
        Assert.Equal(receipt, await owner.ReceiveCp22Async(command, budget, default));
        var changedSource = new SimulatedCp22Portion(h.Db, h.User, Guid.NewGuid(), intent);
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT",
            await Denied(() => owner.ReceiveCp22Async(command, changedSource, default), 409));
        Assert.Equal(receipt, (await owner.FindByIntentAsync(intent, default)).Receipt);
        await using (var read = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var spent = await journal.Read(source, id, default);
            Assert.NotNull(spent);
            Assert.Equal(receipt.WorkOrderId, Assert.Single(spent.Objects));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0803_R1_committed_intake_allows_legacy_production_lifecycle_and_retains_snapshot()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        await EngineeringAction(h, OperationsOwnerV1.Mes, "issue");
        foreach (var action in new[] { "start", "suspend", "report", "complete" })
            await EngineeringAction(h, OperationsOwnerV1.Production, action);
        await EngineeringAction(h, OperationsOwnerV1.Quality, "add");

        var fixture = await SignedReservationSource(h);
        var intent = await RegisterIntake(h, fixture);
        var reserved = await ReserveIntake(h, fixture, intent);
        var intake = IntakeOwner(h, fixture);
        var authority = await intake.CreationContextAsync();
        var command = new WorkOrderIntakeCommandV1(intent, reserved.Reservation!, authority.AuthorityVersion, null);
        var receipt = await intake.CreateFromIntentAsync(command, default);
        var original = await intake.ReadManufacturingSnapshotAsync(receipt.WorkOrderId, receipt.SnapshotId, default);
        Task<WorkOrder> Header() => h.Db.WorkOrders.AsNoTracking().SingleAsync(w => w.Id == receipt.WorkOrderId);

        await intake.IssueAsync(receipt.WorkOrderNo, null);
        Assert.Equal(WorkOrderStatus.Issued, (await Header()).Status);

        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var resource in new[] { OperationsOwnerV1.Mes, OperationsOwnerV1.Production, OperationsOwnerV1.Quality })
        {
            catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(resource, []);
        }
        catalog.Seal();
        var operations = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http },
            _ => Task.FromResult(h.User), catalog.Capture);
        var sequence = new MesSequenceService(h.Db);
        // 隔离场景仅验证 MES 写入，外部通知和 WMS 桥使用空实现。
        var production = new ProductionResultService(h.Db, sequence, intake, new NoOpMesNotifier(),
            new NoOpWmsBridgeHook(), owner: operations);
        var processes = await h.Db.WorkOrderProcesses.AsNoTracking().Where(p => p.WorkOrderNo == receipt.WorkOrderNo)
            .OrderBy(p => p.SortOrder).ToArrayAsync();
        Assert.NotEmpty(processes);
        foreach (var process in processes)
        {
            var request = new ProductionResultRequest
            {
                WorkOrderNo = receipt.WorkOrderNo, ProcessCd = process.ProcessCd, TaskCd = process.TaskCd,
                OperatorCd = "WP0803", SuspendReasonCd = "TEST"
            };
            await production.StartAsync(request, null);
            Assert.Equal(WorkOrderStatus.InProgress, (await Header()).Status);
            await production.SuspendAsync(request, null);
            Assert.Equal(WorkOrderStatus.Interrupted, (await Header()).Status);
            await production.ResumeAsync(request, null);
            Assert.Equal(WorkOrderStatus.InProgress, (await Header()).Status);
            request.GoodQty = 0.25m;
            request.DefectQty = 0.125m;
            request.DefectReasonCd = "TEST";
            Assert.False(string.IsNullOrEmpty(await production.ReportAsync(request, null)));
            request.GoodQty = 0.5m;
            request.DefectQty = 0m;
            Assert.False(string.IsNullOrEmpty(await production.CompleteAsync(request, null)));
        }

        var completed = await Header();
        Assert.Equal(WorkOrderStatus.Completed, completed.Status);
        Assert.Equal(0.75m * processes.Length, completed.CompletedQty);
        Assert.Equal(0.125m * processes.Length, completed.DefectQty);
        Assert.NotNull(completed.ActualStartDate);
        Assert.NotNull(completed.ActualEndDate);
        Assert.True(completed.ActualEndDate >= completed.ActualStartDate);
        Assert.Equal("price-owner", completed.Modifier);
        Assert.NotNull(completed.ModifyDate);
        Assert.NotNull(completed.RowVersion);

        var inspection = new QualityInspectionService(h.Db, sequence, owner: operations);
        var inspectionNo = await inspection.CreateAsync(new QualityInspectionDto
        {
            WorkOrderNo = receipt.WorkOrderNo, ProcessCd = processes[^1].ProcessCd,
            InspectorCd = "WP0803", OverallResult = 1, InspectionType = 3
        }, null);
        Assert.False(string.IsNullOrEmpty(inspectionNo));
        Assert.Equal(WorkOrderStatus.Inspected, (await Header()).Status);

        Assert.Equal(receipt, (await intake.FindByIntentAsync(intent, default)).Receipt);
        var retained = await intake.ReadManufacturingSnapshotAsync(receipt.WorkOrderId, receipt.SnapshotId, default);
        Assert.Equal(MainOwnerOperationJournalV1.Encode(original), MainOwnerOperationJournalV1.Encode(retained));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0803_R1_committed_intake_rejects_frozen_head_and_legacy_graph_edits()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        await EngineeringAction(h, OperationsOwnerV1.Mes, "edit");
        var fixture = await SignedReservationSource(h);
        var intent = await RegisterIntake(h, fixture);
        var reserved = await ReserveIntake(h, fixture, intent);
        var intake = IntakeOwner(h, fixture);
        var authority = await intake.CreationContextAsync();
        var receipt = await intake.CreateFromIntentAsync(
            new WorkOrderIntakeCommandV1(intent, reserved.Reservation!, authority.AuthorityVersion, null), default);

        static void AssertFrozen(PostgresException error)
        {
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            Assert.Equal("mes_work_order_intake_legacy_write", error.ConstraintName);
        }

        AssertFrozen(await Assert.ThrowsAsync<PostgresException>(() =>
            h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."T_WorkOrder" SET "ProductCd"='OTHER', "Status"=2
                WHERE "TenantId"={h.Tenant} AND "Id"={receipt.WorkOrderId}
                """)));
        AssertFrozen(await Assert.ThrowsAsync<PostgresException>(() =>
            h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."T_WorkOrder" SET "WorkOrderNo"='OTHER-WO'
                WHERE "TenantId"={h.Tenant} AND "Id"={receipt.WorkOrderId}
                """)));
        AssertFrozen(await Assert.ThrowsAsync<PostgresException>(() =>
            h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."T_WorkOrder" SET "IsDeleted"=true
                WHERE "TenantId"={h.Tenant} AND "Id"={receipt.WorkOrderId}
                """)));
        var changedSnapshot = Guid.NewGuid();
        var snapshotError = await Assert.ThrowsAsync<PostgresException>(() =>
            h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.operations
                SET object_ids=ARRAY[{receipt.WorkOrderId}, {changedSnapshot}]
                WHERE tenant_id={h.Tenant} AND owner={WorkOrderService.IntakeJournal} AND operation_id={receipt.WorkOrderId}
                """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, snapshotError.SqlState);
        Assert.Equal("MAIN_ORIGINAL_OPERATION_IMMUTABLE", snapshotError.MessageText);

        var draft = (await intake.GetByNoAsync(receipt.WorkOrderNo))!;
        var first = draft.Processes[0];
        var originalName = first.ProcessName;
        first.ProcessName = "试改冻结工序";
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => intake.UpdateAsync(receipt.WorkOrderNo, draft, null));
        AssertFrozen(Assert.IsType<PostgresException>(failure.GetBaseException()));
        Assert.Equal(originalName, await h.Db.WorkOrderProcesses.AsNoTracking()
            .Where(p => p.WorkOrderNo == receipt.WorkOrderNo && p.ProcessCd == first.ProcessCd && p.TaskCd == first.TaskCd)
            .Select(p => p.ProcessName).SingleAsync());
        Assert.Equal(WorkOrderStatus.Draft, await h.Db.WorkOrders.AsNoTracking().Where(w => w.Id == receipt.WorkOrderId)
            .Select(w => w.Status).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0803_forward_guard_preserves_legacy_rows_and_has_no_direct_function_grants()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261208100000_StockSourceCutsV1");
        await using var h = await SeedForDatabase(database);
        var legacy = Guid.NewGuid();
        var adopted = Guid.NewGuid();
        h.Db.WorkOrders.AddRange(
            new CP6.Entity.DomainModels.Mes.WorkOrder { Id = legacy, WorkOrderNo = "LEGACY-0803", ProductCd = "P" },
            new CP6.Entity.DomainModels.Mes.WorkOrder { Id = adopted, WorkOrderNo = "INTAKE-0803", ProductCd = "P" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Task<string> Original() => h.Db.Database.SqlQuery<string>($"""
            SELECT to_jsonb(w)::text AS "Value" FROM public."T_WorkOrder" w
            WHERE w."TenantId"={h.Tenant} AND w."Id"={legacy}
            """).SingleAsync();
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp0803_legacy_wo_writer NOLOGIN;
            GRANT USAGE ON SCHEMA public, cp6_storage_core, cp6_scheduling_v1 TO wp0803_legacy_wo_writer;
            GRANT USAGE ON SEQUENCE cp6_storage_core.rowversion_v1 TO wp0803_legacy_wo_writer;
            GRANT SELECT ON cp6_scheduling_v1.openings TO wp0803_legacy_wo_writer;
            GRANT SELECT, UPDATE, DELETE ON public."T_WorkOrder" TO wp0803_legacy_wo_writer;
            """);
        var before = await Original();
        await using (var writer = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            // 先证明同一受限角色具备前滚前的原写者权限。
            await h.Db.Database.ExecuteSqlRawAsync("SET LOCAL ROLE wp0803_legacy_wo_writer");
            Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."T_WorkOrder" SET "Remarks"='旧写者前滚对照' WHERE "TenantId"={h.Tenant} AND "Id"={legacy}
                """));
            await writer.RollbackAsync();
        }
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await Original());
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT NOT EXISTS (
                SELECT FROM pg_catalog.pg_proc proc
                CROSS JOIN LATERAL pg_catalog.aclexplode(proc.proacl) grant_row
                WHERE proc.oid = 'cp6_mes_work_order_intake_v1.guard_legacy_write()'::regprocedure
                  AND grant_row.grantee <> proc.proowner
            ) AS "Value"
            """).SingleAsync());
        await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            // 迁移探针的登记只验证旧写者的数据库边界，正式建单原件由其他用例产生。
            var journal = new MainOwnerOperationJournalV1(h.Db);
            await journal.Store(WorkOrderService.IntakeJournal, WorkOrderService.IntakeJournal, adopted, h.User,
                MainOwnerOperationJournalV1.Encode(adopted), new { simulated = true }, [adopted],
                new { simulated = true }, default);
            await tx.CommitAsync();
        }
        await using (var writer = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            await h.Db.Database.ExecuteSqlRawAsync("SET LOCAL ROLE wp0803_legacy_wo_writer");
            Assert.False(await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT has_table_privilege(current_user, relation.oid, 'SELECT') AS "Value"
                FROM pg_catalog.pg_class relation
                JOIN pg_catalog.pg_namespace schema ON schema.oid = relation.relnamespace
                WHERE schema.nspname = 'cp6_main_owner_v1' AND relation.relname = 'operations'
                """).SingleAsync());
            Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."T_WorkOrder" SET "Remarks"='旧写者回归' WHERE "TenantId"={h.Tenant} AND "Id"={legacy}
                """));
            Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."T_WorkOrder" SET "Status"=2 WHERE "TenantId"={h.Tenant} AND "Id"={adopted}
                """));
            await writer.CommitAsync();
        }
        await using (var writer = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            await h.Db.Database.ExecuteSqlRawAsync("SET LOCAL ROLE wp0803_legacy_wo_writer");
            var forbidden = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM public."T_WorkOrder" WHERE "TenantId"={h.Tenant} AND "Id"={adopted}
                """));
            Assert.Equal("mes_work_order_intake_legacy_write", forbidden.ConstraintName);
            await writer.RollbackAsync();
        }
        Assert.True(await h.Db.WorkOrders.AnyAsync(x => x.Id == adopted));
    }
}
