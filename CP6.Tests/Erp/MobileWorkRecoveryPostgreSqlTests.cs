using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pub;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static JsonElement WorkBody(object body) => JsonSerializer.SerializeToElement(body, JsonSerializerOptions.Web);

    [TenantManagementPostgresTheory]
    [InlineData("40001")]
    [InlineData("40P01")]
    [InlineData("LOST")]
    public async Task MobileWork_original_after_abort_or_commit_loss_keeps_one_effect(string fault)
    {
        var lost = new LostPolicyCommitResponse();
        var abort = new ResourceAbortAtCommit(fault);
        await using var h = await Seed(lost, abort);
        await SeedMobileOwner(h);
        var owner = await GrantMobile(h);
        var service = MobileV2(h, owner);
        var request = WorkBody(WorkCreate(Guid.NewGuid(), Guid.NewGuid()));
        lost.Armed = fault == "LOST";
        abort.Armed = !lost.Armed;
        var result = await service.ExecuteWorkAsync(null, request, null);
        Assert.False(lost.Armed);
        Assert.Equal(fault == "LOST" ? 0 : 1, abort.Injections);
        var original = await service.WorkOriginalAsync(result.OperationId);
        Assert.Equal(WorkBody(result).GetRawText(), WorkBody(original).GetRawText());
        Assert.Single(await new MobileWorkStoreV3(h.Db).Entries().ToArrayAsync());
        Assert.Single(await service.ListWorkAsync(1, true));
        await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlRawAsync("DELETE FROM cp6_mobile_work_v3.entries"));
    }

    [CurrentPermissionPostgresFact]
    public async Task MobileWork_savepoint_and_other_connection_never_treat_staged_original_as_committed()
    {
        await using var h = await Seed();
        await SeedMobileOwner(h);
        var owner = await GrantMobile(h);
        var service = MobileV2(h, owner);
        var first = await service.ExecuteWorkAsync(null, WorkBody(WorkCreate(Guid.NewGuid(), Guid.NewGuid())), null);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var store = new MobileWorkStoreV3(h.Db);
        var other = new MobileWorkStoreV3(observer);
        var key = Guid.NewGuid();
        await using var outer = await h.Db.Database.BeginTransactionAsync();
        async Task Stage()
        {
            await outer.CreateSavepointAsync("mobile");
            await new MainOwnerOperationJournalV1(h.Db).Store(MobileWorkProtocolV3.Owner, MobileWorkProtocolV3.Contract,
                key, h.User, [1], first, [first.Task.Id], new { }, default);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_mobile_work_v3.entries(tenant_id,operation_id,task_id,revision,creator_id,warehouse_cd,from_cd,
                     to_cd,kind,source_root,execution_id,generation,status,snapshot)
                SELECT tenant_id,{key},task_id,2,creator_id,warehouse_cd,from_cd,to_cd,kind,source_root,
                     execution_id,generation,status,snapshot FROM cp6_mobile_work_v3.entries
                WHERE tenant_id={h.Tenant} AND operation_id={first.OperationId}
                """);
        }
        async Task Invisible()
        {
            Assert.False(await store.Entries().AnyAsync(x => x.Operation == key));
            Assert.False(await other.Entries().AnyAsync(x => x.Operation == key));
        }
        await Stage();
        await Invisible();
        await outer.RollbackToSavepointAsync("mobile");
        await Invisible();
        await Stage();
        await outer.ReleaseSavepointAsync("mobile");
        await Invisible();
        Assert.Equal(503, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.WorkOriginalAsync(key))).Status);
        await outer.RollbackAsync();
        await Invisible();
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.WorkOriginalAsync(key))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task MobileWork_cross_target_tag_action_revocation_and_tenant_are_checked_before_conflicts()
    {
        await using var h = await Seed();
        await SeedMobileOwner(h);
        var service = MobileV2(h, await GrantMobile(h));
        var first = await service.ExecuteWorkAsync(null, WorkBody(WorkCreate(Guid.NewGuid(), Guid.NewGuid())), null);
        var second = await service.ExecuteWorkAsync(null, WorkBody(WorkCreate(Guid.NewGuid(), Guid.NewGuid())), null);
        var request = new MobileWorkCommandV3(MobileWorkProtocolV3.Contract, Guid.NewGuid(), "assign", second.Task.Id,
            first.Task.Tag, Guid.Empty, 0, AssignedTo: "price-owner");
        Assert.Equal("WORK_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ExecuteWorkAsync(second.Task.Id, WorkBody(request), null))).Message);
        request = request with { ExpectedTag = second.Task.Tag };
        var assigned = await service.ExecuteWorkAsync(second.Task.Id, WorkBody(request), null);
        Assert.Equal("price-owner", assigned.Task.AssignedTo);
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == 461 && x.ActionCode == "assign").ExecuteDeleteAsync();
        var next = request with { OperationId = Guid.NewGuid(), ExpectedTag = assigned.Task.Tag };
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ExecuteWorkAsync(second.Task.Id, WorkBody(next), null))).Status);
        Assert.Equal(assigned.Task.Tag, (await service.WorkOriginalAsync(request.OperationId)).Task.Tag);
        await using var foreign = await Seed();
        await SeedMobileOwner(foreign);
        var other = MobileV2(foreign, await GrantMobile(foreign));
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            other.ExecuteWorkAsync(second.Task.Id, WorkBody(next), null))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => other.WorkOriginalAsync(request.OperationId))).Status);
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "wms-mobile", FieldName = "AssignedTo", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.WorkOriginalAsync(request.OperationId))).Status);
        Assert.Equal(3, await new MobileWorkStoreV3(h.Db).Entries().CountAsync());
    }

    private sealed class WorkSourceProbe : DbCommandInterceptor
    {
        internal int FileLocks;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("cp6_engineering_baseline_v1.hold_source")
                && command.Parameters.Cast<DbParameter>().Any(p => p.Value as string == "file")) FileLocks++;
            return ValueTask.FromResult(result);
        }
    }

    private static async Task<(MobileTaskV2Service Service, OperationsOwnerV1 Authority, FileContentOwnerV1 Files,
        FileContentSnapshotV1 Old, FileContentSnapshotV1 Fresh)> PrepareWorkCopies(Harness h)
    {
        byte[] bytes = [97, 98, 99];
        var input = await ContentInput(h, bytes);
        var store = new ContentStore();
        var scanner = new ContentInspector();
        var file = ContentOwner(h, store, scanner);
        await file.UploadAsync(input, new MemoryStream(bytes));
        var old = await file.ReadAsync(input.FileId);
        bytes = [97, 98, 100];
        var next = input with { OperationId = Guid.NewGuid(), FileId = Guid.NewGuid(), Digest = FileContentBytesV1.Digest(bytes) };
        await file.UploadAsync(next, new MemoryStream(bytes));
        var fresh = await file.ReadAsync(next.FileId);
        await SeedMobileOwner(h);
        await GrantMobile(h);
        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var name in new[] { "wms-mobile", "file-content", "plm-engineering-revision", "plm-engineering-product" })
        {
            catalog.RegisterScope(name, name, [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(name, name switch
            {
                "wms-mobile" => [new("AssignedTo", "执行人"), new("Instruction", "指令"), new("Remarks", "备注"), new("ExceptionDescription", "异常")],
                "file-content" => [new("Content", "内容"), new("FileName", "文件名")],
                _ => []
            });
        }
        catalog.Seal();
        var authority = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
        var files = new FileContentOwnerV1(h.Db, authority, store, scanner);
        var service = new MobileTaskV2Service(h.Db, Mock.Of<IWmsSequenceService>(), Mock.Of<IStockMovementService>(),
            new FixedWmsAccessScopeProvider(WmsAccessScope.All), owner: authority, workFiles: files);
        return (service, authority, files, old, fresh);
    }

    [CurrentPermissionPostgresFact]
    public async Task MobileWork_copy_hold_rolls_back_before_append_and_release_retries_each_key_once()
    {
        await using var h = await Seed();
        var (service, _, files, old, fresh) = await PrepareWorkCopies(h);
        var task = (await service.ExecuteWorkAsync(null, WorkBody(WorkCreate(Guid.NewGuid(), Guid.NewGuid())), null)).Task;
        var entries = new MobileWorkStoreV3(h.Db).Entries();
        Guid? previous = null;
        foreach (var snapshot in new[] { old, fresh })
        {
            var operation = Guid.NewGuid();
            var copyId = Guid.NewGuid();
            var body = WorkBody(new MobileWorkCommandV3(MobileWorkProtocolV3.Contract, operation,
                previous == null ? "adopt-copy" : "replace-copy", task.Id, task.Tag, task.ExecutionId, task.ExecutionVersion,
                Copy: new(copyId, snapshot.ContentRef, previous)));
            Task<MobileWorkReceiptV3> Submit() => service.ExecuteWorkAsync(task.Id, body, null);
            Assert.Equal("AVAILABLE", snapshot.Availability);
            await files.CommandAsync(ContentCommand(snapshot, "HOLD"));
            var held = await files.ReadAsync(snapshot.ContentRef.Id);
            Assert.Equal("HELD", held.Availability);
            var refusal = await Assert.ThrowsAsync<OrderPriceCorrectionException>(Submit);
            Assert.Equal(409, refusal.Status);
            Assert.Equal("FILE_CONTENT_NOT_AVAILABLE", refusal.Message);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.WorkOriginalAsync(operation))).Status);
            Assert.False(await entries.AnyAsync(x => x.Operation == operation || x.CopyId == copyId));
            Assert.False(await h.Db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM cp6_main_owner_v1.operations
                WHERE tenant_id={h.Tenant} AND owner={MobileWorkProtocolV3.Owner} AND operation_id={operation}
                """).AnyAsync());
            Assert.Equal(task.Tag, (await service.WorkAsync(task.Id)).Tag);
            if (previous is Guid active)
                Assert.Equal("ACTIVE", (await service.WorkCopyAsync(task.Id, active)).Status);

            await files.CommandAsync(ContentCommand(held, "RELEASE"));
            var result = await Submit();
            Assert.Equal(previous == null ? "COPY_ADOPTED" : "COPY_REPLACED", result.Outcome);
            Assert.Equal(WorkBody(result).GetRawText(), WorkBody(await Submit()).GetRawText());
            Assert.Equal(WorkBody(result).GetRawText(), WorkBody(await service.WorkOriginalAsync(operation)).GetRawText());
            Assert.Equal(task.Revision + 1, result.Task.Revision);
            Assert.Equal("ACTIVE", (await service.WorkCopyAsync(task.Id, copyId)).Status);
            Assert.Single(await entries.Where(x => x.Operation == operation || x.CopyId == copyId).ToArrayAsync());
            if (previous is Guid replaced)
            {
                var sealedCopy = await service.WorkCopyAsync(task.Id, replaced);
                Assert.Equal("SEALED", sealedCopy.Status);
                Assert.Equal(operation, sealedCopy.SealedBy);
                Assert.Equal(operation, (await entries.SingleAsync(x => x.Seals == replaced)).Operation);
            }
            previous = copyId;
            task = result.Task;
        }
        Assert.Equal(3, await entries.CountAsync());
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MobileWork_copy_exact_bytes_replacement_seal_replay_and_shared_file_lock(bool reverse)
    {
        var probe = new WorkSourceProbe();
        await using var h = await Seed(probe);
        var (service, authority, files, old, fresh) = await PrepareWorkCopies(h);
        var start = await service.ExecuteWorkAsync(null, WorkBody(WorkCreate(Guid.NewGuid(), Guid.NewGuid())), null);
        var task = start.Task;
        MobileWorkCommandV3 Copy(string action, MobileCopyInputV3 copy) => new(MobileWorkProtocolV3.Contract,
            Guid.NewGuid(), action, task.Id, task.Tag, Guid.Empty, 0, Copy: copy);
        Task<MobileWorkReceiptV3> Apply(MobileWorkCommandV3 c) => service.ExecuteWorkAsync(task.Id, WorkBody(c), null);
        var id = Guid.NewGuid();
        var issued = await Apply(Copy("adopt-copy", new(id, old.ContentRef)));
        task = issued.Task;
        var replacement = Guid.NewGuid();
        foreach (var bad in new[] { fresh.ContentRef with { Owner = "wrong" }, fresh.ContentRef with { Owner = "" },
            fresh.ContentRef with { Owner = null! }, fresh.ContentRef with { Id = Guid.Empty }, fresh.ContentRef with { Version = "2" },
            fresh.ContentRef with { Digest = new string('a', 64) }, fresh.ContentRef with { Digest = "" } })
        {
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Apply(Copy("replace-copy", new(replacement, bad, id))));
            Assert.Equal("ACTIVE", (await service.WorkCopyAsync(task.Id, id)).Status);
        }
        probe.FileLocks = 0;
        var replaced = await Apply(Copy("replace-copy", new(replacement, fresh.ContentRef, id)));
        Assert.Equal(1, probe.FileLocks);
        task = replaced.Task;
        var sealedCopy = await service.WorkCopyAsync(task.Id, id);
        Assert.Equal("SEALED", sealedCopy.Status);
        Assert.Equal(replaced.OperationId, sealedCopy.SealedBy);
        Assert.Equal("ACTIVE", (await service.WorkOriginalAsync(issued.OperationId)).Copy!.Status);
        Assert.Equal(fresh.ContentRef, (await service.WorkCopyAsync(task.Id, replacement)).Content);
        await Apply(Copy("seal-copy", new(replacement, fresh.ContentRef)));
        Assert.Equal("SEALED", (await service.WorkCopyAsync(task.Id, replacement)).Status);
        Assert.Empty(await h.Db.StockTransactions.ToArrayAsync());
        await authority.ExecuteAsync(OperationsOwnerV1.Mobile, "view", false, async (a, token) =>
        {
            await EngineeringBaselineSourceFenceV1.Begin(h.Db, token);
            var tx = h.Db.Database.CurrentTransaction!;
            await tx.CreateSavepointAsync("probe", token);
            probe.FileLocks = 0;
            Task Read() => files.ReadOwnedAsync(a, old.ContentRef.Id, token);
            Task Verify() => files.ReadPriceOriginalAsync(a, fresh.ContentRef.Id, token);
            await (reverse ? Read() : Verify());
            await (reverse ? Verify() : Read());
            Assert.Equal(1, probe.FileLocks);
            await tx.RollbackToSavepointAsync("probe", token);
            await Read();
            Assert.Equal(2, probe.FileLocks);
            return true;
        });
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "file-content", FieldName = "Content", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.WorkOriginalAsync(issued.OperationId))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.WorkCopyAsync(task.Id, id))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task MobileWork_existing_completed_task_cannot_prove_an_unseen_command()
    {
        await using var h = await Seed();
        await SeedMobileOwner(h);
        var authority = await GrantMobile(h);
        var service = MobileV2(h, authority);
        var first = await service.ExecuteWorkAsync(null, WorkBody(WorkCreate(Guid.NewGuid(), Guid.NewGuid())), null);
        var store = new MobileWorkStoreV3(h.Db);
        // 模拟后续数量适配器已经提交的历史终态，不调用或假造本次数量效果。
        var completed = await authority.ExecuteAsync(OperationsOwnerV1.Mobile, "view", true, async (a, token) =>
        {
            var state = (await store.Heads().SingleAsync(token)).Read();
            var task = state.Task with { Status = "COMPLETED", Revision = 2, Tag = Guid.NewGuid().ToString("D") };
            var source = new MobileWorkCommandV3(MobileWorkProtocolV3.Contract, Guid.NewGuid(), "complete", task.Id);
            var prior = new MobileWorkReceiptV3(source.OperationId, "complete", first.Task.Tag, task, "SIMULATED", 0);
            await store.Append(a, source, [1], state with { Task = task }, prior, token);
            return task;
        });
        var unseen = new MobileWorkCommandV3(MobileWorkProtocolV3.Contract, Guid.NewGuid(), "complete", completed.Id,
            completed.Tag, Guid.Empty, 0, DeviceId: "D1", Completion: new([], "1", completed.Profile.Digest));
        Assert.Equal("WORK_CLOSED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ExecuteWorkAsync(completed.Id, WorkBody(unseen), null))).Message);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.WorkOriginalAsync(unseen.OperationId))).Status);
        Assert.Equal("PENDING", (await service.WorkOriginalAsync(first.OperationId)).Task.Status);
    }
}
