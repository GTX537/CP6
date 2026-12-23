using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0808_forward_keeps_originals_direct_acl_and_revoke_group()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261222150000_MesWorkOrderExecutionAdoptionV1");
        await using var h = await SeedForDatabase(database);
        var f = await PrepareExecution(h);
        var start = await SendExecution(f, 0, "START");
        await ApplyExecution(f, start);
        await using var db = await server.LocalCluster.OpenOwnerAsync(database);
        var group = "out_" + Guid.NewGuid().ToString("N")[..12];
        var member = group + "_member";
        var master = group + "_master";
        var reader = group + "_reader";
        async Task Run(string sql) => await new NpgsqlCommand(sql, db).ExecuteNonQueryAsync();
        async Task<T> Query<T>(string sql) => (T)(await new NpgsqlCommand(sql, db).ExecuteScalarAsync())!;
        await Run($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {master}; CREATE ROLE {reader};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1,cp6_mes_exec_v1,cp6_mes_wo_exec_v1,cp6_inbound_receipt_v1 TO {group},{master},{reader};
            GRANT SELECT ON public."T_WorkOrder",cp6_main_owner_v1.operations TO {group},{master},{reader};
            GRANT SELECT ON cp6_mes_exec_v1.events,cp6_mes_wo_exec_v1.decisions TO {group},{reader};
            GRANT SELECT ON cp6_inbound_receipt_v1.requests TO {group};
            GRANT INSERT ON cp6_main_owner_v1.operations,cp6_mes_wo_exec_v1.decisions TO {group};
            GRANT EXECUTE ON FUNCTION cp6_mes_exec_v1.mapped_tenant() TO {group},{reader};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {member};
            """);
        const string legacy = """
            SELECT array_agg(encode(sha256(convert_to(data,'UTF8')),'hex') ORDER BY data)
              FROM (SELECT to_jsonb(w)::text AS data FROM public."T_WorkOrder" w UNION ALL
                    SELECT to_jsonb(p)::text FROM public."T_ProductionResult" p UNION ALL
                    SELECT to_jsonb(e)::text FROM cp6_mes_exec_v1.events e UNION ALL
                    SELECT to_jsonb(d)::text FROM cp6_mes_wo_exec_v1.decisions d UNION ALL
                    SELECT to_jsonb(r)::text FROM cp6_mes_work_order_release_v1.handoffs r UNION ALL
                    SELECT to_jsonb(j)::text FROM cp6_main_owner_v1.operations j) prior
            """;
        var before = await Query<string[]>(legacy);
        Assert.NotEmpty(before);
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await Query<string[]>(legacy));
        Assert.Equal(0, await OutputCount(h));
        Assert.True(await Query<bool>($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_mes_output_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.oid='cp6_mes_output_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole))
            AND (SELECT count(*)=5 AND bool_and(relrowsecurity AND relforcerowsecurity
                AND has_table_privilege('{reader}',oid,'SELECT')=(relname NOT IN ('grants','closures'))
                AND NOT has_table_privilege('{reader}',oid,'INSERT')
                AND has_table_privilege('{member}',oid,'SELECT') AND has_table_privilege('{member}',oid,'INSERT'))
                FROM pg_class WHERE relnamespace='cp6_mes_output_v1'::regnamespace AND relkind='r')
            """));
        var operation = Guid.NewGuid();
        await Run($"""
            CREATE SCHEMA cp6_tenancy_v1;
            CREATE FUNCTION cp6_tenancy_v1.current_tenant_id() RETURNS uuid LANGUAGE sql
            SET search_path=pg_catalog AS $$ SELECT CASE WHEN session_user='{member}' THEN '{h.Tenant:D}'::uuid END $$;
            REVOKE ALL ON FUNCTION cp6_tenancy_v1.current_tenant_id() FROM PUBLIC;
            INSERT INTO cp6_main_owner_v1.operations(tenant_id,owner,operation_id,actor_id,contract,state,result_bytes,object_ids,audit_json)
            VALUES('{h.Tenant:D}','Main.Mes.FinalOutput.v1','{operation:D}','{h.User:D}','Main.Mes.FinalOutput.v1',
                'CLOSED',convert_to(jsonb_build_object()::text,'UTF8'),ARRAY['{f.Root:D}'::uuid],jsonb_build_object());
            SET SESSION AUTHORIZATION {member};
            """);
        try
        {
            await Run($"""
                INSERT INTO cp6_mes_output_v1.commands(tenant_id,environment_id,operation_id,actor_id,root_id,execution_id,kind)
                VALUES('{h.Tenant:D}','{ScopeEnvironment:D}','{operation:D}','{h.User:D}','{f.Root:D}','{start.Event.Receipt.OperationId:D}','PLAN')
                """);
            Assert.Equal(1L, await Query<long>("SELECT count(*) FROM cp6_mes_output_v1.commands"));
        }
        finally { await Run("RESET SESSION AUTHORIZATION"); }
        await Run($"REVOKE {group} FROM {member}");
        Assert.False(await Query<bool>($"SELECT has_table_privilege('{member}','cp6_mes_output_v1.commands','SELECT,INSERT')"));
    }
}
