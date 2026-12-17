using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task MobileWork_migration_keeps_legacy_hashes_and_only_direct_business_roles()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261213140000_OaConnectorFailureRecoveryV1");
        await using var h = await SeedForDatabase(database);
        await SeedMobileOwner(h);
        var db = h.Db;
        db.TaskCommandReceipts.Add(new() { OperationId = Guid.NewGuid(), TaskNo = "MOB-OWNER", CommandName = "legacy", ResultJson = "{}" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        async Task<string[]> Originals() => await db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') AS "Value"
            FROM public."T_MobileTask" t WHERE "TenantId"={h.Tenant}
            UNION ALL
            SELECT encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex') AS "Value"
            FROM public."T_TaskCommandReceipt" r WHERE "TenantId"={h.Tenant}
            """).Order().ToArrayAsync();
        var before = await Originals();
        Assert.Equal(2, before.Length);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1009_group;
            CREATE ROLE wp1009_member LOGIN;
            CREATE ROLE wp1009_master;
            CREATE ROLE wp1009_no_usage;
            GRANT wp1009_group TO wp1009_member;
            -- 与现有移动原件写者相同的认证根权限。迁移不得为新表扩大这些权限。
            GRANT USAGE ON SCHEMA cp6_main_owner_v1,cp6_authentication_v1,cp6_platform_admin_guard_v1 TO wp1009_group;
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire() TO wp1009_group;
            GRANT SELECT,UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO wp1009_group;
            GRANT SELECT, INSERT ON public."T_MobileTask",cp6_main_owner_v1.operations TO wp1009_group,wp1009_no_usage;
            GRANT SELECT ON public."T_Warehouse" TO wp1009_master;
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO wp1009_member;
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO wp1009_member;
            """);
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Originals());
        var acl = await db.Database.SqlQueryRaw<string>("""
            SELECT pg_get_userbyid(a.grantee) || ':' || a.privilege_type AS "Value"
            FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid='cp6_mobile_work_v3.entries'::regclass AND a.grantee<>c.relowner
                AND (a.grantee=0 OR pg_get_userbyid(a.grantee) LIKE 'wp1009_%')
            UNION ALL SELECT pg_get_userbyid(a.grantee) || ':' || a.privilege_type AS "Value"
            FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            WHERE n.nspname='cp6_mobile_work_v3' AND a.grantee<>n.nspowner
                AND (a.grantee=0 OR pg_get_userbyid(a.grantee) LIKE 'wp1009_%')
            """).Order().ToArrayAsync();
        Assert.Equal(new[] { "wp1009_group:INSERT", "wp1009_group:SELECT", "wp1009_group:USAGE" }, acl);
        await db.Database.OpenConnectionAsync();
        try
        {
            await db.Database.ExecuteSqlRawAsync("SET ROLE wp1009_member");
            await db.Database.ExecuteSqlRawAsync("""
                WITH original AS (
                   INSERT INTO cp6_main_owner_v1.operations(tenant_id,owner,operation_id,actor_id,contract,state,input_bytes,
                     input_sha256,result_bytes,object_ids,audit_json)
                   VALUES(gen_random_uuid(),'Main.Wms.Mobile.v3',gen_random_uuid(),gen_random_uuid(),'S1-WMS-MOBILE-3',
                     'COMMITTED',decode('7b7d','hex'),encode(sha256(decode('7b7d','hex')),'hex'),
                     decode('7b7d','hex'),ARRAY[gen_random_uuid()],jsonb_build_object())
                   RETURNING tenant_id,operation_id,actor_id,object_ids)
                INSERT INTO cp6_mobile_work_v3.entries(tenant_id,operation_id,task_id,revision,creator_id,warehouse_cd,from_cd,
                   to_cd,kind,source_root,execution_id,generation,status,snapshot)
                SELECT tenant_id,operation_id,object_ids[1],1,actor_id,'SIM','A','B','MOVE',repeat('b',64),
                   gen_random_uuid(),0,'PENDING',decode('7b7d','hex') FROM original;
                """);
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM cp6_mobile_work_v3.entries""").SingleAsync());
            await db.Database.ExecuteSqlRawAsync("RESET ROLE; REVOKE wp1009_group FROM wp1009_member; SET ROLE wp1009_member");
            var denied = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("SELECT * FROM cp6_mobile_work_v3.entries"));
            Assert.Equal("42501", denied.SqlState);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("RESET ROLE");
            await db.Database.CloseConnectionAsync();
        }
    }
}
