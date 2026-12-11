using System.Globalization;

namespace CP6.Tests;

internal static class OwnedTestTimeout
{
    internal const string HttpSeconds = "CP6_TEST_HTTP_TIMEOUT_SECONDS";
    internal const string ProcessSeconds = "CP6_TEST_PROCESS_TIMEOUT_SECONDS";
    internal const string DatabaseWaitSeconds = "CP6_TEST_DATABASE_WAIT_SECONDS";

    internal static TimeSpan Get(string variable, int defaultSeconds) =>
        Parse(Environment.GetEnvironmentVariable(variable), variable, defaultSeconds);

    internal static TimeSpan Parse(string? value, string variable, int defaultSeconds)
    {
        if (value is null)
            return TimeSpan.FromSeconds(defaultSeconds);
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            seconds is <= 0 or > 86400)
            throw new InvalidOperationException($"{variable} 必须是 1 至 86400 的整数秒。");
        return TimeSpan.FromSeconds(seconds);
    }

    internal static async Task WaitForDatabaseAsync(Func<CancellationToken, Task<bool>> condition,
        string description, Task? pending = null)
    {
        var timeout = Get(DatabaseWaitSeconds, 8);
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            while (!await condition(deadline.Token))
            {
                if (pending?.IsCompleted == true)
                {
                    await pending;
                    throw new InvalidOperationException($"请求在观察到{description}前已完成。");
                }
                await Task.Delay(25, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException($"在 {timeout.TotalSeconds} 秒内未观察到{description}。");
        }
    }
}
