using CP6.Core.Services.Common;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Oa;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class AssetActivationMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP1152_forward_preserves_originals_and_direct_role_acl()
    {
        const string target = "20261220021000_AssetActivationV1";
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var installed = server.Context(tenant);
        var previous = installed.Database.GetMigrations().TakeWhile(id => id != target).Last();
        var database = await server.CreateIsolatedDatabaseAsync(previous);
        await using var db = server.ContextForDatabase(database, tenant);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var suffix = Guid.NewGuid().ToString("N");
        var writers = "asset_writers_" + suffix;
        var reader = "asset_reader_" + suffix;
        var member = "asset_member_" + suffix;
        await Execute($"""
            CREATE ROLE {writers}; CREATE ROLE {reader}; CREATE ROLE {member} LOGIN;
            GRANT {writers} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1 TO {writers},{reader};
            GRANT SELECT ON public."Fin_AssetCategory",public."Fin_AssetCard" TO {writers},{reader};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {writers};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT,UPDATE ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            INSERT INTO cp6_main_owner_v1.operations
              (tenant_id,owner,operation_id,actor_id,contract,state,result_bytes,object_ids,audit_json)
            VALUES (gen_random_uuid(),'SIMULATED',gen_random_uuid(),gen_random_uuid(),'SIMULATED','CLOSED',
                convert_to(jsonb_build_object('simulated',true)::text,'UTF8'),ARRAY[gen_random_uuid()],jsonb_build_object());
            """);
        var snapshot = await Digest();
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(snapshot, await Digest());
        await using var check = new NpgsqlCommand($"""
            SELECT has_table_privilege('{member}','cp6_fin_asset_v1.revisions','INSERT')
              AND has_table_privilege('{member}','cp6_asset_approval_application_v1.receipts','SELECT')
              AND NOT has_table_privilege('{reader}','cp6_asset_approval_application_v1.receipts','SELECT')
              AND NOT has_table_privilege('{member}','cp6_fin_asset_v1.source_heads','INSERT')
              AND NOT EXISTS (
                SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE (n.nspname='cp6_fin_asset_v1' OR n.nspname LIKE 'cp6_asset_approval%')
                    AND a.grantee IN (0,'{member}'::regrole::oid))
              AND NOT EXISTS (
                SELECT FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
                CROSS JOIN LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
                WHERE (n.nspname='cp6_fin_asset_v1' OR n.nspname LIKE 'cp6_asset_approval%')
                    AND a.grantee IN (0,'{member}'::regrole::oid))
            """, connection);
        Assert.Equal(true, await check.ExecuteScalarAsync());
        await Execute($"REVOKE {writers} FROM {member}");
        await using var loss = new NpgsqlCommand($"""
            SELECT has_table_privilege('{member}','cp6_fin_asset_v1.revisions','SELECT') OR
              has_function_privilege('{member}','cp6_fin_asset_v1.pin_writer(uuid,uuid)','EXECUTE')
            """, connection);
        Assert.Equal(false, await loss.ExecuteScalarAsync());

        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        async Task<string> Digest()
        {
            await using var command = new NpgsqlCommand("""
                SELECT encode(sha256(convert_to(jsonb_agg(to_jsonb(r) ORDER BY operation_id)::text,'UTF8')),'hex')
                FROM cp6_main_owner_v1.operations r
                """, connection);
            return (string)(await command.ExecuteScalarAsync())!;
        }
    }

    [Theory]
    [InlineData("CATEGORY_RELEASE")]
    [InlineData("ACTIVATE")]
    public void WP1152_exact_subject_profile(string kind)
    {
        var profile = ApprovalBusinessProfileV2.ForAssetSubmission(kind);
        var subject = new ApprovalSubjectV2("Finance Asset", "FinAsset", kind, Guid.NewGuid().ToString("D"),
            "1", new("sha256", "CANONICAL-JSON-1", new('a', 64)));
        Assert.True(profile.Accepts(subject));
        Assert.False(profile.Accepts(subject with { BusinessOwner = "Finance GL" }));
        Assert.False(profile.Accepts(subject with { SubjectKind = "DEPREC_POST" }));
        Assert.Equal(subject.SubjectId, profile.ApplicationUnit(subject));
    }

    [Theory]
    [InlineData("0", "0.00000000")]
    [InlineData("0.5", "50000000000000000000.00000000")]
    public void WP1152_money_uses_full_precision_and_preserves_explicit_zero(string rate, string expected)
    {
        var policy = new AssetApprovalPolicyV1(1, 8, "HALF_UP", new(2026,1,1), new(2027,1,1),
            Guid.NewGuid(), "CNY", null, null, DateTimeOffset.UtcNow.AddDays(1));
        var values = AssetControlOwnerV1.Amounts(new() { OriginalValue = "99999999999999999999.99999999" },
            new(503, [], SalvageRate: rate), policy);
        Assert.Equal(expected, values.Residual);
        Assert.Equal(99999999999999999999.99999999m, decimal.Parse(values.Net, System.Globalization.CultureInfo.InvariantCulture)
            + decimal.Parse(values.Accumulated, System.Globalization.CultureInfo.InvariantCulture));
    }
}
