using System.Text.RegularExpressions;
using CP6.Core.Services.Common;
using CP6.Core.Services.CrmIdentity;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Sys;
using CP6.Platform.Messaging;
using CP6.WebApi.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.ValueGeneration;
using Xunit.Abstractions;

namespace CP6.Tests.Platform;

[Collection("TenantManagementPostgres")]
public sealed class ImplicitGuidPrimaryKeyPostgreSqlTests(TenantManagementPostgresFixture server, ITestOutputHelper output)
{
    private const string UuidV4 = "^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$";

    [CurrentPermissionPostgresFact]
    public async Task Initial_administrator_has_a_persisted_uuid_v4_primary_key()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        var tenant = new TenantContext();
        await using (var db = server.ContextForDatabase(database, tenant))
        {
            if (!await db.Sys_Tenants.AnyAsync())
            {
                db.Sys_Tenants.Add(new Sys_Tenant
                {
                    Id = TenantContext.DefaultTenant,
                    TenantCode = "DEFAULT",
                    TenantName = "默认租户",
                    Enable = true
                });
                await db.SaveChangesAsync();
            }

            var fixtureCredential = $"Aa1!{Guid.NewGuid():N}";
            await InitialAdministratorSeed.EnsurePostgreSqlAsync(db, new BCryptPasswordHasher(4), fixtureCredential, default);
        }

        await using var observer = server.ContextForDatabase(database, tenant);
        var id = await observer.Sys_Users.Where(user => user.UserName == "admin" && user.IsPlatformAdmin)
            .Select(user => user.Id).SingleAsync();
        Assert.Matches(UuidV4, id.ToString("D"));
    }

    [CurrentPermissionPostgresFact]
    public async Task New_department_has_a_persisted_uuid_v4_primary_key()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        const string issuer = "https://department.example.test";
        var options = new CrmIdentityOptions { Enabled = true, Issuer = issuer, ProjectionReaderClientIds = ["fixture-reader"] };
        options.Tenants.Add(tenant.CurrentTenantId, "us");
        var bundle = Cp6ContractBundle.Load(Path.Combine(AppContext.BaseDirectory, "contracts/events/platform"));
        var runtime = new CrmIdentityRuntime(options, new IdentityEventValidator(bundle, issuer));
        await using var db = server.Context(tenant, runtime);
        var session = await IamAdministrationTestSession.ForPolicy(db);

        var id = await session.CreateDepartment("uuid-v4", "主键回归部门");

        await using var observer = server.Context(tenant);
        var persistedId = await observer.Sys_Depts.Where(dept => dept.DeptCode == "uuid-v4")
            .Select(dept => dept.Id).SingleAsync();
        Assert.Equal(id, persistedId);
        Assert.Matches(UuidV4, persistedId.ToString("D"));
    }

    [CurrentPermissionPostgresFact]
    public void Implicit_guid_primary_key_generators_all_produce_uuid_v4()
    {
        using var db = server.Context(new TenantContext());
        var selector = db.GetService<IValueGeneratorSelector>();
        var properties = db.Model.GetEntityTypes().SelectMany(entity => entity.GetDeclaredProperties())
            .Where(property => property.IsPrimaryKey() && property.ClrType == typeof(Guid)
                && property.ValueGenerated is ValueGenerated.OnAdd or ValueGenerated.OnAddOrUpdate
                && property.GetDefaultValueSql() is null && !property.TryGetDefaultValue(out _)
                && property.GetComputedColumnSql() is null)
            .ToArray();

        Assert.NotEmpty(properties);
        Assert.All(properties, property =>
        {
            var entity = (IEntityType)property.DeclaringType;
            var generator = selector.Select(property, property.DeclaringType);
            var value = Assert.IsType<Guid>(generator.Next(null!));
            var schema = entity.GetSchema() ?? db.Model.GetDefaultSchema() ?? "public";
            output.WriteLine($"UUID-PK\t{schema}\t{entity.GetTableName()}\t{entity.ClrType.Name}\t{property.Name}\t{value.Version}");
            Assert.False(generator.GeneratesTemporaryValues);
            Assert.True(Regex.IsMatch(value.ToString("D"), UuidV4), $"{entity.Name}.{property.Name} 的 UUID 版本为 {value.Version}");
        });
    }
}
