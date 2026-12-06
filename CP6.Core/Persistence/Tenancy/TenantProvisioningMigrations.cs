using System.Security.Cryptography;
using System.Text;
using CP6.Core.Services.CrmIdentity;
using CP6.Core.Services.ErpIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Core.Persistence.Tenancy;

internal sealed class TenantProvisioningMigrations
{
    internal const string ProductVersion = "10.0.15";
    internal const string LegacyProductVersion = "8.0.30";

    internal static IReadOnlyList<ReviewedMigration> ErpManifest { get; } = Array.AsReadOnly(new ReviewedMigration[]
    {
        new("20261002151345_PostgreSqlErpIntegrationBaselineV1", "F31A21400598DEEB179C97D1302EE94A66584F10E0EA95FFC8427EE9249FAD6F"),
        new("20261118154500_BusinessPartnerResultReadV1", "8E5C3891B5DE1FCE2B59E170A0C1DFE96596260668F099790C2208598465EAC5"),
        new("20261120081000_CommercialProtectionV1", "8C327B8D33527D0D26A2BE26E086A1894AA7588B012AB5AE9090326F063A2E31")
    });

    internal static IReadOnlyList<ReviewedMigration> IdentityManifest { get; } = Array.AsReadOnly(new ReviewedMigration[]
    {
        new("20261002151342_PostgreSqlIdentityPriorityBaselineV1", "BF041E5DEED86E5ACDC4A8E9603A527B51145C19450EBA21CD421ED653231F4D")
    });

    internal static string ErpManifestSha256 { get; } =
        Digest(string.Join('\n', ErpManifest.Select(entry => entry.Id + " " + entry.Sha256)));

    internal string ErpBaseline { get; }
    internal string ErpExtensions { get; }
    internal string IdentityBaseline { get; }
    internal string Hash { get; }

    internal TenantProvisioningMigrations(NpgsqlConnection connection)
    {
        var database = new DatabaseOptions(DatabaseProvider.PostgreSql);
        var erp = DatabaseMigrationProfile.For(database, DatabaseContextKind.ErpIntegration);
        var identity = DatabaseMigrationProfile.For(database, DatabaseContextKind.IdentityPriority);
        // 生成脚本无需开连接。基线的配置要求 public，控制连接仍单独校验 pg_catalog。
        var generation = new NpgsqlConnectionStringBuilder(connection.ConnectionString) { SearchPath = "public" }.ConnectionString;
        using var erpContext = new ErpIntegrationContext(DatabaseContextOptions.Configure(
            new DbContextOptionsBuilder<ErpIntegrationContext>(), database, generation,
            erp.MigrationsAssembly, erp.HistoryTable, erp.HistorySchema).Options);
        using var identityContext = new IdentityMessagingContext(DatabaseContextOptions.Configure(
            new DbContextOptionsBuilder<IdentityMessagingContext>(), database, generation,
            identity.MigrationsAssembly, identity.HistoryTable, identity.HistorySchema).Options);
        var erpSql = Scripts(erpContext, ErpManifest);
        ErpBaseline = erpSql[0];
        ErpExtensions = string.Concat(erpSql.Skip(1));
        IdentityBaseline = Scripts(identityContext, IdentityManifest)[0];
        Hash = Digest(ErpBaseline + ErpExtensions + "\n--identity--\n" + IdentityBaseline);
    }

    // 旧记录保留原摘要。EF 8 在 Windows 和 LF 下写入的两种实际脚本摘要只用于识别既有开通。
    internal static bool IsLegacyHash(string hash) => hash is
        "674564E031E60FF319BF9861FCD332473C549AABB2E352ACE14A0EB0C810AC6D" or
        "834461E493A31AE693B5ACED2264B4EE945F940E5CCBD520BBEBA2EDEF9E9F03";

    private static string[] Scripts(DbContext context, IReadOnlyList<ReviewedMigration> manifest)
    {
        var migrator = context.GetService<IMigrator>();
        return VerifyScripts(context.Database.GetMigrations(), manifest,
            (from, to) => migrator.GenerateScript(from, to, MigrationsSqlGenerationOptions.NoTransactions));
    }

    internal static string[] VerifyScripts(IEnumerable<string> available, IReadOnlyList<ReviewedMigration> manifest,
        Func<string, string, string> generate)
    {
        if (!available.SequenceEqual(manifest.Select(entry => entry.Id), StringComparer.Ordinal))
            throw new TenantProvisioningException("migration-version-rejected");

        var scripts = new string[manifest.Count];
        var from = Migration.InitialDatabase;
        for (var index = 0; index < manifest.Count; index++)
        {
            var entry = manifest[index];
            // 执行与摘要使用同一份 SQL，避免字符串字面量混入未经校验的行尾差异。
            var script = generate(from, entry.Id).Replace("\r\n", "\n", StringComparison.Ordinal);
            if (!string.Equals(Digest(script), entry.Sha256, StringComparison.Ordinal))
                throw new TenantProvisioningException("migration-version-rejected");
            scripts[index] = script;
            from = entry.Id;
        }
        return scripts;
    }

    private static string Digest(string sql) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));

    internal sealed record ReviewedMigration(string Id, string Sha256);
}
