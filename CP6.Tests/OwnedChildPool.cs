using Npgsql;

namespace CP6.Tests;

// 只有短命子进程使用池化副本。保留原连接供夹具独立观察，绝不清空其他实例的池。
internal sealed class OwnedChildPool
{
    internal const int Capacity = 4;
    private readonly string _observer;
    private readonly string _application = "cp6-child-" + Guid.NewGuid().ToString("N");

    internal OwnedChildPool(string connection)
    {
        var settings = new NpgsqlConnectionStringBuilder(connection);
        if (settings.Pooling || settings.SearchPath != "public" || settings.Host != "127.0.0.1")
            throw new ArgumentException("子进程需要本机隔离库的非池化 public 连接。", nameof(connection));

        _observer = connection;
        settings.ApplicationName = _application;
        settings.Pooling = true;
        settings.MinPoolSize = 0;
        settings.MaxPoolSize = Capacity;
        settings.Multiplexing = false;
        settings.NoResetOnClose = false;
        ConnectionString = settings.ConnectionString;
    }

    internal string ConnectionString { get; }

    internal async Task<int[]> BackendIdsAsync(CancellationToken ct = default)
    {
        await using var observer = new NpgsqlConnection(_observer);
        await observer.OpenAsync(ct);
        await using var check = new NpgsqlCommand(
            "SELECT ARRAY(SELECT pid FROM pg_stat_activity WHERE application_name = @name)", observer);
        check.Parameters.AddWithValue("name", _application);
        return (int[])(await check.ExecuteScalarAsync(ct))!;
    }

    // Npgsql 的池属于子进程。等它退出后，从独立后端确认物理连接已释放，再允许夹具停库。
    internal Task WaitForDrainAsync() => OwnedTestTimeout.WaitForDatabaseAsync(
        async ct => (await BackendIdsAsync(ct)).Length == 0, "测试子进程连接池清空");
}
