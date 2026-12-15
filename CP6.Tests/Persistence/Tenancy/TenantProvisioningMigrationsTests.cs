using CP6.Core.Persistence.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using System.Security.Cryptography;
using System.Text;

namespace CP6.Tests.Persistence.Tenancy;

public sealed class TenantProvisioningMigrationsTests
{
    private const string OfflineConnection = "Host=127.0.0.1;Port=55440;Database=unused;Username=unused;Search Path=public";

    [Fact]
    public void Erp_postgresql_migrations_match_the_reviewed_manifest_in_order()
    {
        using var connection = new NpgsqlConnection(OfflineConnection);
        using var context = ErpTenantPostgresFixture.Context(connection);
        Assert.Equal(TenantProvisioningMigrations.ErpManifest.Select(entry => entry.Id), context.Database.GetMigrations());
    }

    [Fact]
    public void Identity_postgresql_migrations_match_the_reviewed_manifest_in_order()
    {
        using var connection = new NpgsqlConnection(OfflineConnection);
        using var context = IdentityTenantPostgresFixture.Context(connection);
        Assert.Equal(TenantProvisioningMigrations.IdentityManifest.Select(entry => entry.Id), context.Database.GetMigrations());
    }

    [Fact]
    public void Verification_returns_the_exact_normalized_script_that_was_hashed()
    {
        const string id = "TestMigration";
        const string reviewed = "SELECT '第一行\n第二行';\n";
        var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reviewed)));
        var generated = reviewed.Replace("\n", "\r\n", StringComparison.Ordinal);
        var scripts = TenantProvisioningMigrations.VerifyScripts([id], [new(id, checksum)], (_, _) => generated);
        Assert.Equal(reviewed, Assert.Single(scripts));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("reversed")]
    public void Invalid_manifest_order_or_membership_is_rejected_before_generation(string mutation)
    {
        var manifest = TenantProvisioningMigrations.ErpManifest;
        var ids = manifest.Select(entry => entry.Id).ToArray();
        var changed = mutation switch
        {
            "missing" => manifest.SkipLast(1).ToArray(),
            "extra" => manifest.Append(manifest[^1] with { Id = "20990101000000_Unreviewed" }).ToArray(),
            "reversed" => manifest.Reverse().ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(mutation))
        };
        var error = Assert.Throws<TenantProvisioningException>(() =>
            TenantProvisioningMigrations.VerifyScripts(ids, changed, (_, _) =>
                throw new InvalidOperationException("版本校验前不得生成脚本。")));
        Assert.Equal("migration-version-rejected", error.Code);
    }

    [Fact]
    public void Verification_rejects_a_one_digit_change_in_a_reviewed_script_digest()
    {
        using var connection = new NpgsqlConnection(OfflineConnection);
        using var context = ErpTenantPostgresFixture.Context(connection);
        var migrator = context.GetService<IMigrator>();
        var changed = TenantProvisioningMigrations.ErpManifest.ToArray();
        var entry = changed[^1];
        changed[^1] = entry with { Sha256 = (entry.Sha256[0] == '0' ? '1' : '0') + entry.Sha256[1..] };
        var error = Assert.Throws<TenantProvisioningException>(() =>
            TenantProvisioningMigrations.VerifyScripts(context.Database.GetMigrations(), changed,
                (from, to) => migrator.GenerateScript(from, to, MigrationsSqlGenerationOptions.NoTransactions)));
        Assert.Equal("migration-version-rejected", error.Code);
    }

    [Fact]
    public void Reviewed_identifier_with_changed_script_is_rejected_in_both_contexts()
    {
        foreach (var manifest in new[] { TenantProvisioningMigrations.ErpManifest, TenantProvisioningMigrations.IdentityManifest })
        {
            var ids = manifest.Select(entry => entry.Id).ToArray();
            var error = Assert.Throws<TenantProvisioningException>(() =>
                TenantProvisioningMigrations.VerifyScripts(ids, manifest, (_, _) => "SELECT 1;"));
            Assert.Equal("migration-version-rejected", error.Code);
        }
    }
}
