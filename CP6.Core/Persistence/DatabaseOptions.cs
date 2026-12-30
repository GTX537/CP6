using Microsoft.Extensions.Configuration;

namespace CP6.Core.Persistence;

public enum DatabaseProvider
{
    SqlServer,
    PostgreSql
}

/// <summary>部署和设计期仅接受 PostgreSQL。离线兼容性对照仍可显式构造旧模型。</summary>
public sealed class DatabaseOptions
{
    public const string ProviderConfigurationKey = "Database:Provider";

    internal const string InvalidProviderMessage = "Database:Provider 仅支持 PostgreSql。";
    internal const string RetiredProviderMessage = "Database:Provider 的 SqlServer 已停用，请改用 PostgreSql。";

    public DatabaseOptions(DatabaseProvider provider)
    {
        if (provider is not (DatabaseProvider.SqlServer or DatabaseProvider.PostgreSql))
            throw new InvalidOperationException(InvalidProviderMessage);

        Provider = provider;
    }

    public DatabaseProvider Provider { get; }

    internal void EnsurePostgreSql()
    {
        if (Provider != DatabaseProvider.PostgreSql)
            throw new InvalidOperationException(RetiredProviderMessage);
    }

    public static DatabaseOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var value = configuration[ProviderConfigurationKey];
        var hasProviderKey = configuration.GetSection("Database").GetChildren()
            .Any(section => string.Equals(section.Key, "Provider", StringComparison.OrdinalIgnoreCase));

        if (value is null && !hasProviderKey)
            return new(DatabaseProvider.PostgreSql);

        return value switch
        {
            "SqlServer" => throw new InvalidOperationException(RetiredProviderMessage),
            "PostgreSql" => new(DatabaseProvider.PostgreSql),
            _ => throw new InvalidOperationException(InvalidProviderMessage)
        };
    }
}
