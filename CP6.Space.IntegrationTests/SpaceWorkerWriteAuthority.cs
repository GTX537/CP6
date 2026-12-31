using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Sys;
using CP6.Space.Application;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.IntegrationTests;

// 仅供显式选择的后台写入用例。在作业事务中读取隔离库实际权限，不替换宿主注册。
internal sealed class SpaceWorkerWriteAuthority(ISpaceExecutionContext execution) : ISpaceArtifactWriteAuthority
{
    private static readonly string[] ApplyActions = ["model:edit", "model:review-ai"];

    internal static Sys_Tenant Tenant(Guid id) => new()
    {
        Id = id, TenantCode = id.ToString("N")[..12], TenantName = "空间作业测试", Enable = true
    };

    internal static async Task<SpaceWorkerWriteAuthority> GrantAsync(
        SpaceRelationalFixture database, ISpaceExecutionContext execution, SpaceJobType kind)
    {
        await using var core = database.CreateCoreContext(execution.TenantId);
        core.Sys_Tenants.Add(Tenant(execution.TenantId));
        // 克隆和校验的元数据写入只核租户。生成提交还要在写入前和提交时复核申请人的动作。
        if (kind == SpaceJobType.ApplyGeneration)
        {
            const int role = 72;
            core.Sys_Roles.Add(new() { RoleId = role, RoleName = "空间设计员", Enable = true });
            core.Sys_Users.Add(new()
            {
                Id = execution.ActorId, UserName = execution.ActorId.ToString("N"), RoleId = role, Enable = true
            });
            var menu = await core.Sys_Menus.SingleOrDefaultAsync(x => x.MenuKey == "space");
            if (menu is null)
            {
                menu = new() { MenuId = 32740, MenuKey = "space", MenuName = "空间设计", Enable = true };
                core.Sys_Menus.Add(menu);
            }
            await core.SaveChangesAsync();
            foreach (var action in ApplyActions)
            {
                if (!await core.Sys_MenuActions.AnyAsync(x => x.MenuId == menu.MenuId && x.ActionCode == action))
                    core.Sys_MenuActions.Add(new() { MenuId = menu.MenuId, ActionCode = action, ActionName = action });
                core.Sys_RoleActions.Add(new() { RoleId = role, MenuId = menu.MenuId, ActionCode = action });
            }
        }
        else
            Assert.True(kind is SpaceJobType.CloneVersion or SpaceJobType.Validate);
        await core.SaveChangesAsync();
        return new(execution);
    }

    private Task<CP6Context> OpenCoreAsync(SpaceContext space, CancellationToken ct)
    {
        Assert.Equal(execution.TenantId, space.CurrentTenantId);
        Assert.NotNull(space.Database.CurrentTransaction);
        return DatabaseSharedContext.CreateAsync<CP6Context>(space, DatabaseContextKind.Core,
            options => new(options, new TenantContext { CurrentTenantId = execution.TenantId }), ct);
    }

    public async Task<DateTime?> AuthorizeTenantAsync(SpaceContext space, CancellationToken ct)
    {
        await using var core = await OpenCoreAsync(space, ct);
        // 与宿主使用同一认证根，沿用当前作业事务，不能用准备阶段的租户快照代替。
        await AuthenticationCompletionGateV1.AcquireAsync(core, ct);
        var tenant = await core.Sys_Tenants.AsNoTracking().SingleAsync(x => x.Id == execution.TenantId, ct);
        Assert.True(tenant.Enable);
        ConfirmTenantExpiry(tenant.ExpireDate);
        return tenant.ExpireDate;
    }

    public void ConfirmTenantExpiry(DateTime? expiresAt) =>
        Assert.True(expiresAt is null || expiresAt > DateTime.Now);

    public async Task AuthorizeDesignActorAsync(SpaceContext space, Guid actor, SpaceJobType kind, CancellationToken ct)
    {
        Assert.Equal(execution.ActorId, actor);
        Assert.Equal(SpaceJobType.ApplyGeneration, kind);
        await using var core = await OpenCoreAsync(space, ct);
        // 聚合器的 PostgreSQL 分支直接调用宿主使用的 PostgreSqlPermissionReader。
        var current = await new PermissionAggregator(core).BuildAsync(actor, ct);
        var enabled = await (from a in core.Sys_MenuActions.AsNoTracking()
                             join m in core.Sys_Menus on a.MenuId equals m.MenuId
                             where m.Enable && m.MenuKey == "space"
                             select a.ActionCode).ToArrayAsync(ct);
        foreach (var action in ApplyActions)
        {
            Assert.Contains(action, enabled);
            Assert.Contains("space:" + action, current.ActionKeys);
        }
    }
}
