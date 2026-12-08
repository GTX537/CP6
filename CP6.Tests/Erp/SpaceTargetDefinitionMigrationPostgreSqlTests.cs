using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_forward_migration_preserves_originals_and_derives_only_direct_group_access()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261207071000_CreditExposureDirectoryV1");
        await using var h = await SeedForDatabase(database);
        var setup = await LocationDraftSetup(h);
        await TargetSources(h, setup.Warehouse);
        async Task<string[]> Originals() => await h.Db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant}
            UNION ALL
            SELECT encode(sha256(convert_to(to_jsonb(w)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_warehouse_draft_v1.warehouses w WHERE tenant_id={h.Tenant}
            UNION ALL
            SELECT encode(sha256(convert_to(to_jsonb(s)::text,'UTF8')),'hex') AS "Value"
            FROM public."Space_Location" s WHERE "TenantId"={h.Tenant}
            """).Order().ToArrayAsync();
        var before = await Originals();
        Assert.NotEmpty(before);
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1049_original_group;
            CREATE ROLE wp1049_only_member;
            CREATE ROLE wp1049_without_usage;
            CREATE ROLE wp1049_warehouse_reader;
            GRANT wp1049_original_group TO wp1049_only_member;
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO wp1049_original_group,wp1049_warehouse_reader;
            GRANT SELECT, INSERT ON cp6_main_owner_v1.operations TO wp1049_original_group;
            GRANT SELECT ON cp6_main_owner_v1.operations TO wp1049_without_usage;
            GRANT SELECT ON public."T_Warehouse" TO wp1049_warehouse_reader;
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO wp1049_only_member;
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO wp1049_only_member;
            """);

        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Originals());
        var directAcl = await h.Db.Database.SqlQueryRaw<string>("""
            SELECT c.relname || ':' || pg_get_userbyid(a.grantee) || ':' || a.privilege_type AS "Value"
            FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE n.nspname='cp6_wms_space_target_v1' AND c.relkind='r'
                AND a.grantee<>c.relowner AND (a.grantee=0 OR pg_get_userbyid(a.grantee) LIKE 'wp1049_%')
            """).Order().ToArrayAsync();
        Assert.Equal(new[]
        {
            "definitions:wp1049_original_group:INSERT", "definitions:wp1049_original_group:SELECT",
            "prechecks:wp1049_original_group:INSERT", "prechecks:wp1049_original_group:SELECT"
        }, directAcl);
        Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_catalog.pg_namespace n
            CROSS JOIN LATERAL aclexplode(n.nspacl) a
            WHERE n.nspname='cp6_wms_space_target_v1'
              AND (a.grantee=0 OR pg_get_userbyid(a.grantee)='wp1049_only_member')
            """).SingleAsync());

        await h.Db.Database.OpenConnectionAsync();
        try
        {
            await h.Db.Database.ExecuteSqlRawAsync("SET ROLE wp1049_only_member");
            try
            {
                Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("""
                    SELECT count(*)::int AS "Value" FROM cp6_wms_space_target_v1.definitions
                    """).SingleAsync());
                // 用明确标记的隔离数据验证成员可以实际追加两种原件。
                await h.Db.Database.ExecuteSqlRawAsync("""
                    WITH sample AS (
                      SELECT gen_random_uuid() AS tenant_id, gen_random_uuid() AS warehouse_id, gen_random_uuid() AS target_id,
                        gen_random_uuid() AS operation_id, ARRAY[gen_random_uuid()] AS member_ids,
                        convert_to('SIMULATED', 'UTF8') AS body
                    ), authored AS (
                      INSERT INTO cp6_wms_space_target_v1.definitions
                        (tenant_id,warehouse_id,target_id,revision,operation_id,member_ids,anchor_ids,body,digest)
                      SELECT tenant_id,warehouse_id,target_id,1,operation_id,member_ids,ARRAY[]::uuid[],body,
                        encode(sha256(body),'hex') FROM sample
                      RETURNING tenant_id,target_id,revision,body,digest
                    )
                    INSERT INTO cp6_wms_space_target_v1.prechecks
                      (tenant_id,target_id,revision,operation_id,decision_ids,body,digest)
                    SELECT tenant_id,target_id,revision,gen_random_uuid(),ARRAY[]::uuid[],body,digest FROM authored
                    """);
                Assert.Equal(1, await h.Db.Database.SqlQueryRaw<int>("""
                    SELECT count(*)::int AS "Value" FROM cp6_wms_space_target_v1.prechecks
                    """).SingleAsync());
            }
            finally { await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE"); }

            await h.Db.Database.ExecuteSqlRawAsync("REVOKE wp1049_original_group FROM wp1049_only_member");
            await h.Db.Database.ExecuteSqlRawAsync("SET ROLE wp1049_only_member");
            try
            {
                var denied = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.SqlQueryRaw<int>("""
                    SELECT count(*)::int AS "Value" FROM cp6_wms_space_target_v1.definitions
                    """).SingleAsync());
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
            }
            finally { await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
        }
        finally { await h.Db.Database.CloseConnectionAsync(); }
    }
}
