namespace CP6.Tests;

public sealed class PostgresFixturePlatformTests
{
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
