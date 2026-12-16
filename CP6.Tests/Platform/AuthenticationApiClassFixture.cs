using CP6.Core.Services.Common;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Platform;

// xUnit 在同一串行集合内为每个测试类单独创建。只接受集合默认库和默认 API 配置，
// 需要切库、覆盖环境、注入故障或观察进程生命周期的用例仍直接调用 Start。
public sealed class AuthenticationApiClassFixture(TenantManagementPostgresFixture server) : IAsyncLifetime
{
    private readonly Lazy<Task<(AuthenticationApiProcess Host, OwnedChildPool Pool)>> _instance =
        new(() => StartAsync(server));

    public Task InitializeAsync() => Task.CompletedTask;

    private static async Task<(AuthenticationApiProcess, OwnedChildPool)> StartAsync(TenantManagementPostgresFixture server)
    {
        await using var db = server.Context(new TenantContext());
        var pool = new OwnedChildPool(db.Database.GetConnectionString()!);
        return (await AuthenticationApiProcess.Start(pool.ConnectionString), pool);
    }

    internal async Task<AuthenticationApiClient> OpenClientAsync() => (await _instance.Value).Host.NewClient();

    internal async Task<int[]> BackendIdsAsync() => await (await _instance.Value).Pool.BackendIdsAsync();

    public async Task DisposeAsync()
    {
        if (!_instance.IsValueCreated || _instance.Value.IsFaulted || _instance.Value.IsCanceled) return;
        var (host, pool) = await _instance.Value;
        await host.DisposeAsync();
        await pool.WaitForDrainAsync();
    }
}
