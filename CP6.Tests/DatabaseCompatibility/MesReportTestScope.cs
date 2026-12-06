using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.DatabaseCompatibility;

internal sealed class MesReportTestScope : IAsyncDisposable
{
    private const int ReportRole = 7306;
    private readonly CP6Context? db;
    private readonly bool ownsTenant;
    private readonly Guid actor;

    private MesReportTestScope(MesDashboardDapperService service, CP6Context? db = null,
        bool ownsTenant = false, Guid actor = default)
    {
        Service = service;
        this.db = db;
        this.ownsTenant = ownsTenant;
        this.actor = actor;
    }

    internal MesDashboardDapperService Service { get; }

    internal static async Task<MesReportTestScope> OpenAsync(Wp5ReportsRelationalFixture fixture,
        DbConnection connection, Guid? reportTenant = null)
    {
        if (fixture.Database.Provider != DatabaseProvider.PostgreSql)
            return new(new MesDashboardDapperService(connection));

        var tenant = reportTenant ?? Guid.NewGuid();
        var db = fixture.CreateContext(tenant);
        try
        {
            // 仅在隔离测试库内设置模拟报表账号及其租户内查询授权。
            if (reportTenant is null)
                db.Sys_Tenants.Add(new Sys_Tenant
                {
                    Id = tenant, TenantCode = "mes-report-" + tenant.ToString("N"), TenantName = "模拟报表租户"
                });
            var actor = Guid.NewGuid();
            db.Sys_Roles.Add(new Sys_Role { RoleId = ReportRole, RoleName = "模拟报表查询员" });
            db.Sys_Users.Add(new Sys_User
            {
                Id = actor, UserName = "mes-report-" + actor.ToString("N"), RoleId = ReportRole, Enable = true
            });

            var catalog = new AuthorizationCatalogStoreV1();
            foreach (var (resource, id) in new[]
            {
                (OperationsOwnerV1.MesDashboard, 309), (OperationsOwnerV1.Mes, 302), (OperationsOwnerV1.Production, 304)
            })
            {
                var menu = await db.Sys_Menus.SingleOrDefaultAsync(row => row.MenuKey == resource);
                var menuId = menu?.MenuId ?? id;
                if (menu is null)
                    db.Sys_Menus.Add(new Sys_Menu { MenuId = menuId, MenuKey = resource, MenuName = resource, Enable = true });
                if (!await db.Sys_MenuActions.AnyAsync(row => row.MenuId == menuId && row.ActionCode == "query"))
                    db.Sys_MenuActions.Add(new() { MenuId = menuId, ActionCode = "query", ActionName = "查询" });
                db.Sys_RoleActions.Add(new() { RoleId = ReportRole, MenuId = menuId, ActionCode = "query" });
                db.Sys_RoleDataScopes.Add(new() { RoleId = ReportRole, ResourceKey = resource, ScopeType = 5 });
                catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 1);
                catalog.RegisterFields(resource, []);
            }
            catalog.Seal();
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var http = new ReportHttpContext(new DefaultHttpContext
            {
                User = CurrentPermissionContextTests.Principal(actor, tenant)
            });
            var owner = new OperationsOwnerV1(db, http, _ => Task.FromResult(actor), catalog.Capture);
            return new(new MesDashboardDapperService(connection, new MesDashboardService(db, owner)),
                db, reportTenant is null, actor);
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (db is null) return;
        await using (db)
        await using (var cleanup = await db.Database.BeginTransactionAsync())
        {
            await db.Sys_RoleActions.Where(row => row.RoleId == ReportRole).ExecuteDeleteAsync();
            await db.Sys_RoleDataScopes.Where(row => row.RoleId == ReportRole).ExecuteDeleteAsync();
            await db.Sys_Users.Where(row => row.Id == actor).ExecuteDeleteAsync();
            await db.Sys_Roles.Where(row => row.RoleId == ReportRole).ExecuteDeleteAsync();
            if (ownsTenant)
                await db.Sys_Tenants.Where(row => row.Id == db.CurrentTenantId).ExecuteDeleteAsync();
            await cleanup.CommitAsync();
        }
    }

    private sealed class ReportHttpContext(HttpContext context) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = context;
    }
}
