using CP6.Core.Persistence;

namespace CP6.Tests.Persistence;

public sealed class DatabaseMigrationOwnershipTests
{
    [Theory]
    [InlineData(DatabaseContextKind.Core)]
    [InlineData(DatabaseContextKind.Space)]
    [InlineData(DatabaseContextKind.IdentityPriority)]
    [InlineData(DatabaseContextKind.ErpIntegration)]
    public void Retired_provider_has_no_migration_owner(DatabaseContextKind context)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            DatabaseMigrationProfile.For(new(DatabaseProvider.SqlServer), context));
        Assert.Contains("SqlServer 已停用", error.Message);
    }

    [Theory]
    [InlineData(DatabaseProvider.PostgreSql, DatabaseContextKind.Core, DatabaseContextKind.Core)]
    [InlineData(DatabaseProvider.PostgreSql, DatabaseContextKind.Space, DatabaseContextKind.Space)]
    [InlineData(DatabaseProvider.PostgreSql, DatabaseContextKind.IdentityPriority, DatabaseContextKind.IdentityPriority)]
    [InlineData(DatabaseProvider.PostgreSql, DatabaseContextKind.ErpIntegration, DatabaseContextKind.ErpIntegration)]
    public void Installation_uses_the_actual_owner_without_replaying_sql_queue_templates(
        DatabaseProvider provider, DatabaseContextKind context, DatabaseContextKind expectedOwner)
    {
        var profile = DatabaseMigrationProfile.For(new DatabaseOptions(provider), context);
        Assert.Equal(expectedOwner, profile.MigrationOwner);
        Assert.Equal("CP6.Persistence.PostgreSql", profile.MigrationsAssembly);
        Assert.Equal("public", profile.HistorySchema);
    }
}
