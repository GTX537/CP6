using CP6.DatabaseCompatibility.Testing;
using Xunit;

namespace CP6.Tests.Infra;

/// <summary>显式选择 WMS 或指定其专用库后必须执行，配置缺失由夹具报错。</summary>
public sealed class WmsProductionFactAttribute : FactAttribute
{
    public const string ProviderVariable = "CP6_WMS_TEST_PROVIDER";
    public const string ConnectionVariable = "CP6_WMS_TEST_CONNECTION";
    public const string OwnerVariable = "CP6_TEST_DATABASE_OWNER";

    public WmsProductionFactAttribute()
    {
        if (!UsesTaskOwnedInputs)
            Skip = "未配置 WMS PostgreSQL 隔离测试库。";
    }

    internal static bool UsesTaskOwnedInputs =>
        Environment.GetEnvironmentVariable(ProviderVariable) is not null
        || Environment.GetEnvironmentVariable(ConnectionVariable) is not null
        || OwnedTestDatabase.IsRequestedForRole(DatabaseFixtureRole.CoreWms);
}
