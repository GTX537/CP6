namespace CP6.Core.Persistence;

public enum DatabaseContextKind
{
    Core,
    Space,
    IdentityPriority,
    ErpIntegration
}

/// <summary>四个上下文各自拥有独立的 PostgreSQL 迁移历史。</summary>
public sealed class DatabaseMigrationProfile
{
    private DatabaseMigrationProfile(string historyTable, DatabaseContextKind migrationOwner)
    {
        HistoryTable = historyTable;
        MigrationOwner = migrationOwner;
    }

    public string MigrationsAssembly => "CP6.Persistence.PostgreSql";
    public string HistoryTable { get; }
    public string HistorySchema => "public";
    public DatabaseContextKind MigrationOwner { get; }

    public static DatabaseMigrationProfile For(DatabaseOptions database, DatabaseContextKind context)
    {
        ArgumentNullException.ThrowIfNull(database);
        database.EnsurePostgreSql();
        var postgreSqlHistory = context switch
        {
            DatabaseContextKind.Core => "__EFMigrationsHistory",
            DatabaseContextKind.Space => "__EFMigrationsHistory_Space",
            DatabaseContextKind.IdentityPriority => "__EFMigrationsHistory_IdentityPriority",
            DatabaseContextKind.ErpIntegration => "__EFMigrationsHistory_ErpIntegration",
            _ => throw new ArgumentOutOfRangeException(nameof(context))
        };

        return new(postgreSqlHistory, context);
    }
}
