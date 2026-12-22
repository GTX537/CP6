using System.Data.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static CP6.Core.Services.Mes.WorkOrderTechnicalNoticeV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task GrantTechnicalRelease(Harness h)
    {
        await GrantTechnicalInbox(h);
        foreach (var action in new[] { "technical.issue", "technical.send" })
            await EngineeringAction(h, ReleaseUsePolicy.Resource, action);
    }

    private static TechnicalReleaseDeliveryService TechnicalRelease(Harness h, ReservationFixture f, WorkOrderService work) =>
        new(h.Db, new(h.Db, ReleaseAuthority(h, includeWorkOrder: true), ScopeFence(h), Baselines(h, f.Files),
            new("DEMO"), f.Clock), TechnicalInbox(h, f, work), ScopeFence(h), f.Clock);

    private static TechnicalReleaseCommandV1 TechnicalIssue(ReservationFixture f, params WorkOrderIntakeReceiptV1[] roots) =>
        new(Guid.NewGuid(), Guid.NewGuid(), 0, f.Scope.Baseline, f.Scope.ManifestDigest, f.Scope.Purpose, "试制技术依据",
            roots.Select(root => new TechnicalReleaseTargetV1(root.WorkOrderId, root.SnapshotId, root.SnapshotDigest,
                f.Scope.DispatchId, f.Signed.Authorization!, f.Scope.Site, f.Scope.From, f.Scope.Until, "ROUTING_DOCUMENTS")).ToArray());

    private static TechnicalAttemptCommandV1 Attempt(TechnicalReleaseRevisionV1 release, int index) =>
        new(Guid.NewGuid(), release.ReleaseId, release.Revision, release.Targets[index].TargetId,
            release.Targets[index].ScopeVersion, release.Targets[index].DeliveryId,
            MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(release.Targets[index])));

    private sealed class TechnicalAbort : DbCommandInterceptor
    {
        internal int Writes { get; private set; }
        internal int Lookups { get; private set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM cp6_main_owner_v1.technical_releases", StringComparison.Ordinal))
                Lookups++;
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal) ||
                !command.Parameters.Cast<DbParameter>().Any(p => p.Value is WorkOrderTechnicalInboxV1.Responses) ||
                ++Writes != 1) return result;
            await using var abort = command.Connection!.CreateCommand();
            abort.Transaction = command.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001' USING MESSAGE = '模拟工单答复整笔中止'; END $$";
            await abort.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0534_zero_read_scope_stops_before_any_release_key_lookup()
    {
        var trace = new TechnicalAbort();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [trace]);
        await RegisterScope(h);
        await EngineeringAction(h, ReleaseUsePolicy.Resource, "query");
        await EngineeringAction(h, OperationsOwnerV1.Mes, "query");
        var authority = ReleaseAuthority(h, includeWorkOrder: true);
        var fence = ScopeFence(h);
        var permit = new ReleaseUseAuthorizationService(h.Db, authority, fence, Baselines(h, new ContentStore()), new("DEMO"));
        var work = new WorkOrderService(h.Db, new MesSequenceService(h.Db), new NoOpWmsBridgeHook(), authority, fence, new("DEMO"));
        var rel = new TechnicalReleaseDeliveryService(h.Db, permit, new(h.Db, authority, work, fence), fence);
        var id = Guid.NewGuid();
        var operation = Guid.NewGuid();
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => rel.OriginalAsync(id, operation, default), 404));
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => rel.ReadAsync(id, 2, default), 404));
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => rel.AttemptAsync(id, 1, operation, default), 404));
        Assert.Equal(0, trace.Lookups);
    }

    [CurrentPermissionPostgresFact(Timeout = 880_000)]
    public async Task Wp0534_rejection_serialization_retry_expiry_and_invisible_subkeys()
    {
        var abort = new TechnicalAbort();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [new ReleasePlans(), abort]);
        await h.Db.Database.OpenConnectionAsync();
        var f = await SignedReservationSource(h, () => GrantTechnicalRelease(h), TimeSpan.FromHours(4));
        var work = IntakeOwner(h, f);
        var intent = await RegisterIntake(h, f);
        var reservation = await ReserveIntake(h, f, intent);
        var root = await work.CreateFromIntentAsync(new(intent, reservation.Reservation!,
            (await work.CreationContextAsync()).AuthorityVersion, null), default);
        var rel = TechnicalRelease(h, f, work);
        var inbox = TechnicalInbox(h, f, work);
        var r = await rel.IssueAsync(TechnicalIssue(f, root), default);
        var attempt = Attempt(r, 0);
        // 模拟传输延迟。前一次尚无回报，原操作继续取相同字节，不能把发件提交当作收件。
        var prepared = await rel.PrepareAttemptAsync(attempt, default);
        var gap = await rel.AttemptAsync(r.ReleaseId, 1, attempt.OperationId, default);
        Assert.Null(gap.Receipt);
        Assert.Equal(prepared.Attempt, gap.Attempt);
        var receipt = await inbox.ReceiveAsync(prepared.Raw!, default);
        var reject = new WorkOrderTechnicalResponseV1(Guid.NewGuid(), root.WorkOrderId, receipt.DeliveryId,
            receipt.PayloadDigest, 1, "REJECT", "现场工艺资料需重审");
        var decision = await inbox.RespondAsync(reject, default);
        Assert.Equal(2, abort.Writes);
        Assert.Equal("REJECTED", decision.State);
        f.Clock.Current = f.Scope.Until;
        Assert.Equal("TECHNICAL_WINDOW_CLOSED", await Denied(() =>
            rel.PrepareAttemptAsync(attempt with { OperationId = Guid.NewGuid() }, default), 409));
        var history = await rel.ReadAsync(r.ReleaseId, 1, default);
        Assert.Equal(decision, Assert.Single(history.Targets).Original!.History.Last());
        Assert.Equal("UNKNOWN", history.Targets[0].Original!.Readiness);
        var controller = new WorkOrderController(work);
        Task<byte[]> Denial(Guid key) => IntakeHttpDenied(controller,
            () => controller.TechnicalOriginal(root.WorkOrderId, key, inbox, default));
        var absent = await Denial(Guid.NewGuid());
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == OperationsOwnerV1.Mes);
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(absent, await Denial(receipt.DeliveryId));
        Assert.Equal(absent, await Denial(Guid.NewGuid()));
        await using var other = await SeedForDatabase(database);
        await RegisterScope(other);
        await EngineeringAction(other, OperationsOwnerV1.Mes, "query");
        var outside = TechnicalInbox(other, f, IntakeOwner(other, f));
        Assert.Equal(absent, await IntakeHttpDenied(controller,
            () => controller.TechnicalOriginal(root.WorkOrderId, receipt.DeliveryId, outside, default)));
    }

    // 独立复核在隔离 PostgreSQL 18 上实测双工单全程 1081 秒，预留同机负载波动时间。
    [CurrentPermissionPostgresFact(Timeout = 1_800_000)]
    public async Task Wp0534_two_real_obligations_replay_identical_bytes_and_keep_unknown_denominator()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [new ReleasePlans()]);
        await h.Db.Database.OpenConnectionAsync();
        // 授权目录必须先于评审冻结。冻结后增加角色动作会使原评审的权限依据过期。
        var f = await SignedReservationSource(h, () => GrantTechnicalRelease(h), TimeSpan.FromHours(4));
        var work = IntakeOwner(h, f);
        var intent = await RegisterIntake(h, f);
        var reserve = await ReserveIntake(h, f, intent);
        var creation = await work.CreationContextAsync();
        var a = await work.CreateFromIntentAsync(new(intent, reserve.Reservation!, creation.AuthorityVersion, null), default);
        var next = await RegisterIntake(h, f with
        {
            Request = f.Request with { ExecutionRequestKey = "EXEC-SECOND", ScopeFrom = "2", ScopeTo = "4" }
        });
        var reservation = Reservations(h, f);
        var second = ReservationCommand(f, next);
        second.Measures[2] = second.Measures[2] with { Maximum = "1" };
        var bytes = ReservationBytes(second);
        await reservation.BindAsync(bytes, default);
        var grant = (await reservation.ReserveAsync(bytes, default)).Receipt!;
        var b = await work.CreateFromIntentAsync(new(next, grant.Reference, creation.AuthorityVersion, null), default);
        var rel = TechnicalRelease(h, f, work);
        var command = TechnicalIssue(f, a, b);
        var publication = await rel.IssueAsync(command, default);
        Assert.Equal(2, publication.Targets.Length);
        var first = publication.Targets[0];
        Assert.NotEqual(first.Scope.Reservation, publication.Targets[1].Scope.Reservation);
        Assert.NotEqual(first.Scope.From, publication.Targets[1].Scope.From);
        Assert.NotEqual(first.TargetId, publication.Targets[1].TargetId);
        Assert.All(publication.Targets, x =>
        {
            Assert.Equal(f.Signed.Authorization, x.Scope.Authorization);
            Assert.Equal(f.Signed.Snapshot!.Technical, x.Scope.Technical);
            Assert.Equal(H45, x.Contract);
            Assert.True(x.Adoption.Required);
        });
        var attempt = Attempt(publication, 0);
        var worker = new TechnicalDeliveryWorkerV1(rel, TechnicalInbox(h, f, work));
        var sent = await worker.RunAsync(attempt, default);
        Assert.Equal("RECEIVED", sent.Receipt!.State);
        var again = await worker.RunAsync(attempt with { OperationId = Guid.NewGuid() }, default);
        Assert.Equal(sent.Receipt, again.Receipt);
        Assert.Equal(attempt.PayloadDigest, again.Receipt!.PayloadDigest);
        Assert.Equal(H46, again.Receipt.Contract);
        var read = await rel.ReadAsync(command.ReleaseId, 1, default);
        Assert.Equal(2, read.Required);
        Assert.Equal(2, read.Targets[0].Attempts.Length);
        Assert.Single(read.Targets[0].Original!.History);
        Assert.Equal("UNKNOWN", read.Targets[0].Original!.Response);
        Assert.Null(read.Targets[1].Original);
        Assert.All(read.Targets, row => Assert.Equal("UNKNOWN", row.Adoption));
        Assert.Equal(2, await h.Db.Database.SqlQueryRaw<int>(
            """SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.technical_messages""").SingleAsync());
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>(
            """SELECT count(*)::int AS "Value" FROM cp6_mes_work_order_release_v1.copy_applications""").SingleAsync());
    }

    [CurrentPermissionPostgresFact(Timeout = 880_000)]
    public async Task Wp0534_lost_commit_conflict_successor_and_revoked_disclosure()
    {
        var lost = new WorkOrderIntakeLostCommit();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [new ReleasePlans(), lost]);
        await h.Db.Database.OpenConnectionAsync();
        var f = await SignedReservationSource(h, () => GrantTechnicalRelease(h), TimeSpan.FromHours(4));
        var work = IntakeOwner(h, f);
        var intent = await RegisterIntake(h, f);
        var reservation = await ReserveIntake(h, f, intent);
        var root = await work.CreateFromIntentAsync(new(intent, reservation.Reservation!,
            (await work.CreationContextAsync()).AuthorityVersion, null), default);
        var rel = TechnicalRelease(h, f, work);
        var command = TechnicalIssue(f, root);
        var target = command.Targets[0];
        Assert.Equal("TECHNICAL_TARGET_MISMATCH", await Denied(() => rel.IssueAsync(command with
            { Targets = [target with { Authorization = target.Authorization with { Owner = "Wrong.Owner" } }] }, default), 409));
        lost.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => rel.IssueAsync(command, default), 503));
        var original = await rel.OriginalAsync(command.ReleaseId, command.OperationId, default);
        Assert.Equal(1, original.Revision);
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() =>
            rel.IssueAsync(command with { Reason = "变更发布范围" }, default), 409));
        var successor = await rel.IssueAsync(command with { OperationId = Guid.NewGuid(), ExpectedRevision = 1,
            Targets = [target with { Requirements = "ROUTING_DOCUMENTS_MATERIALS" }], Reason = "增加材料明细核查" }, default);
        Assert.Equal(original.Targets[0].TargetId, successor.Targets[0].TargetId);
        Assert.Equal(2, successor.Targets[0].ScopeVersion);
        Assert.NotEqual(original.Targets[0].DeliveryId, successor.Targets[0].DeliveryId);
        Assert.Equal("TECHNICAL_RELEASE_SUPERSEDED", await Denied(() =>
            rel.PrepareAttemptAsync(Attempt(original, 0), default), 409));
        var absent = await Denied(() => rel.OriginalAsync(command.ReleaseId, Guid.NewGuid(), default), 404);
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == OperationsOwnerV1.Mes);
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(absent, await Denied(() => rel.OriginalAsync(command.ReleaseId, command.OperationId, default), 404));
        Assert.Equal(absent, await Denied(() => rel.ReadAsync(command.ReleaseId, 2, default), 404));
    }
}
