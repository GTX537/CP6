namespace CP6.Tests;

internal static class FixturePlatform
{
    internal static string ExecutablePath(string directory, string name, bool isWindows) =>
        Path.Combine(directory, isWindows ? name + ".exe" : name);

    internal static string PostgreSqlSocketSetting(string root, bool isWindows)
    {
        if (isWindows)
            return "";

        // 先转义目录列表，再转义 postgresql.conf 的字符串值。
        var directory = "\"" + root.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        var value = directory.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("'", "''", StringComparison.Ordinal);
        return $"\nunix_socket_directories = '{value}'\n";
    }
}
