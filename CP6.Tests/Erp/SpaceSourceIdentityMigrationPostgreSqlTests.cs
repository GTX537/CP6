using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_forward_migration_preserves_native_rows_and_only_direct_original_roles()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261213140000_OaConnectorFailureRecoveryV1");
        await using var h = await SeedForDatabase(database);
        var setup = await LocationDraftSetup(h);
        await TargetSources(h, setup.Warehouse);
        Task<string[]> Snapshot() => h.Db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_main_owner_v1.operations r WHERE tenant_id={h.Tenant}
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(s)::text,'UTF8')),'hex')
            FROM public."Space_Site" s WHERE "TenantId"={h.Tenant}
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(f)::text,'UTF8')),'hex')
            FROM public."Space_Floor" f WHERE "TenantId"={h.Tenant}
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(l)::text,'UTF8')),'hex')
            FROM public."Space_Location" l WHERE "TenantId"={h.Tenant}
            """).Order().ToArrayAsync();
        var before = await Snapshot();
        Assert.True(before.Length >= 4);
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1301_group;
            CREATE ROLE wp1301_member;
            CREATE ROLE wp1301_no_usage;
            CREATE ROLE wp1301_native;
            GRANT wp1301_group TO wp1301_member;
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO wp1301_group,wp1301_native;
            GRANT SELECT, INSERT ON cp6_main_owner_v1.operations TO wp1301_group;
            GRANT SELECT ON cp6_main_owner_v1.operations TO wp1301_no_usage;
            GRANT SELECT ON public."Space_Location" TO wp1301_native;
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO wp1301_member;
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO wp1301_member;
            """);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Snapshot());
        var acl = await h.Db.Database.SqlQueryRaw<string>("""
            SELECT pg_get_userbyid(a.grantee) || ':' || a.privilege_type AS "Value"
            FROM pg_class c JOIN pg_namespace n ON c.relnamespace=n.oid
            CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE n.nspname='cp6_space_source_v1' AND c.relkind='r' AND a.grantee<>c.relowner
              AND (a.grantee=0 OR pg_get_userbyid(a.grantee) LIKE 'wp1301_%')
            UNION ALL SELECT pg_get_userbyid(a.grantee) || ':' || a.privilege_type
            FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            WHERE n.nspname='cp6_space_source_v1' AND a.grantee<>n.nspowner
              AND (a.grantee=0 OR pg_get_userbyid(a.grantee) LIKE 'wp1301_%')
            """).Order().ToArrayAsync();
        Assert.Equal(new[] { "wp1301_group:INSERT", "wp1301_group:SELECT", "wp1301_group:USAGE" }, acl);
        await h.Db.Database.OpenConnectionAsync();
        try
        {
            await h.Db.Database.ExecuteSqlRawAsync("SET ROLE wp1301_member");
            await h.Db.Database.ExecuteSqlRawAsync("""
                INSERT INTO cp6_space_source_v1.observations
                    (tenant_id,site_id,source_id,observation_no,operation_id,native_version,invalid_native)
                VALUES (gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),1,gen_random_uuid(),'00','00')
                """);
            const string count = """SELECT count(*)::int AS "Value" FROM cp6_space_source_v1.observations""";
            Assert.Equal(1, await h.Db.Database.SqlQueryRaw<int>(count).SingleAsync());
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE; REVOKE wp1301_group FROM wp1301_member; SET ROLE wp1301_member");
            var denied = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.SqlQueryRaw<int>(count).SingleAsync());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        }
        finally
        {
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE");
            await h.Db.Database.CloseConnectionAsync();
        }
    }
}
