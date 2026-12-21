using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class KitPlanningMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task KitPlan_forward_preserves_originals_and_only_direct_business_grantees()
    {
        const string target = "20261220231000_KitPlanningV1";
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var installed = server.Context(tenant);
        var prior = installed.Database.GetMigrations().TakeWhile(m => m != target).Last();
        var database = await server.CreateIsolatedDatabaseAsync(prior);
        await using var db = server.ContextForDatabase(database, tenant);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var writer = "kit_writer_" + suffix;
        var master = "kit_master_" + suffix;
        var member = "kit_member_" + suffix;
        async Task Execute(string sql)
        {
            await using var query = new NpgsqlCommand(sql, connection);
            await query.ExecuteNonQueryAsync();
        }
        Task<string[]> Originals() => db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_main_owner_v1.operations o ORDER BY o.operation_id
            """).ToArrayAsync();
        await Execute($"""
            CREATE ROLE {writer} NOLOGIN; CREATE ROLE {master} NOLOGIN; CREATE ROLE {member} LOGIN;
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1,cp6_stock_posting_v1 TO {writer},{master};
            GRANT SELECT ON public."T_KitMaster" TO {writer},{master};
            GRANT SELECT ON public."T_KitOrder",cp6_stock_posting_v1.source_cuts TO {writer};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {writer};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT,UPDATE ON TABLES TO {member};
            INSERT INTO cp6_main_owner_v1.operations(tenant_id,owner,operation_id,actor_id,contract,state,result_bytes,object_ids,audit_json)
              SELECT gen_random_uuid(),'ISOLATED',gen_random_uuid(),gen_random_uuid(),'ORIGINAL','CLOSED',
                convert_to(n::text,'UTF8'),ARRAY[]::uuid[],jsonb_build_object() FROM generate_series(1,2) n;
            """);
        var before = await Originals();
        Assert.True(before.Length >= 2);
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(before, await Originals());
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            WITH acl AS (
                SELECT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_kit_plan_v1'::regnamespace
                UNION ALL SELECT a.grantee FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.nspname='cp6_kit_plan_v1')
            SELECT count(*)::int AS "Value" FROM acl WHERE grantee=0 OR grantee IN
                (SELECT oid FROM pg_roles WHERE rolname={master} OR rolname={member})
            """).SingleAsync());
        await Execute($"SET ROLE {member}");
        await Execute("""
            INSERT INTO cp6_kit_plan_v1.versions(tenant_id,environment_id,object_id,revision,operation_id,creator_id,kind,sku,state,body,digest)
              VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),1,gen_random_uuid(),gen_random_uuid(),
                  'DEFINITION','TEST','DRAFT','test',encode(sha256('test'::bytea),'hex'));
            SELECT FROM cp6_kit_plan_v1.versions;
            """);
        await Execute($"RESET ROLE; REVOKE {writer} FROM {member}; SET ROLE {member}");
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() =>
            Execute("SELECT FROM cp6_kit_plan_v1.versions"))).SqlState);
        await Execute("RESET ROLE");
    }
}
