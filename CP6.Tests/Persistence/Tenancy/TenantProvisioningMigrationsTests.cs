using CP6.Core.Persistence.Tenancy;
using System.Security.Cryptography;
using System.Text;

namespace CP6.Tests.Persistence.Tenancy;

public sealed class TenantProvisioningMigrationsTests
{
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

    [Fact]
    public void Unreviewed_fourth_migration_and_reordered_migrations_are_rejected_before_generation()
    {
        var manifest = TenantProvisioningMigrations.ErpManifest;
        var ids = manifest.Select(entry => entry.Id).ToArray();
        Assert.Equal(3, ids.Length);
        foreach (var available in new[]
        {
            ids.Append("20261206000000_UnreviewedFourth").ToArray(),
            new[] { ids[0], ids[2], ids[1] }
        })
        {
            var error = Assert.Throws<TenantProvisioningException>(() =>
                TenantProvisioningMigrations.VerifyScripts(available, manifest, (_, _) =>
                    throw new InvalidOperationException("版本校验前不得生成脚本。")));
            Assert.Equal("migration-version-rejected", error.Code);
        }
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
