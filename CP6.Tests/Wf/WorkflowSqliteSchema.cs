using CP6.Core.EFDbContext;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Tests;

internal static class WorkflowSqliteSchema
{
    internal static SqliteConnection Open(Func<SqliteConnection, CP6Context> createContext, params string[] rowVersionTables)
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        try
        {
            connection.Open();
            using var context = createContext(connection);
            var model = context.GetService<IDesignTimeModel>().Model;
            var operations = context.GetService<IMigrationsModelDiffer>().GetDifferences(null, model.GetRelationalModel());

            foreach (var table in operations.OfType<CreateTableOperation>())
            {
                foreach (var column in table.Columns)
                {
                    if (string.Equals(column.ColumnType, "nvarchar(max)", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(column.ColumnType, "varchar(max)", StringComparison.OrdinalIgnoreCase))
                    {
                        column.ColumnType = "TEXT";
                    }

                    // 对夹具内的标识键保留区分大小写的二进制比较。
                    if (string.Equals(column.Collation, "Latin1_General_100_BIN2", StringComparison.OrdinalIgnoreCase))
                    {
                        column.Collation = "BINARY";
                    }
                }
            }

            foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate(operations, model))
            {
                Execute(connection, command.CommandText);
            }

            var sql = context.GetService<ISqlGenerationHelper>();
            foreach (var tableName in rowVersionTables)
            {
                var table = sql.DelimitIdentifier(tableName);
                var trigger = sql.DelimitIdentifier($"trg_{tableName}_RowVersion");
                Execute(connection, $"""
                    CREATE TRIGGER {trigger} AFTER UPDATE ON {table}
                    BEGIN
                        UPDATE {table} SET "RowVersion" = randomblob(8) WHERE "Id" = NEW."Id";
                    END;
                    """);
            }

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        try
        {
            command.ExecuteNonQuery();
        }
        catch (SqliteException error)
        {
            throw new InvalidOperationException($"SQLite 测试建库失败：{error.Message}{Environment.NewLine}{sql}", error);
        }
    }
}
