using Microsoft.Data.SqlClient;

namespace CP6.Crm.SourceFence.Tests;

// 保留检查用例共用的夹具合同。旧建库入口在访问任何数据库前明确拒绝。
internal abstract class SqlFixture : IAsyncDisposable
{
    internal static readonly string[] Tables =
    [
        "Crm_Account", "Crm_Activity", "Crm_Collaborator", "Crm_Contact", "Crm_ErpLink",
        "Crm_IntakeConfig", "Crm_IntakeMember", "Crm_Lead", "Crm_MediaAsset", "Crm_MergeRecord",
        "Crm_Opportunity", "Crm_PageRevision", "Crm_PageTranslation", "Crm_PublicForm",
        "Crm_PublicRoute", "Crm_PublicSubmission", "Crm_Site", "Crm_SitePage", "Crm_SourceTouch", "Crm_StageHistory"
    ];
    internal abstract string Name { get; }
    internal abstract string ConnectionString { get; }
    internal abstract SourceFenceOptions Options { get; }
    internal SourceFence Fence => new(Options);

    internal static Task<SqlFixture> CreateAsync(bool inspection = false, LocalSqlContainerBinding? localContainer = null)
        => throw new NotSupportedException("CrmFoundation 所属的 SQL Server 迁移已停用，不能再创建旧库演练夹具。");

    internal async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    internal async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenAsync();
        using var command = new SqlCommand(sql, connection) { CommandTimeout = 30 };
        await command.ExecuteNonQueryAsync();
    }

    internal async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = await OpenAsync();
        using var command = new SqlCommand(sql, connection) { CommandTimeout = 30 };
        return (T)(await command.ExecuteScalarAsync())!;
    }

    internal const string InsertAccount = "INSERT dbo.Crm_Account (Id,Name,NormalizedName,CreateDate,TenantId,IsDeleted) VALUES (NEWID(),N'fixture',N'FIXTURE',SYSUTCDATETIME(),NEWID(),0);";

    public abstract ValueTask DisposeAsync();
}
