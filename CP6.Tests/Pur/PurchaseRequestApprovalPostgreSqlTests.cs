using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Pub;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Pur.Contracts;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using CP6.Entity.DomainModels.Pur;
using CP6.Entity.DomainModels.Wf;
using CP6.Tests.DatabaseCompatibility;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;

namespace CP6.Tests.Pur;

[Collection(CoreBusinessRelationalCollection.Name)]
public sealed class PurchaseRequestApprovalPostgreSqlTests(CoreBusinessRelationalFixture fixture)
{
    private static PurchaseRequestService Service(CP6Context db)
    {
        var engine = new FlowEngine(db, new ApproverResolver(db));
        var approval = new ApprovalServiceAdapter(new ApprovalService(db, engine), db);
        return new PurchaseRequestService(
            db, new SeqService(db), approval, Mock.Of<IPurchaseOrderService>(), new DataScopeFilter(db));
    }

    [CoreBusinessFact]
    public async Task P0_AC_P06_ConcurrentDoubleSubmitReturnsOneActiveInstance()
    {
        Assert.Equal(DatabaseProvider.PostgreSql, fixture.Database.Provider);
        var tenant = Guid.NewGuid();
        var otherTenant = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var prNo = $"P0R{Guid.NewGuid():N}"[..19];
        var flowKey = $"P06-{Guid.NewGuid():N}";
        var bindingId = Guid.NewGuid();
        await using (var seed = fixture.CreateContext(tenant))
        {
            seed.Sys_Tenants.Add(new() { Id = tenant, TenantCode = flowKey, TenantName = "采购并发审批", Enable = true });
            seed.Sys_Tenants.Add(new() { Id = otherTenant, TenantCode = flowKey + "-other", TenantName = "其他采购租户", Enable = true });
            var schema = new FlowSchema
            {
                Nodes =
                {
                    new FlowNode { Id = "approve", Type = "approval", ApproverStrategy = "Specified", ApproverUserId = approver },
                    new FlowNode { Id = "end", Type = "end" }
                },
                Edges = { new FlowEdge { From = "approve", To = "end" } }
            };
            var head = new Wf_FlowDef
            {
                Id = Guid.NewGuid(), FlowKey = flowKey, FlowName = "采购申请", FormKey = "",
                SchemaJson = JsonSerializer.Serialize(schema), Version = 1, Enable = true
            };
            seed.Wf_FlowDefs.Add(head);
            seed.Wf_FlowDefVersions.Add(new()
            {
                Id = Guid.NewGuid(), FlowDefId = head.Id, Version = 1, Status = WfDefinitionVersionStatus.Published,
                FlowNameSnapshot = head.FlowName, SchemaJson = head.SchemaJson
            });
            seed.Wf_ApprovalBindings.Add(new() { Id = bindingId, BizType = "PUR_PR", FlowKey = flowKey, Enable = true });
            seed.PurchaseRequests.Add(new()
            {
                PrNo = prNo, RequesterId = "alice", RequestDate = DateTime.UtcNow,
                Status = PrStatus.Draft, Source = PrSource.Manual, Creator = "alice"
            });
            seed.PurchaseRequestLines.Add(new()
            {
                PrNo = prNo, LineNo = 1, ItemId = "ITEM", Qty = 2, EstPrice = 10, Status = 0, Creator = "alice"
            });
            await seed.SaveChangesAsync();
        }

        try
        {
            await AssertConcurrentSubmitAsync(tenant, otherTenant, actor, approver, prNo);
        }
        finally
        {
            // BizType 全局唯一，只清理本用例创建的绑定。
            await using var cleanup = fixture.CreateContext(tenant);
            cleanup.Remove(await cleanup.Wf_ApprovalBindings.SingleAsync(x => x.Id == bindingId));
            await cleanup.SaveChangesAsync();
        }
    }

    private async Task AssertConcurrentSubmitAsync(Guid tenant, Guid otherTenant, Guid actor, Guid approver, string prNo)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var barrier = new ConcurrentSubmitBarrier(budget.Token);
        async Task<PurchaseRequest> Submit()
        {
            await using var db = fixture.CreateContext(tenant, barrier);
            var permission = new UserPermissionContext { UserId = actor, UserName = "alice", DataScopes = { ["pur-pr"] = 5 } };
            return await Service(db).SubmitForApprovalAsync(prNo, actor, "alice", permission, budget.Token);
        }

        var results = await Task.WhenAll(Submit(), Submit());
        await using var verify = fixture.CreateContext(tenant);
        var active = await verify.Wf_FlowInstances.Where(x => x.BizType == "PUR_PR" && x.BizId == prNo &&
            (x.Status == FlowInstanceStatus.Running || x.Status == FlowInstanceStatus.Suspended)).ToListAsync();
        var instance = Assert.Single(active);
        Assert.All(results, x => Assert.Equal(instance.Id.ToString(), x.ApprovalRef));
        Assert.Single(await verify.Wf_FlowTasks.Where(x => x.InstanceId == instance.Id && x.Status == FlowTaskStatus.Pending).ToListAsync());

        await using var other = fixture.CreateContext(otherTenant);
        await using var transaction = await other.Database.BeginTransactionAsync();
        var denied = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Service(other).ApproveFromApprovalAsync(prNo, instance.Id, approver.ToString()));
        Assert.Equal("E-PUR-056", denied.Message);
        var absent = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Service(other).ApproveFromApprovalAsync("absent", instance.Id, approver.ToString()));
        Assert.Equal(denied.Message, absent.Message);
        await transaction.RollbackAsync();
        var saved = await verify.PurchaseRequests.SingleAsync(x => x.PrNo == prNo);
        Assert.Equal(PrStatus.Submitted, saved.Status);
        Assert.Equal(instance.Id.ToString(), saved.ApprovalRef);
    }

    // 两个独立事务都已读取草稿并准备写入实例后同时放行，避免第二次提交退化为串行重送。
    private sealed class ConcurrentSubmitBarrier(CancellationToken budget) : SaveChangesInterceptor
    {
        private int arrivals;
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData data, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (data.Context!.ChangeTracker.Entries<Wf_FlowInstance>().Any(x => x.State == EntityState.Added))
            {
                if (Interlocked.Increment(ref arrivals) == 2) ready.TrySetResult();
                await ready.Task.WaitAsync(budget);
            }
            return result;
        }
    }
}
