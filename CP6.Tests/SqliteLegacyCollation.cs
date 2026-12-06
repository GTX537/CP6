using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests;

internal sealed class SqliteLegacyCollation : DbConnectionInterceptor
{
    internal static readonly SqliteLegacyCollation Instance = new();

    internal static void Register(SqliteConnection connection)
        => connection.CreateCollation("Latin1_General_100_BIN2", string.CompareOrdinal);

    public override DbConnection ConnectionCreated(ConnectionCreatedEventData eventData, DbConnection result)
    {
        Register((SqliteConnection)result);
        return result;
    }
}
