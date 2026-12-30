using CP6.WebApi.Configuration;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Tests.Persistence;

internal static class PostgreSqlCoreSnapshot
{
    internal static IModel Model { get; } = Load();

    private static IModel Load()
    {
        using var context = new CP6ContextDesignFactory().CreateDbContext(["--Database:Provider=PostgreSql"]);
        var snapshot = context.GetService<IMigrationsAssembly>().ModelSnapshot
            ?? throw new InvalidOperationException("缺少 PostgreSQL Core 模型快照。");
        return snapshot.Model;
    }
}
