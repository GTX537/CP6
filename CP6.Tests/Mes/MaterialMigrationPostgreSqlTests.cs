using CP6.Entity.DomainModels.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0805_forward_preserves_rows_and_only_direct_owner_roles_receive_privileges()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261216150000_BudgetApprovalV1");
        await using var h = await SeedForDatabase(database);
        h.Db.WorkOrders.Add(new WorkOrder { WorkOrderNo = "WP0805-OLD", ProductCd = "P" });
        await h.Db.SaveChangesAsync();
        await using var db = await server.LocalCluster.OpenOwnerAsync(database);
        var role = "mat_" + Guid.NewGuid().ToString("N")[..12];
        var login = role + "_member";
        var reader = role + "_master";
        var woOnly = role + "_wo";
        async Task Execute(string sql) => await new NpgsqlCommand(sql, db).ExecuteNonQueryAsync();
        async Task<T> Scalar<T>(string sql) => (T)(await new NpgsqlCommand(sql, db).ExecuteScalarAsync())!;
        await Execute($"""
            CREATE ROLE {role};
            CREATE ROLE {login} LOGIN;
            CREATE ROLE {reader};
            CREATE ROLE {woOnly};
            GRANT {role} TO {login};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1 TO {role},{reader},{woOnly};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {role},{reader},{woOnly};
            GRANT USAGE ON SCHEMA cp6_stock_posting_v1 TO {role};
            GRANT SELECT,INSERT ON cp6_stock_posting_v1.source_cuts TO {role};
            GRANT SELECT ON public."T_WorkOrder" TO {woOnly};
            GRANT SELECT,UPDATE ON public."T_WorkOrder" TO {role};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {login};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {login};
            """);
        const string digest = """
            SELECT encode(sha256(convert_to(jsonb_agg(to_jsonb(w) ORDER BY "Id")::text,'UTF8')),'hex')
            FROM public."T_WorkOrder" w
            """;
        var before = await Scalar<string>(digest);
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await Scalar<string>(digest));
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.relnamespace='cp6_mes_material_v1'::regnamespace AND a.grantee IN (0,'{login}'::regrole,'{reader}'::regrole))
              AND NOT EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
              WHERE n.oid='cp6_mes_material_v1'::regnamespace AND a.grantee IN (0,'{login}'::regrole,'{reader}'::regrole))
              AND has_table_privilege('{login}','cp6_mes_material_v1.captures','SELECT')
              AND has_table_privilege('{login}','cp6_mes_material_v1.captures','INSERT')
              AND has_table_privilege('{woOnly}','cp6_mes_material_v1.wo_lines','SELECT')
              AND NOT has_table_privilege('{woOnly}','cp6_mes_material_v1.captures','SELECT')
              AND NOT has_table_privilege('{login}','cp6_mes_material_v1.captures','UPDATE')
            """));
        await Execute($"""
            CREATE SCHEMA cp6_tenancy_v1;
            CREATE FUNCTION cp6_tenancy_v1.current_tenant_id() RETURNS uuid LANGUAGE sql
            SET search_path=pg_catalog AS $$ SELECT CASE WHEN session_user='{login}' THEN '{h.Tenant:D}'::uuid END $$;
            REVOKE ALL ON FUNCTION cp6_tenancy_v1.current_tenant_id() FROM PUBLIC;
            SET SESSION AUTHORIZATION {login};
            """);
        try
        {
            await Execute($"""
                INSERT INTO cp6_mes_material_v1.conflicts(tenant_id,id,actor_id,original_digest,received_digest)
                VALUES ('{h.Tenant:D}',gen_random_uuid(),'{h.User:D}',repeat('a',64),repeat('b',64))
                """);
            Assert.Equal(1L, await Scalar<long>("SELECT count(*) FROM cp6_mes_material_v1.conflicts"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() =>
                Execute("INSERT INTO cp6_mes_material_v1.conflicts(tenant_id,id,actor_id,original_digest,received_digest) VALUES (gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),repeat('a',64),repeat('b',64))"))).SqlState);
        }
        finally { await Execute("RESET SESSION AUTHORIZATION"); }
        await Execute($"REVOKE {role} FROM {login}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{login}','cp6_mes_material_v1.captures','SELECT')"));
    }
}
