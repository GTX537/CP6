using CP6.Core.Services.Common;
using CP6.WebApi.Seed;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Platform;

public sealed partial class IamUserAssignmentsPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1008_disposition_permissions_have_no_implicit_grants()
    {
        var database=await server.CreateIsolatedDatabaseAsync();
        await using var tenant=await SeedInDatabase(database);
        await using var startup=server.ContextForDatabase(database,new TenantContext{CurrentTenantId=tenant.Tenant});
        WmsMenuSeed.EnsureSeeded(startup);
        WmsPermissionSeed.EnsureSeeded(startup);
        WmsStandardRoleSeed.EnsureSeeded(startup);
        startup.ChangeTracker.Clear();
        string[] codes=["rsv-release-plan","rsv-release-commit","rsv-use-register","rsv-use-close","rsv-demand-control"];
        Assert.Equal(codes.Order(),(await tenant.Db.Sys_MenuActions.Where(x=>x.MenuId==403 && codes.Contains(x.ActionCode))
            .Select(x=>x.ActionCode).ToArrayAsync()).Order());
        Assert.False(await tenant.Db.Sys_RoleActions.AnyAsync(x=>x.MenuId==403 && codes.Contains(x.ActionCode)));
    }
}
