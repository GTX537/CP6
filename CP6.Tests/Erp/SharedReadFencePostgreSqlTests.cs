using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Sys;
using CP6.Entity.DTOs;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // GTX537/CP6#1553：读取之间可以并行，权限变更仍须等全部在途读取结束。
    private const string SharedOrderMetric = "todayOrders";

    private static Task<long> AuthorityRevision(DbContext db) => db.Database.SqlQueryRaw<long>(
        "SELECT revision AS \"Value\" FROM cp6_platform_admin_guard_v1.root WHERE singleton").SingleAsync();

    private static async Task WaitForBlocked(DbContext observer, string statement, CancellationToken ct)
    {
        while (!await observer.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM pg_stat_activity WHERE datname=current_database()
              AND pid<>pg_backend_pid() AND wait_event_type='Lock' AND query LIKE {statement}) AS "Value"
            """).SingleAsync(ct)) await Task.Delay(20, ct);
    }

    private static AuthorizationCatalogStoreV1 SharedReadCatalog()
    {
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterFields("order", [new("UnitPrice", "Price"), new("Amount", "Amount")]);
        catalog.RegisterScope("order", "Order", [1, 2, 3, 4, 5], 2);
        catalog.RegisterFields("mes-work-order", []);
        catalog.RegisterScope("mes-work-order", "Manufacturing", [1, 2, 3, 4, 5], 1);
        catalog.RegisterFields("wms-outbound-order", [new("UnitPrice", "Price")]);
        catalog.RegisterScope("wms-outbound-order", "Outbound", [1, 2, 3, 4, 5], 1);
        catalog.Seal();
        return catalog;
    }

    private static (WorkspaceMetricsV1 Metrics, WorkspacePreferencesV1 Preferences, WorkspaceNavigationV1 Navigation)
        SharedReaders(Harness h, AuthorizationCatalogStoreV1 catalog)
    {
        var http = new OperationsHttp { HttpContext = h.Http };
        var owner = new OperationsOwnerV1(h.Db, http, _ => Task.FromResult(h.User), catalog.Capture);
        var orders = new OrderReadOwnerV1(h.Db, http, _ => Task.FromResult(h.User), catalog.Capture);
        return (new(h.Db, orders, owner, new StockOperationsService(h.Db, owner), new MemoryCache(new MemoryCacheOptions())),
            new(h.Db, owner), new(h.Db, new AssetPermissions(h.Db, h.User), owner));
    }

    private async Task<Harness> SecondReader(Harness h)
    {
        var user = new Sys_User { UserName = "second-reader", Password = "x", RoleId = 72 };
        h.Db.Sys_Users.Add(user);
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        return h with
        {
            Db = server.Context(new TenantContext { CurrentTenantId = h.Tenant }), User = user.Id,
            Http = new DefaultHttpContext { User = CurrentPermissionContextTests.Principal(user.Id, h.Tenant) }
        };
    }

    [CurrentPermissionPostgresFact]
    public async Task Shared_read_fence_lets_other_users_read_while_revocation_waits_for_every_open_read()
    {
        var hook = new CommandHook(); await using var h = await Seed(hook);
        await GrantOrderReads(h); _ = await GrantOperations(h);
        await using var second = await SecondReader(h);
        var catalog = SharedReadCatalog();
        var first = SharedReaders(h, catalog); var other = SharedReaders(second, catalog);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var before = await AuthorityRevision(observer);
        var during = new Dictionary<string, string?>(); Task? revoke = null; var waited = false;
        hook.After = async command =>
        {
            // 第一位用户的读取停在事务内，已取得权限围栏。
            if (!command.CommandText.Contains("WITH field_subject")) return;
            hook.After = null;
            using var quick = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
            quick.CancelAfter(TimeSpan.FromSeconds(8));
            foreach (var key in new[] { SharedOrderMetric, "monthOrders", "activeWorkOrders", "monthCompleted", "pendingOutbound" })
                during[key] = (await other.Metrics.ReadAsync(key, "1", null, 1, quick.Token))?.Availability;
            Assert.Equal(0, (await other.Preferences.ReadAsync(quick.Token)).Revision);
            Assert.NotEmpty((await other.Navigation.ReadAsync(new HashSet<string>(), quick.Token)).PolicyVersion);
            Assert.Equal(before, await AuthorityRevision(observer));

            revoke = Task.Run(async () =>
            {
                await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
                await writer.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE public.\"Sys_Roles\" SET \"Enable\"=false WHERE \"TenantId\"={h.Tenant} AND \"RoleId\"=72", limit.Token);
            });
            await WaitForBlocked(observer, "UPDATE public.\"Sys_Roles\"%", limit.Token);
            waited = !revoke.IsCompleted;
        };
        WorkspaceCardV1? held = null;
        try { held = await first.Metrics.ReadAsync(SharedOrderMetric, "1", null, 1, limit.Token); }
        finally { if (revoke != null) await revoke; }

        Assert.Equal(5, during.Count);
        Assert.All(during, x => Assert.True(x.Value == "READY", x.Key + ": " + x.Value));
        Assert.True(waited); Assert.Equal("READY", held?.Availability);
        // 撤权提交后，两位用户的下一次读取都按新权限拒绝。
        Assert.Equal("HIDDEN", (await first.Metrics.ReadAsync(SharedOrderMetric, "1", null, 1, limit.Token))?.Availability);
        Assert.Equal("HIDDEN", (await other.Metrics.ReadAsync("activeWorkOrders", "1", null, 1, limit.Token))?.Availability);
    }

    [CurrentPermissionPostgresFact]
    public async Task Shared_read_fence_keeps_user_and_tenant_disabling_behind_an_open_operations_read()
    {
        var hook = new CommandHook(); await using var h = await Seed(hook); _ = await GrantOperations(h);
        var readers = SharedReaders(h, SharedReadCatalog());
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        foreach (var (statement, disable) in new (string, Func<DbContext, Task<int>>)[]
        {
            ("UPDATE public.\"Sys_Users\"%", db => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE public.\"Sys_Users\" SET \"Enable\"=false WHERE \"Id\"={h.User}", limit.Token)),
            ("UPDATE public.\"Sys_Tenants\"%", db => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE public.\"Sys_Tenants\" SET \"Enable\"=false WHERE \"Id\"={h.Tenant}", limit.Token))
        })
        {
            Task<int>? change = null; var waited = false;
            hook.After = async command =>
            {
                if (!command.CommandText.Contains("WITH field_subject")) return;
                hook.After = null;
                change = Task.Run(async () =>
                {
                    await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
                    return await disable(writer);
                });
                await WaitForBlocked(observer, statement, limit.Token);
                waited = !change.IsCompleted;
            };
            var card = await readers.Metrics.ReadAsync("activeWorkOrders", "1", null, 1, limit.Token);
            Assert.Equal(1, await change!); Assert.True(waited); Assert.Equal("READY", card?.Availability);
            Assert.NotEqual("READY", (await readers.Metrics.ReadAsync("activeWorkOrders", "1", null, 1, limit.Token))?.Availability);
            await observer.Database.ExecuteSqlInterpolatedAsync($"UPDATE public.\"Sys_Users\" SET \"Enable\"=true WHERE \"Id\"={h.User}");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Whole_order_reads_that_lock_the_header_stay_exclusive_and_do_not_deadlock()
    {
        var hook = new CommandHook(); await using var h = await Seed(hook); await GrantOrderReads(h);
        await h.Db.OrderDetails.Where(d => d.WebOrderDetailNo == 1).ExecuteUpdateAsync(s => s.SetProperty(d => d.HaibaiNo1, "SHARED"));
        await using var second = await SecondReader(h);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        Task<OrderDto?>? other = null; var waited = false;
        hook.After = async command =>
        {
            // 此时第一位用户已对订单头加共享锁，随后会升级为 FOR UPDATE。
            if (!command.CommandText.Contains("FOR SHARE OF d,o")) return;
            hook.After = null;
            // 两位用户的 HTTP 上下文互相独立，不能沿异步流覆盖第一位用户的身份。
            using (ExecutionContext.SuppressFlow())
                other = Task.Run(() => second.Service.LookupByHaibaiNoAsync("SHARED", null, null));
            await WaitForBlocked(observer, "%cp6_authentication_v1.acquire()%", limit.Token);
            waited = !other.IsCompleted;
        };
        var held = await h.Service.LookupByHaibaiNoAsync("SHARED", null, null);
        Assert.True(waited);
        Assert.Equal(h.Number, held!.WebOrderNo.Trim()); Assert.Equal(h.Number, (await other!)!.WebOrderNo.Trim());
    }

    [CurrentPermissionPostgresFact]
    public async Task Shared_read_fence_lets_a_waiting_revocation_go_before_reads_that_start_later()
    {
        var hook = new CommandHook(); await using var h = await Seed(hook); _ = await GrantOperations(h);
        await using var second = await SecondReader(h);
        var catalog = SharedReadCatalog();
        var first = SharedReaders(h, catalog); var other = SharedReaders(second, catalog);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        Task? revoke = null; Task<WorkspaceCardV1?>? late = null; var lateWaited = false;
        hook.After = async command =>
        {
            if (!command.CommandText.Contains("WITH field_subject")) return;
            hook.After = null;
            revoke = Task.Run(async () =>
            {
                await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
                await writer.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE public.\"Sys_Roles\" SET \"Enable\"=false WHERE \"TenantId\"={h.Tenant} AND \"RoleId\"=72", limit.Token);
            });
            await WaitForBlocked(observer, "UPDATE public.\"Sys_Roles\"%", limit.Token);
            // 撤权已在等待：此后开始的读取不得越过它，也不得按旧权限返回数据。
            using (ExecutionContext.SuppressFlow())
                late = Task.Run(() => other.Metrics.ReadAsync("activeWorkOrders", "1", null, 1, limit.Token));
            await Task.Delay(700, limit.Token);
            lateWaited = !late.IsCompleted && !revoke.IsCompleted;
        };
        var held = await first.Metrics.ReadAsync("activeWorkOrders", "1", null, 1, limit.Token);
        await revoke!;
        Assert.Equal("READY", held?.Availability); Assert.True(lateWaited);
        Assert.Equal("HIDDEN", (await late!)?.Availability);
    }
}
