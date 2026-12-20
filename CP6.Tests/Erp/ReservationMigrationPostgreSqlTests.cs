using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1007_forward_keeps_original_and_grants_only_direct_intersection()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20261216150000_BudgetApprovalV1");
        await using var h=await SeedForDatabase(database);
        var db=h.Db;
        await db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1007_reader;
            CREATE ROLE wp1007_member LOGIN;
            CREATE ROLE wp1007_metadata;
            GRANT wp1007_reader TO wp1007_member;
            GRANT USAGE ON SCHEMA cp6_stock_posting_v1,cp6_main_owner_v1 TO wp1007_reader,wp1007_metadata;
            GRANT USAGE ON SCHEMA cp6_authentication_v1,cp6_platform_admin_guard_v1 TO wp1007_reader;
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire() TO wp1007_reader;
            GRANT SELECT,UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO wp1007_reader;
            GRANT SELECT,INSERT ON cp6_stock_posting_v1.action_results,cp6_main_owner_v1.operations TO wp1007_reader;
            GRANT SELECT ON cp6_stock_posting_v1.executions,cp6_main_owner_v1.operations TO wp1007_metadata;
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO wp1007_member;
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO wp1007_member;
            INSERT INTO cp6_main_owner_v1.operations(tenant_id,owner,operation_id,actor_id,contract,state,
              input_bytes,input_sha256,result_bytes,object_ids,audit_json)
            VALUES(gen_random_uuid(),'SIMULATED-PREDECESSOR',gen_random_uuid(),gen_random_uuid(),'S1','COMMITTED',
              decode('7b7d','hex'),encode(sha256(decode('7b7d','hex')),'hex'),decode('7b7d','hex'),
              ARRAY[gen_random_uuid()],jsonb_build_object());
            """);
        Task<string[]> Originals()=>db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') AS "Value" FROM cp6_main_owner_v1.operations t
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(s)::text,'UTF8')),'hex') FROM cp6_stock_posting_v1.action_results s
            """).Order().ToArrayAsync();
        var before=await Originals();
        Assert.NotEmpty(before);
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before,await Originals());
        var direct=await db.Database.SqlQueryRaw<string>("""
            SELECT pg_get_userbyid(a.grantee)||':'||a.privilege_type AS "Value"
            FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.relnamespace='cp6_reservation_v1'::regnamespace AND a.grantee<>c.relowner
            UNION ALL SELECT pg_get_userbyid(a.grantee)||':'||a.privilege_type FROM pg_namespace n
            CROSS JOIN LATERAL aclexplode(n.nspacl) a WHERE n.nspname='cp6_reservation_v1' AND a.grantee<>n.nspowner
            """).ToArrayAsync();
        Assert.Equal(9,direct.Length);
        Assert.All(direct,grant=>Assert.StartsWith("wp1007_reader:",grant));
        await db.Database.OpenConnectionAsync();
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                SET ROLE wp1007_member;
                INSERT INTO cp6_reservation_v1.entries(tenant_id,id,request_id,environment_id,actor_id,mode,step,body)
                VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),
                    'DEMO','plan',decode('7b7d','hex'));
                """);
            Assert.Equal(1,await db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries""").SingleAsync());
            await db.Database.ExecuteSqlRawAsync("RESET ROLE; REVOKE wp1007_reader FROM wp1007_member; SET ROLE wp1007_member");
            var denied=await Assert.ThrowsAsync<PostgresException>(()=>db.Database.ExecuteSqlRawAsync("SELECT * FROM cp6_reservation_v1.entries"));
            Assert.Equal("42501",denied.SqlState);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("RESET ROLE");
            await db.Database.CloseConnectionAsync();
        }
    }
}
