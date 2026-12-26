using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Cap = CP6.Core.Services.Wms.CapacityOccupancyStoreV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task WP1060C_RootOnlyAndStableTransaction()
        {
            await using var f = await MovePurchases("NONE", sameOrder: true);
            var h = f.H;
            var db = h.Db;
            var (stock, iqc, owner) = Participants(f, h);
            var plan = await Movement(h, f.Roots);
            var before = await Totals(h);
            var reached = false;
            var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ExecuteAsync<bool>(
                OperationsOwnerV1.Stock, "query", true, async (root, ct) =>
                {
                    async Task Deny(OperationsAccessV1 other)
                    {
                        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                            stock.HoldPurchaseMoveWithinOwnerAsync(other, plan.Source, plan.Intent, iqc, ct));
                        Assert.Equal("NATIVE_UOW_UNPROVEN", error.Message);
                    }
                    f.Trace.Active = true;
                    await Deny(root.ForStockRead(db));
                    await Deny(await root.ActionAsync(OperationsOwnerV1.Stock, "edit", ct));
                    Assert.Empty(f.Trace.Log);
                    var held = await stock.HoldPurchaseMoveWithinOwnerAsync(root, plan.Source, plan.Intent, iqc, ct);
                    var outer = db.Database.CurrentTransaction!;
                    var native = outer.GetDbTransaction();
                    await db.Database.UseTransactionAsync(null, ct);
                    var replacement = await db.Database.UseTransactionAsync(native, outer.TransactionId, ct);
                    Assert.NotSame(outer, replacement);
                    Assert.Same(native, replacement!.GetDbTransaction());
                    await Deny(root);
                    Assert.Equal("NATIVE_UOW_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                        () => held.RecheckAsync(ct))).Message);
                    reached = true;
                    throw StockProfileRegistryV1.NativeRequired();
                }, default));
            Assert.True(reached);
            Assert.Equal("NATIVE_UOW_UNPROVEN", rejected.Message);
            Assert.Equal(before, await Totals(h));
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_SavepointReplacementAndLateVoid()
        {
            await using var f = await MovePurchases("NONE", sameOrder: true);
            var h = f.H;
            var (stock, iqc, owner) = Participants(f, h);
            var plan = await Movement(h, f.Roots);
            var before = await Totals(h);
            var late = false;
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, async (root, ct) =>
                {
                    var tx = h.Db.Database.CurrentTransaction!;
                    await tx.CreateSavepointAsync("before_move", ct);
                    var old = await stock.HoldPurchaseMoveWithinOwnerAsync(root, plan.Source, plan.Intent, iqc, ct);
                    await tx.RollbackToSavepointAsync("before_move", ct);
                    var held = await stock.HoldPurchaseMoveWithinOwnerAsync(root, plan.Source, plan.Intent, iqc, ct);
                    await held.RecheckAsync(ct);
                    Assert.Equal("LOCK_PLAN_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                        () => old.RecheckAsync(ct))).Message);
                    var id = f.Receipts.Last().Id;
                    await new GoodsReceiptStoreV1(h.Db).AddFact(id, "VOID", 2, new { Id = id }, ct);
                    late = true;
                    return true;
                }, default));
            Assert.True(late);
            Assert.Equal(404, error.Status);
            Assert.Equal(before, await Totals(h));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1060C_CapacityLastLockBeforeAnyWrite()
    {
        await using var h = await Seed();
        var c = await GroupSetup(h);
        var opening = await ApproveSwap(h.Db, c, false, 44);
        var groups = StockCapacityGroupV1.Groups(Guid.NewGuid(), c.Quantity.Plans[c.Plan.Id].Canonical, opening.Proof);
        Assert.Equal(2, groups.Length);
        var keys = groups.Select(g => Cap.GroupDigest(new { g.Domain.WarehouseId, g.Domain.LocationId,
            Metric = g.Domain.Metric.Id })).Order(StringComparer.Ordinal).ToArray();
        var database = h.Db.Database.GetDbConnection().Database;
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        await observer.Database.OpenConnectionAsync();
        await using var barrier = await peer.Database.BeginTransactionAsync();
        await peer.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT 1 FROM cp6_capacity_v1.domains WHERE tenant_id={h.Tenant}
            AND sandbox_id={opening.Space.SandboxScopeId!.Value} AND domain_key={keys[1]} FOR UPDATE
            """);
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        var checks = 0;
        Task Check(CancellationToken _) { checks++; return Task.CompletedTask; }
        Assert.Empty(await Cap.ApplyGroups(h.Db, opening.Space, [], default, Check));
        Assert.Equal(1, checks);
        var pending = Cap.ApplyGroups(h.Db, opening.Space, groups.Reverse().ToArray(), default, Check);
        try
        {
            var wait = await WaitForFence((NpgsqlConnection)observer.Database.GetDbConnection(),
                ((NpgsqlConnection)peer.Database.GetDbConnection()).ProcessID, "%cp6_capacity_v1.domains%FOR UPDATE%", null, pending);
            Assert.Equal(1, checks);
            // 未提交的 INSERT 对观察者不可见，直接查写者已持有的写锁。
            Assert.False(await observer.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM pg_locks l JOIN pg_class c ON c.oid=l.relation
                WHERE l.pid={wait.Backend} AND c.relnamespace='cp6_capacity_v1'::regnamespace
                AND l.granted AND l.mode='RowExclusiveLock') AS "Value"
                """).SingleAsync());
        }
        finally
        {
            await barrier.RollbackAsync();
            await pending;
        }
        Assert.NotEmpty(await pending);
        Assert.Equal(2, checks);
        await tx.RollbackAsync();
    }
}
