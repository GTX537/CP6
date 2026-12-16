using System.Data.Common;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plan;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class SupplyNativeArbiter : DbCommandInterceptor
    {
        internal int Registrations;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO cp6_plan_supply_v1.native_facts")) Registrations++;
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_R1_contender_waits_for_first_native_insert_and_keeps_the_losing_page()
    {
        await using var h = await Seed();
        var wide = await SupplyWindow(h);
        var shorter = wide with { Until = wide.Until.AddDays(-1) };
        var stock = SupplyFact(wide, "WMS", "STOCK", 80);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var first = await h.Db.Database.BeginTransactionAsync();
        await using var second = await other.Database.BeginTransactionAsync();
        var peerPid = await other.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
        await new SupplyStoreV1(h.Db).AppendPage(Guid.NewGuid(), "A", SourcePage(wide, "WMS", stock), default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var contender = new SupplyStoreV1(other).AppendPage(Guid.NewGuid(), "A",
            SourcePage(shorter, "WMS", stock with { Quantity = 100 }), timeout.Token);
        var blocked = false;
        try
        {
            while (!contender.IsCompleted && !blocked)
            {
                blocked = await h.Db.Database.SqlQuery<bool>($"""
                    SELECT pg_backend_pid() = ANY(pg_blocking_pids({peerPid})) AS "Value"
                    """).SingleAsync(timeout.Token);
                if (!blocked) await Task.Delay(20, timeout.Token);
            }
        }
        finally
        {
            await first.CommitAsync();
            await contender;
        }
        await second.CommitAsync();
        Assert.True(blocked, "第二窗口必须等待同一原生主键的未决写入");
        var digest = await h.Db.Database.SqlQuery<string>($"""
            SELECT digest AS "Value" FROM cp6_plan_supply_v1.native_facts WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        Assert.Equal(SupplyStoreV1.Hash(stock), digest);
        var store = new SupplyStoreV1(h.Db);
        var losingPage = Assert.Single(await store.Pages(SupplyStoreV1.Scope(shorter), await store.Snapshot(default), default));
        Assert.Equal(100, Assert.Single(losingPage.Page.Facts).Quantity);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_R1_H3_unique_root_once_in_either_order_and_again_after_savepoint_rollback()
    {
        var counter = new SupplyNativeArbiter();
        await using var h = await Seed(counter);
        var wide = await SupplyWindow(h);
        var shorter = wide with { Until = wide.Until.AddDays(-1) };
        foreach (var reverse in new[] { false, true })
        {
            counter.Registrations = 0;
            var stock = SupplyFact(wide, "WMS", "STOCK", 80);
            var first = SourcePage(wide, "WMS", stock, stock);
            var second = SourcePage(shorter, "WMS", stock with { Quantity = 100 });
            await using var transaction = await h.Db.Database.BeginTransactionAsync();
            await transaction.CreateSavepointAsync("before_supply");
            await new SupplyStoreV1(h.Db).AppendPage(Guid.NewGuid(), "A", reverse ? second : first, default);
            await new SupplyStoreV1(h.Db).AppendPage(Guid.NewGuid(), "A", reverse ? first : second, default);
            Assert.Equal(1, counter.Registrations);
            await transaction.RollbackToSavepointAsync("before_supply");
            await new SupplyStoreV1(h.Db).AppendPage(Guid.NewGuid(), "A", first, default);
            Assert.Equal(2, counter.Registrations);
            await transaction.RollbackAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_R1_H1_uncommitted_conflicts_and_originals_never_change_committed_frontier()
    {
        await using var h = await Seed();
        var wide = await SupplyWindow(h);
        var scope = SupplyStoreV1.Scope(wide);
        var stock = SupplyFact(wide, "WMS", "STOCK", 80);
        await SeedSupply(Supply(h), wide, stock);
        var shorter = wide with { Until = wide.Until.AddDays(-1) };
        var page = SourcePage(shorter, "WMS", stock with { Quantity = 100 });
        var operation = Guid.NewGuid();
        var receipt = new SupplyReceiptV1(operation, Guid.NewGuid(), "PAGE", "RECEIVED", shorter.PolicyVersion, SupplyStoreV1.Hash(page));
        var store = new SupplyStoreV1(h.Db);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var observer = new SupplyStoreV1(other);
        var initial = await observer.Current(scope, default);
        await using var reader = await other.Database.BeginTransactionAsync();
        var journal = new MainOwnerOperationJournalV1(h.Db);
        var peer = new MainOwnerOperationJournalV1(other);
        async Task Stage()
        {
            await store.AppendPage(receipt.Id, "A", page, default);
            await journal.Store("PLAN_SUPPLY", "PLAN-SUP-01/1", operation, h.User, MainOwnerOperationJournalV1.Encode(page),
                new { Receipt = receipt, Window = shorter }, [receipt.Id, shorter.PolicyVersion], new { }, default);
        }
        async Task CheckPending()
        {
            Assert.NotNull(await journal.Read("PLAN_SUPPLY", operation, default));
            Assert.Null(await peer.ReadCommitted("PLAN_SUPPLY", operation, default));
            Assert.Equal("IAM_AUTHORITY_UNAVAILABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                Supply(h).OriginalAsync(operation))).Message);
            Assert.Equal(initial, await store.Current(scope, default));
            Assert.Equal(initial, await observer.Current(scope, default));
        }
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("before_conflict");
            await Stage();
            await CheckPending();
            await tx.RollbackToSavepointAsync("before_conflict");
            Assert.Null(await journal.Read("PLAN_SUPPLY", operation, default));
            Assert.Empty(await store.Pages(SupplyStoreV1.Scope(shorter), await store.Snapshot(default), default));
            await Stage();
            await tx.ReleaseSavepointAsync("before_conflict");
            await CheckPending();
            await tx.RollbackAsync();
        }
        Assert.Null(await peer.ReadCommitted("PLAN_SUPPLY", operation, default));
        Assert.Equal(initial, await store.Current(scope, default));
        await using var writer = await h.Db.Database.BeginTransactionAsync();
        await Stage();
        var before = await observer.Snapshot(default);
        await writer.CommitAsync();
        Assert.NotNull(await peer.ReadCommitted("PLAN_SUPPLY", operation, default));
        Assert.NotEqual(initial, await observer.Current(scope, default));
        var old = SupplyProjectionV1.Create(new(Guid.NewGuid(), wide, 5), "A", 8, await observer.Pages(scope, before, default));
        Assert.Equal("COMPLETE", old.State);
        var now = SupplyProjectionV1.Create(new(Guid.NewGuid(), wide, 5), "A", 8,
            await observer.Pages(scope, await observer.Snapshot(default), default));
        Assert.Contains("NATIVE_CONFLICT", now.Reasons);
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_R1_parent_requires_owner_object_line_and_version_even_if_other_fields_match()
    {
        await using var h = await Seed();
        var window = await SupplyWindow(h);
        var plan = SupplyFact(window, "PLAN", "CONVERTED", 80);
        var po = SupplyFact(window, "PUR", "PO", 80, plan);
        var parent = plan.Native;
        foreach (var wrong in new SupplyNativeV1?[] { null, parent with { Owner = "" }, parent with { Owner = null! },
                     parent with { Owner = "MES" }, parent with { ObjectId = Guid.NewGuid() }, parent with { LineId = Guid.NewGuid() },
                     parent with { Version = null }, parent with { Version = 2 } })
        {
            var cut = ProjectSupply(window, plan, po with { Parent = wrong });
            Assert.Equal("UNKNOWN", cut.State);
            Assert.Contains("TRANSITION_UNRESOLVED", cut.Reasons);
            Assert.Empty(cut.Rows);
        }
    }
}
