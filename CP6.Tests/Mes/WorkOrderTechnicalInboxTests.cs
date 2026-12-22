using System.Data.Common;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task GrantTechnicalInbox(Harness h)
    {
        foreach (var action in new[] { "technical.receive", "technical.respond", "technical.check" })
            await EngineeringAction(h, OperationsOwnerV1.Mes, action);
    }

    private static WorkOrderTechnicalInboxV1 TechnicalInbox(Harness h, ReservationFixture fixture, WorkOrderService work) =>
        new(h.Db, ReleaseAuthority(h, includeWorkOrder: true), work, ScopeFence(h), fixture.Clock);

    [CurrentPermissionPostgresFact(Timeout = 880_000)]
    public async Task Wp0534_MES_receives_exact_bytes_and_recovers_independent_originals()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [new ReleasePlans()]);
        await h.Db.Database.OpenConnectionAsync();
        var f = await SignedReservationSource(h, () => GrantTechnicalInbox(h), TimeSpan.FromHours(4));
        var intent = await RegisterIntake(h, f);
        var reservation = await ReserveIntake(h, f, intent);
        var work = IntakeOwner(h, f);
        var root = await work.CreateFromIntentAsync(new(intent, reservation.Reservation!,
            (await work.CreationContextAsync()).AuthorityVersion, null), default);
        var inbox = TechnicalInbox(h, f, work);
        var snapshot = await work.ReadManufacturingSnapshotAsync(root.WorkOrderId, root.SnapshotId, default);
        var target = WorkOrderTechnicalScopeV1.FromIntake(root, snapshot);
        // 接收边界的独立合同样本，只测试 MES。工单、工程来源、许可与预约均由实际命令产生。
        var notice = WorkOrderTechnicalNoticeV1.Create(Guid.NewGuid(), 1, Guid.NewGuid(), 1, Guid.NewGuid(), target,
            f.Scope.From, f.Scope.Until, "ROUTING_DOCUMENTS", "试制技术交付");
        var body = MainOwnerOperationJournalV1.Encode(notice);
        Assert.Equal(notice, WorkOrderTechnicalNoticeV1.Decode(body));
        var receipt = await inbox.ReceiveAsync(body, default);
        Assert.Equal("RECEIVED", receipt.State);
        Assert.Equal(MainOwnerOperationJournalV1.Digest(body), receipt.PayloadDigest);
        Assert.Equal(receipt, await inbox.ReceiveAsync(body, default));
        Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() => inbox.ReceiveAsync(
            MainOwnerOperationJournalV1.Encode(notice with { Reason = "同键不同义务" }), default), 409));
        var received = await inbox.OriginalAsync(root.WorkOrderId, notice.DeliveryId, default);
        Assert.Equal(receipt, Assert.Single(received.History));
        Assert.Equal(("UNKNOWN", "UNKNOWN"), (received.Response, received.Readiness));
        var answer = new WorkOrderTechnicalResponseV1(Guid.NewGuid(), root.WorkOrderId, notice.DeliveryId,
            receipt.PayloadDigest, 1, "ACCEPT", "接收试制技术义务");
        var accepted = await inbox.RespondAsync(answer, default);
        Assert.Equal("ACCEPTED", accepted.State);
        Assert.Equal(accepted, await inbox.RespondAsync(answer, default));
        var check = answer with { OperationId = Guid.NewGuid(), ExpectedVersion = 2, Action = "CHECK", Reason = "核对工单工艺资料" };
        var ready = await inbox.RespondAsync(check, default);
        Assert.Equal("READY", ready.State);
        var view = await inbox.OriginalAsync(root.WorkOrderId, notice.DeliveryId, default);
        Assert.Equal([receipt, accepted, ready], view.History);
        Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => inbox.OriginalAsync(root.WorkOrderId, Guid.NewGuid(), default), 404));
    }

    private sealed class TechnicalRootTrace : DbCommandInterceptor
    {
        internal int Requests { get; private set; }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal) &&
                command.Parameters.Cast<DbParameter>().Any(p => p.Value is string name &&
                    name.StartsWith(WorkOrderTechnicalNoticeV1.Receiver + "/", StringComparison.Ordinal)))
                Requests++;
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0534_owner_guard_ignores_provisional_results_and_relocks_after_rollback()
    {
        var trace = new TechnicalRootTrace();
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database, [trace]);
        var authority = ReleaseAuthority(h, includeWorkOrder: true);
        var work = new WorkOrderService(h.Db, new MesSequenceService(h.Db), new NoOpWmsBridgeHook(), authority, ScopeFence(h), new("DEMO"));
        WorkOrderTechnicalInboxV1 Inbox() => new(h.Db, authority, work, ScopeFence(h));
        var first = Inbox();
        var second = Inbox();
        var id = Guid.NewGuid();
        var journal = new MainOwnerOperationJournalV1(h.Db);
        await using var other = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        async Task<bool> Visible()
        {
            await using var observer = await other.Database.BeginTransactionAsync();
            return await new MainOwnerOperationJournalV1(other).ReadCommitted(WorkOrderTechnicalNoticeV1.Receiver, id, default) != null;
        }
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("before_inbox");
            await first.Lock("delivery", id, default);
            await second.Lock("delivery", id, default);
            Assert.Equal(1, trace.Requests);
            await tx.RollbackToSavepointAsync("before_inbox");
            await second.Lock("delivery", id, default);
            await first.Lock("delivery", id, default);
            Assert.Equal(2, trace.Requests);
            async Task Write() => await journal.Store(WorkOrderTechnicalNoticeV1.Receiver, WorkOrderTechnicalNoticeV1.Receiver,
                id, h.User, MainOwnerOperationJournalV1.Encode(new { id }), new { id }, [id], new { test = "保存点探针" }, default);
            async Task RejectLocal()
            {
                Assert.Equal("RESOURCE_COMMITTED_SOURCE_REQUIRED", await Denied(() =>
                    ResourceGateStoreV1.RequireNoLocalWrites(h.Db, ["cp6_main_owner_v1.operations"], default), 412));
                Assert.False(await Visible());
            }
            await tx.CreateSavepointAsync("tentative");
            await Write();
            await RejectLocal();
            await tx.RollbackToSavepointAsync("tentative");
            await ResourceGateStoreV1.RequireNoLocalWrites(h.Db, ["cp6_main_owner_v1.operations"], default);
            Assert.Null(await journal.ReadCommitted(WorkOrderTechnicalNoticeV1.Receiver, id, default));
            await Write();
            await tx.ReleaseSavepointAsync("tentative");
            await RejectLocal();
            await tx.RollbackAsync();
        }
        Assert.False(await Visible());
    }
}
