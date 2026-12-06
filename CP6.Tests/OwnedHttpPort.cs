using System.Net.NetworkInformation;

namespace CP6.Tests;

internal static class OwnedHttpPort
{
    internal static string Url(int fallbackPort = 0) => Url(fallbackPort.ToString());

    internal static string Url(string fallbackPort)
    {
        var configured = Environment.GetEnvironmentVariable("CP6_TEST_OWNED_HTTP_PORTS");
        if (string.IsNullOrEmpty(configured))
            return $"http://127.0.0.1:{fallbackPort}";

        var ports = configured.Split('-');
        if (ports.Length != 2 || !int.TryParse(ports[0], out var first) || !int.TryParse(ports[1], out var last)
            || first < 1024 || last > 65535 || first > last)
            throw new InvalidOperationException("隔离 HTTP 端口范围无效。");

        var listening = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Select(endpoint => endpoint.Port).ToHashSet();
        var port = Enumerable.Range(first, last - first + 1).FirstOrDefault(candidate => !listening.Contains(candidate));
        if (port == 0)
            throw new InvalidOperationException("隔离 HTTP 端口范围无空闲端口。");
        return $"http://127.0.0.1:{port}";
    }
}
