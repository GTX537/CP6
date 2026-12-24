namespace CP6.Tests;

public sealed class PostgresFixturePlatformTests
{
    [Fact]
    public void StopWaitsForTheSameLimitInPgCtlAndTheFixture()
    {
        var info = PostgresFixtureStop.Command("pg_ctl", "owned data");
        Assert.Equal(180, PostgresFixtureStop.TimeoutSeconds);
        Assert.Equal(new[] { "-D", "owned data", "-m", "fast", "-w", "-t", "180", "stop" }, info.ArgumentList);
    }

    [Fact]
    public async Task StopWithMissingExecutableReportsNoWaitAndPreservesStartError()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PostgresFixtureStop.RunAsync(Path.Combine(root, "missing-pg_ctl.exe"), Path.Combine(root, "data"), root));

        Assert.IsType<System.ComponentModel.Win32Exception>(error.InnerException);
        Assert.Contains("停库命令未启动", error.Message);
        Assert.Contains("未进入等待（0 秒）", error.Message);
        Assert.Contains(Path.Combine(root, "postgres.log"), error.Message);
    }

    [Fact]
    public async Task StopTimeoutFailsWithDurationAndServerLog()
    {
        // 等待当前测试进程，保证计时器先到期，无需启动或终止任何数据库。
        using var running = System.Diagnostics.Process.GetCurrentProcess();
        var log = Path.Combine("owned data", "postgres.log");
        var error = await Assert.ThrowsAsync<TimeoutException>(() =>
            PostgresFixtureStop.WaitForExitAsync(running, log, 1));
        Assert.IsAssignableFrom<OperationCanceledException>(error.InnerException);
        Assert.Contains("停库超时", error.Message);
        Assert.Contains("上限 1 秒", error.Message);
        Assert.Contains(log, error.Message);
    }

    [Theory]
    [InlineData(true, "initdb", "initdb.exe")]
    [InlineData(false, "initdb", "initdb")]
    [InlineData(true, "pg_dump", "pg_dump.exe")]
    [InlineData(false, "pg_dump", "pg_dump")]
    [InlineData(true, "pg_restore", "pg_restore.exe")]
    [InlineData(false, "pg_restore", "pg_restore")]
    [InlineData(true, "dotnet", "dotnet.exe")]
    [InlineData(false, "dotnet", "dotnet")]
    public void ExecutablePathUsesPlatformExtension(bool isWindows, string name, string expected)
    {
        Assert.Equal(Path.Combine("tools", expected), FixturePlatform.ExecutablePath("tools", name, isWindows));
    }

    [Theory]
    [InlineData(true, "/tmp/cp6-private", "")]
    [InlineData(false, "/tmp/cp6-private", "\nunix_socket_directories = '\"/tmp/cp6-private\"'\n")]
    [InlineData(false, "/tmp/user's \"pg\", root", "\nunix_socket_directories = '\"/tmp/user''s \"\"pg\"\", root\"'\n")]
    public void PostgreSqlSocketSettingUsesOnlyThePrivateRoot(bool isWindows, string root, string expected)
    {
        Assert.Equal(expected, FixturePlatform.PostgreSqlSocketSetting(root, isWindows));
    }
}
