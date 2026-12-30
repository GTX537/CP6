using CP6.Core.Persistence;
using CP6.WebApi.Configuration;
using Microsoft.Extensions.Configuration;

namespace CP6.Tests.Persistence;

public sealed class DatabaseInitializationModeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SqlServerIsRetiredForApplicationAndOneShotInitialization(bool initializeOnly)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            DatabaseRuntimeSupport.EnsureSupported(Options("SqlServer"), initializeOnly));
        Assert.Contains("SqlServer 已停用", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PostgreSqlSupportsApplicationAndOneShotInitialization(bool initializeOnly)
        => DatabaseRuntimeSupport.EnsureSupported(Options("PostgreSql"), initializeOnly);

    [Fact]
    public void NullProviderCannotBypassValidationInInitializationMode()
        => Assert.Throws<ArgumentNullException>(() =>
            DatabaseRuntimeSupport.EnsureSupported(null!, databaseInitializationOnly: true));

    private static DatabaseOptions Options(string provider) => DatabaseOptions.FromConfiguration(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["Database:Provider"] = provider
        }).Build());
}
