using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.WebApi.Seed;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Platform;

public sealed partial class IamUserAssignmentsPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1007_stock_actions_are_selectable_per_tenant_without_implicit_grants_or_restart_changes()
    {
        // 隔离库实际运行启动种子。仅沿用 IAM 测试夹具的授权管理会话，不在新租户手填库存操作。
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var existing = await SeedInDatabase(database);
        await using var fresh = await SeedInDatabase(database);
        await using var dangling = await SeedInDatabase(database);
        await using var startup = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = existing.Tenant });
        WmsMenuSeed.EnsureSeeded(startup);
        startup.ChangeTracker.Clear();

        const int stock = 403;
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["query"] = "读取库存",
            ["edit"] = "执行库存写入",
            ["rsv-read"] = "读取库存预留",
            ["rsv-operation-read"] = "查询预留操作原结果",
            ["rsv-register"] = "登记库存预留请求",
            ["rsv-plan"] = "制定库存预留方案",
            ["rsv-prepare"] = "冻结库存预留方案",
            ["rsv-commit"] = "提交库存预留与背书",
            ["rsv-allocate"] = "分配已背书库存"
        };
        var codes = expected.Keys.ToArray();
        Assert.False(await fresh.Db.Sys_MenuActions.AnyAsync(x => x.MenuId == stock && codes.Contains(x.ActionCode)));
        foreach (var role in new[] { 71, 72 })
            if (!await fresh.Db.Sys_UserRoles.AnyAsync(x => x.UserId == fresh.ActorId && x.RoleId == role))
                fresh.Db.Sys_UserRoles.Add(new() { UserId = fresh.ActorId, RoleId = role });
        await fresh.Db.SaveChangesAsync();
        fresh.Db.ChangeTracker.Clear();

        var original = Guid.NewGuid();
        existing.Db.Sys_MenuActions.Add(new() { Id = original, MenuId = stock, ActionCode = "rsv-read", ActionName = "既有授权名称", Sort = 27 });
        existing.Db.Sys_RoleActions.Add(new() { RoleId = 72, MenuId = stock, ActionCode = "rsv-read" });
        await existing.Db.SaveChangesAsync();
        existing.Db.ChangeTracker.Clear();
        // 旧授权若缺操作定义，自动补定义会让本来过不了 Stock 双重检查的角色突然可写。
        dangling.Db.Sys_RoleActions.Add(new() { RoleId = 71, MenuId = stock, ActionCode = "edit" });
        await dangling.Db.SaveChangesAsync();
        dangling.Db.ChangeTracker.Clear();

        Task<Guid[]> Grants() => startup.Sys_RoleActions.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.MenuId == stock && codes.Contains(x.ActionCode)).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
        Task<Guid[]> Definitions() => startup.Sys_MenuActions.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.MenuId == stock && codes.Contains(x.ActionCode)).OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
        void Start()
        {
            WmsMenuSeed.EnsureSeeded(startup);
            WmsPermissionSeed.EnsureSeeded(startup);
            WmsStandardRoleSeed.EnsureSeeded(startup);
            startup.ChangeTracker.Clear();
        }

        var grants = await Grants();
        Assert.Equal(2, grants.Length);
        Start();
        var first = await Definitions();
        Assert.Equal(grants, await Grants());
        Start();
        Assert.Equal(first, await Definitions());
        Assert.Equal(grants, await Grants());

        var editor = await PolicySession(fresh).Service.ReadAsync("actions", 72, fresh.Actor, default);
        Assert.Contains(editor.Catalog.Menus, m => m.MenuId == stock && m.MenuKey == "wms-stock" && m.Enable);
        foreach (var (code, name) in expected)
        {
            var option = Assert.Single(editor.Catalog.Actions, a => a.MenuId == stock && a.ActionCode == code);
            Assert.Equal(name, option.ActionName);
            Assert.Equal(1, await existing.Db.Sys_MenuActions.CountAsync(a => a.MenuId == stock && a.ActionCode == code));
        }
        Assert.DoesNotContain(editor.Function.Actions, x => x.MenuId == stock && codes.Contains(x.ActionCode));
        Assert.False(await fresh.Db.Sys_RoleActions.AnyAsync(x => x.MenuId == stock && codes.Contains(x.ActionCode)));
        var permissions = await new PermissionAggregator(fresh.Db).BuildAsync(fresh.ActorId);
        Assert.Contains(71, permissions.RoleIds);
        Assert.Contains(72, permissions.RoleIds);
        Assert.DoesNotContain(codes, code => permissions.ActionKeys.Contains("wms-stock:" + code));
        var kept = await existing.Db.Sys_MenuActions.SingleAsync(x => x.Id == original);
        Assert.Equal(("既有授权名称", 27), (kept.ActionName, kept.Sort));
        Assert.True(await existing.Db.Sys_RoleActions.AnyAsync(x => x.RoleId == 72 && x.MenuId == stock && x.ActionCode == "rsv-read"));
        Assert.False(await dangling.Db.Sys_MenuActions.AnyAsync(x => x.MenuId == stock && x.ActionCode == "edit"));
        Assert.True(await dangling.Db.Sys_RoleActions.AnyAsync(x => x.RoleId == 71 && x.MenuId == stock && x.ActionCode == "edit"));
        Assert.True(await fresh.Db.Sys_RoleActions.AnyAsync(x => x.RoleId == 1 && x.MenuId == stock && x.ActionCode == "adjust"));
    }
}
