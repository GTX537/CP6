using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.CrmIdentity;
using CP6.Core.Services.ErpIntegration;
using CP6.Space.Application;
using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit.Abstractions;

namespace CP6.Tests.Persistence;

[Collection("CurrentPermissionPostgres")]
public sealed class PostgreSqlInstallationTests(CurrentPermissionPostgresFixture server, ITestOutputHelper output)
{
    [CurrentPermissionPostgresFact]
    public async Task Empty_database_installs_all_four_default_chains_with_separate_histories()
    {
        var database = DatabaseOptions.FromConfiguration(new ConfigurationBuilder().Build());
        Assert.Equal(DatabaseProvider.PostgreSql, database.Provider);
        var name = "pg_only_" + Guid.NewGuid().ToString("N");
        await using (var admin = await server.OpenOwnerAsync("postgres"))
            await CurrentPermissionPostgresFixture.Sql(admin, $"CREATE DATABASE {name}");
        await using var connection = await server.OpenOwnerAsync(name, "public");
        var histories = new HashSet<string>();

        DbContextOptions<T> Options<T>(DatabaseContextKind kind) where T : DbContext
        {
            var profile = DatabaseMigrationProfile.For(database, kind);
            Assert.Equal(kind, profile.MigrationOwner);
            Assert.Equal("public", profile.HistorySchema);
            Assert.True(histories.Add(profile.HistoryTable));
            return DatabaseContextOptions.Configure(new DbContextOptionsBuilder<T>(), database, connection,
                profile.MigrationsAssembly, profile.HistoryTable, profile.HistorySchema).Options;
        }

        await using var core = new CP6Context(Options<CP6Context>(DatabaseContextKind.Core));
        await using var space = new SpaceContext(Options<SpaceContext>(DatabaseContextKind.Space),
            new Execution(), new SystemSpaceClock());
        await using var identity = new IdentityMessagingContext(Options<IdentityMessagingContext>(DatabaseContextKind.IdentityPriority));
        await using var erp = new ErpIntegrationContext(Options<ErpIntegrationContext>(DatabaseContextKind.ErpIntegration));
        DbContext[] contexts = [core, space, identity, erp];
        foreach (var context in contexts)
        {
            context.Database.SetCommandTimeout(120);
            Assert.Empty(await context.Database.GetAppliedMigrationsAsync());
            await context.Database.MigrateAsync();
        }

        foreach (var context in contexts)
        {
            var expected = context.Database.GetMigrations().ToArray();
            Assert.NotEmpty(expected);
            Assert.Equal(expected, await context.Database.GetAppliedMigrationsAsync());
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
            output.WriteLine($"{context.GetType().Name} 已应用 {expected.Length} 条，最后一条为 {expected[^1]}。");
        }
    }

    private sealed class Execution : ISpaceExecutionContext
    {
        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid ActorId { get; } = Guid.NewGuid();
    }
}
