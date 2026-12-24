using System.Diagnostics;
using System.Globalization;

namespace CP6.Tests;

internal static class PostgresFixtureStop
{
    // 大量测试库的停库检查点可能耗时较长，pg_ctl 和夹具必须使用同一等待上限。
    internal const int TimeoutSeconds = 180;

    internal static ProcessStartInfo Command(string pgCtl, string data) => new(pgCtl)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        ArgumentList = { "-D", data, "-m", "fast", "-w", "-t", TimeoutSeconds.ToString(CultureInfo.InvariantCulture), "stop" }
    };

    internal static async Task RunAsync(string pgCtl, string data, string root)
    {
        var log = Path.Combine(root, "postgres.log");
        var startFailure = $"PostgreSQL 停库命令未启动，未进入等待（0 秒），请查看 {log}";
        Process? started;
        try
        {
            started = Process.Start(Command(pgCtl, data));
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new InvalidOperationException(startFailure, error);
        }
        using var process = started ?? throw new InvalidOperationException(startFailure);
        var elapsed = await WaitForExitAsync(process, log, TimeoutSeconds);
        await File.AppendAllTextAsync(Path.Combine(root, "pg_ctl.log"), $"\nexit={process.ExitCode}\n");
        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"PostgreSQL 停库失败，pg_ctl 退出码 {process.ExitCode}，已等待 {elapsed.TotalSeconds:F3} 秒（上限 {TimeoutSeconds} 秒），请查看 {log}");
    }

    internal static async Task<TimeSpan> WaitForExitAsync(Process process, string log, int seconds)
    {
        var start = Stopwatch.GetTimestamp();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return Stopwatch.GetElapsedTime(start);
        }
        catch (OperationCanceledException error) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"PostgreSQL 停库超时，已等待 {Stopwatch.GetElapsedTime(start).TotalSeconds:F3} 秒（上限 {seconds} 秒），请查看 {log}", error);
        }
    }
}
