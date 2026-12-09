using CP6.Core.Services.Mes;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_forward_keeps_resource_original_and_derives_direct_tenant_acl()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261208143500_StockPurchasePoolQualityV1");
        await using var h = await SeedForDatabase(database);
        var authority = await GrantMachine(h);
        await SeedMachine(h);
        var source = new ResourceSourceOwnerV1(h.Db, authority);
        var original = Assert.Single(await source.ListAsync("MACHINE"));
        await using var owner = await server.LocalCluster.OpenOwnerAsync(database);
        var stem = "wp0801_" + Guid.NewGuid().ToString("N")[..12];
        var writer = stem + "_writer";
        var member = stem + "_member";
        var versionReader = stem + "_version";
        var missingUsage = stem + "_without_schema";
        await Execute($"""
            CREATE ROLE {writer};
            CREATE ROLE {member} LOGIN;
            CREATE ROLE {versionReader};
            CREATE ROLE {missingUsage};
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA cp6_resource_source_v1,cp6_main_owner_v1,cp6_scheduling_v1 TO {writer};
            GRANT USAGE ON SCHEMA cp6_resource_source_v1 TO {versionReader};
            GRANT SELECT ON cp6_resource_source_v1.versions TO {versionReader},{missingUsage};
            GRANT SELECT,INSERT ON cp6_resource_source_v1.versions,cp6_main_owner_v1.operations,cp6_scheduling_v1.commands TO {writer};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);

        await h.Db.Database.MigrateAsync();
        Assert.Equal(original.OriginalJson, (await source.ReadAsync("MACHINE", original.Reference.Id, original.Reference.Version)).OriginalJson);
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS (SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                     WHERE n.oid='cp6_resource_control_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                     WHERE c.relnamespace='cp6_resource_control_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT EXISTS (SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                     WHERE p.pronamespace='cp6_resource_control_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND has_table_privilege('{versionReader}','cp6_resource_control_v1.effect_plans','SELECT')
                AND NOT has_table_privilege('{versionReader}','cp6_resource_control_v1.claims','SELECT')
                AND NOT has_table_privilege('{versionReader}','cp6_resource_control_v1.preflights','SELECT')
                AND NOT has_schema_privilege('{missingUsage}','cp6_resource_control_v1','USAGE')
            """));

        // 仅本隔离夹具模拟受信的登录租户映射，专测资源策略和纯成员继承。
        await Execute($"""
            CREATE SCHEMA cp6_tenancy_v1;
            CREATE FUNCTION cp6_tenancy_v1.current_tenant_id() RETURNS uuid LANGUAGE sql
            SET search_path=pg_catalog AS $mapping$
                SELECT CASE WHEN session_user='{member}' THEN '{h.Tenant:D}'::uuid END
            $mapping$;
            REVOKE ALL ON FUNCTION cp6_tenancy_v1.current_tenant_id() FROM PUBLIC;
            SET SESSION AUTHORIZATION {member};
            """);
        try
        {
            var id = Guid.NewGuid();
            var crossTenant = Guid.NewGuid();
            string Insert(Guid tenant) => $"""
                INSERT INTO cp6_resource_control_v1.preflights
                    (tenant_id,id,actor_id,mode,candidate_digest,subjects_digest,expires_at)
                VALUES ('{tenant:D}','{id:D}','{h.User:D}','RESOURCE_CHANGE',repeat('a',64),repeat('b',64),now())
                """;
            await Execute(Insert(h.Tenant));
            Assert.Equal(1L, await Scalar<long>("SELECT count(*) FROM cp6_resource_control_v1.preflights"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
                (await Assert.ThrowsAsync<PostgresException>(() => Execute(Insert(crossTenant)))).SqlState);
        }
        finally
        {
            await Execute("RESET SESSION AUTHORIZATION");
        }
        await Execute($"REVOKE {writer} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_resource_control_v1.preflights','SELECT')"));

        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, owner);
            await command.ExecuteNonQueryAsync();
        }
        async Task<T> Scalar<T>(string sql)
        {
            await using var command = new NpgsqlCommand(sql, owner);
            return (T)(await command.ExecuteScalarAsync())!;
        }
    }
}
