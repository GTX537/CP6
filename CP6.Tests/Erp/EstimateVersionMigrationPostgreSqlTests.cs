using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class EstimateVersionMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task EstimateVersion_WP0409_forward_preserves_originals_and_only_direct_business_roles()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261213140000_OaConnectorFailureRecoveryV1");
        var tenant = Guid.NewGuid();
        var id = Guid.NewGuid();
        var run = Guid.NewGuid();
        var prefix = "estversion_" + Guid.NewGuid().ToString("N")[..12];
        var group = prefix + "_group";
        var member = prefix + "_member";
        var reader = prefix + "_reader";
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var pg = await server.LocalCluster.OpenOwnerAsync(database);
        await Execute($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {reader};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_estimate_price_v2,cp6_main_owner_v1 TO {group},{reader};
            GRANT SELECT,INSERT ON cp6_estimate_price_v2.calculation_runs TO {group},{reader};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {group};
            GRANT USAGE ON SCHEMA public TO {group};
            GRANT SELECT ON public."T_ProductMaster" TO {group};
            ALTER DEFAULT PRIVILEGES GRANT ALL ON TABLES TO {member};
            INSERT INTO cp6_estimate_price_v2.estimate_drafts(tenant_id,estimate_id,revision,creator,body)
            VALUES ('{tenant}','{id}',1,'{Guid.NewGuid()}',convert_to('SIMULATED-DRAFT','UTF8'));
            INSERT INTO cp6_estimate_price_v2.calculation_runs
              (tenant_id,estimate_id,run_id,run_no,draft_revision,input_digest,formula_digest,result_digest,body_digest,body)
            VALUES ('{tenant}','{id}','{run}',1,1,repeat('a',64),repeat('b',64),repeat('c',64),repeat('d',64),
              convert_to('SIMULATED-RUN','UTF8'))
            """);
        const string originals = """
            SELECT ARRAY[(SELECT encode(sha256(body),'hex') FROM cp6_estimate_price_v2.estimate_drafts),
                          (SELECT encode(sha256(body),'hex') FROM cp6_estimate_price_v2.calculation_runs)]
            """;
        var before = await Scalar<string[]>(originals);
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Scalar<string[]>(originals));
        string[] tables = ["seal_plans","versions","controls","version_outbox","version_bindings","usages","usage_corrections","product_references"];
        foreach (var table in tables)
        {
            var full = "cp6_estimate_price_v2." + table;
            Assert.True(await Scalar<bool>($"SELECT to_regclass('{full}') IS NOT NULL"), full);
            Assert.True(await Scalar<bool>($"""
                SELECT NOT EXISTS (SELECT FROM pg_catalog.pg_class c
                  CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
                  WHERE c.oid='{full}'::regclass AND a.grantee IN (0,'{member}'::regrole))
                AND NOT has_table_privilege('{reader}','{full}','SELECT')
                AND has_table_privilege('{member}','{full}','SELECT')
                AND has_table_privilege('{member}','{full}','INSERT')
                AND NOT has_table_privilege('{member}','{full}','UPDATE,DELETE,TRUNCATE')
                """), full);
        }
        await Execute($"SET ROLE {member}");
        await Execute($"""
            INSERT INTO cp6_estimate_price_v2.seal_plans (tenant_id,estimate_id,plan_id,run_id,actor_id,digest,body)
              VALUES ('{tenant}','{id}','{Guid.NewGuid()}','{run}','{Guid.NewGuid()}',repeat('e',64),'abc')
            """);
        Assert.Equal(1L, await Scalar<long>("SELECT count(*) FROM cp6_estimate_price_v2.seal_plans"));
        await Execute($"RESET ROLE; REVOKE {group} FROM {member}");
        foreach (var table in tables)
            Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_estimate_price_v2.{table}','SELECT,INSERT')"));
        Assert.Equal(before, await Scalar<string[]>(originals));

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
