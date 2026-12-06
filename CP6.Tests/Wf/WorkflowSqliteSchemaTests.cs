using CP6.Core.EFDbContext;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CP6.Tests;

public sealed class WorkflowSqliteSchemaTests
{
    [Fact]
    public void Creates_complete_schema_from_current_CP6Context_model()
    {
        using var connection = WorkflowSqliteSchema.Open(CreateContext);
        using var context = CreateContext(connection);
        var model = context.GetService<IDesignTimeModel>().Model;
        var expectedTables = model.GetRelationalModel().Tables
            .Where(table => !table.IsExcludedFromMigrations)
            .Select(table => table.Name)
            .Order(StringComparer.Ordinal);

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_schema WHERE type = 'table' AND name NOT GLOB 'sqlite_*'";
        using var reader = command.ExecuteReader();
        var actualTables = new List<string>();
        while (reader.Read())
        {
            actualTables.Add(reader.GetString(0));
        }

        Assert.Equal(expectedTables, actualTables.Order(StringComparer.Ordinal));
    }

    private static CP6Context CreateContext(SqliteConnection connection)
        => new(new DbContextOptionsBuilder<CP6Context>().UseSqlite(connection).Options);
}
