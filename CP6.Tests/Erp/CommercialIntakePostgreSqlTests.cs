using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.ErpIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static CP6.Tests.Erp.CommercialOriginalWireTests;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("CurrentPermissionPostgres")]
public sealed partial class CommercialIntakePostgreSqlTests(CurrentPermissionPostgresFixture fixture)
{
    [Theory]
    [InlineData("/internal/main/v1/commercial-intakes/receive")]
    [InlineData("/internal/main/v1/crm-handoff-originals/query")]
    [InlineData("/api/main/v1/commercial-intakes/query")]
    [InlineData("/api/main/v1/commercial-intakes/detail")]
    [InlineData("/api/main/v1/commercial-intakes/context")]
    [InlineData("/api/main/v1/commercial-intakes/decisions")]
    [InlineData("/api/main/v1/commercial-intakes/commands/{operationId}")]
    public void Main_exposes_one_owner_route(string path)
    {
        var api = typeof(CP6.WebApi.Controllers.Plm.EngineeringRequirementController).Assembly;
        var routes = api.GetTypes().Where(type => typeof(ControllerBase).IsAssignableFrom(type))
            .SelectMany(type => type.GetMethods()).SelectMany(m => m.GetCustomAttributes(false))
            .OfType<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>();
        var route = Assert.Single(routes, x => x.Template == path);
        Assert.Equal(path.Contains("commands/") ? "GET" : "POST", Assert.Single(route.HttpMethods));
    }

    [CurrentPermissionPostgresFact]
    public async Task Upgrade_freezes_one_tenant_handoff_root_and_keeps_prior_aggregate()
    {
        var scenario = await CommercialProtectionScenario.CreateAsync(fixture, forward: true);
        await using var db = await scenario.OpenAsync();
        await using var query = new NpgsqlCommand("""
            SELECT count(*) FROM erp_integration."Aggregate" WHERE "LastRequestVersion"=7 AND "LastAggregateVersion"=9;
            SELECT to_regclass('erp_integration.ic_handoff_v1')::text;
            """, db);
        await using var read = await query.ExecuteReaderAsync();
        Assert.True(await read.ReadAsync());
        Assert.Equal(1, read.GetInt64(0));
        Assert.True(await read.NextResultAsync());
        Assert.True(await read.ReadAsync());
        Assert.False(read.IsDBNull(0), "缺少租户内唯一 H 根");
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Upgrade_registers_only_three_commercial_actions_for_existing_tenants_and_never_grants_a_role()
    {
        var name = "ic_" + Guid.NewGuid().ToString("N");
        await using (var admin = await fixture.OpenOwnerAsync())
            await CurrentPermissionPostgresFixture.Sql(admin, "CREATE DATABASE " + name);
        await using var sample = fixture.Context(FixtureTenant, name);
        var storage = new DatabaseOptions(DatabaseProvider.PostgreSql);
        var profile = DatabaseMigrationProfile.For(storage, DatabaseContextKind.Core);
        var options = DatabaseContextOptions.Configure(new DbContextOptionsBuilder<CP6Context>(), storage,
            sample.Database.GetConnectionString()!, profile.MigrationsAssembly, profile.HistoryTable, profile.HistorySchema).Options;
        await using var db = new CP6Context(options, new TenantContext { CurrentTenantId = FixtureTenant });
        await db.GetService<IMigrator>().MigrateAsync("20261212015000_EstimateCalculationV2");
        db.Sys_Tenants.Add(new() { Id = FixtureTenant, TenantCode = "INTAKE", TenantName = "模拟" });
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync();
        var menu = await db.Sys_Menus.SingleAsync(m => m.MenuKey == "commercial-intake");
        Assert.Null(menu.RoutePath);
        Assert.Equal(["decide", "query", "result"], await db.Sys_MenuActions.Where(a => a.MenuId == menu.MenuId)
            .OrderBy(a => a.ActionCode).Select(a => a.ActionCode).ToArrayAsync());
        Assert.False(await db.Sys_RoleActions.AnyAsync(a => a.MenuId == menu.MenuId));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}
