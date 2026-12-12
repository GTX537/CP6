using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class EstimateCalc2MigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task EstimateCalc2_WP0408_forward_preserves_draft_and_derives_run_permissions_from_original_roles()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261210134000_PurchaseInspectionOwnerV1");
        var tenant = Guid.NewGuid();
        var original = Guid.NewGuid();
        var creator = Guid.NewGuid();
        var run = Guid.NewGuid();
        var prefix = "estcalc_" + Guid.NewGuid().ToString("N")[..12];
        var group = prefix + "_group";
        var member = prefix + "_member";
        var onlyDraft = prefix + "_draft";
        var noUsage = prefix + "_nou";
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var pg = await server.LocalCluster.OpenOwnerAsync(database);
        await Execute($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {onlyDraft}; CREATE ROLE {noUsage};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_estimate_price_v2 TO {group},{onlyDraft},{noUsage};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {group};
            GRANT SELECT,INSERT ON cp6_estimate_price_v2.estimate_drafts TO {group},{onlyDraft},{noUsage};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {group},{noUsage};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {member};
            INSERT INTO cp6_estimate_price_v2.estimate_drafts(tenant_id,estimate_id,revision,creator,body)
            VALUES ('{tenant}','{original}',1,'{creator}',convert_to('SIMULATED-WP0406-ORIGINAL','UTF8'));
            """);
        const string originalDigest = "SELECT encode(sha256(body),'hex') FROM cp6_estimate_price_v2.estimate_drafts";
        var saved = await Scalar<string>(originalDigest);
        await db.Database.MigrateAsync();
        Assert.Equal(saved, await Scalar<string>(originalDigest));
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS (SELECT FROM pg_catalog.pg_class c
              CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
              WHERE c.oid='cp6_estimate_price_v2.calculation_runs'::regclass AND a.grantee IN (0,'{member}'::regrole))
            AND NOT pg_catalog.has_table_privilege('{onlyDraft}','cp6_estimate_price_v2.calculation_runs','SELECT')
            AND NOT pg_catalog.has_table_privilege('{noUsage}','cp6_estimate_price_v2.calculation_runs','SELECT')
            """));
        await Execute($"SET ROLE {member}");
        await Execute($"""
            INSERT INTO cp6_estimate_price_v2.calculation_runs
              (tenant_id,estimate_id,run_id,run_no,draft_revision,input_digest,formula_digest,result_digest,body_digest,body)
            VALUES ('{tenant}','{original}','{run}',1,1,repeat('a',64),repeat('b',64),repeat('c',64),repeat('d',64),
              convert_to('SIMULATED-ENCRYPTED-RUN','UTF8'))
            """);
        Assert.Equal(run, await Scalar<Guid>("SELECT run_id FROM cp6_estimate_price_v2.calculation_runs"));
        await Execute($"RESET ROLE; REVOKE {group} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_estimate_price_v2.calculation_runs','SELECT')"));
        Assert.Throws<PostgresException>(() =>
        {
            using var delete = new NpgsqlCommand("DELETE FROM cp6_estimate_price_v2.calculation_runs", pg);
            delete.ExecuteNonQuery();
        });
        Assert.Equal(run, await Scalar<Guid>("SELECT run_id FROM cp6_estimate_price_v2.calculation_runs"));
        Assert.Equal(saved, await Scalar<string>(originalDigest));

        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, pg);
            await command.ExecuteNonQueryAsync();
        }

        async Task<T> Scalar<T>(string sql)
        {
            await using var command = new NpgsqlCommand(sql, pg);
            return (T)(await command.ExecuteScalarAsync())!;
        }
    }
}
