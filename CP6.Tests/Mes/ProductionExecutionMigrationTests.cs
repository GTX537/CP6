using CP6.Entity.DomainModels.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0807_forward_retains_originals_and_acl_follows_direct_business_grantee()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261220084000_InventoryObservationCutsV1");
        await using var h = await SeedForDatabase(database);
        h.Db.WorkOrders.Add(new WorkOrder { WorkOrderNo = "WP0807-OLD", ProductCd = "P" });
        h.Db.ProductionResults.Add(new ProductionResult { WorkOrderNo = "WP0807-OLD", ProcessCd = "OP10", ResultNo = "PR0807" });
        await h.Db.SaveChangesAsync();
        await using var db = await server.LocalCluster.OpenOwnerAsync(database);
        var group = "exec_" + Guid.NewGuid().ToString("N")[..10];
        var member = group + "_member";
        var master = group + "_master";
        var readOnly = group + "_reader";
        async Task Run(string sql) => await new NpgsqlCommand(sql, db).ExecuteNonQueryAsync();
        async Task<T> Query<T>(string sql) => (T)(await new NpgsqlCommand(sql, db).ExecuteScalarAsync())!;
        await Run($"""
            CREATE ROLE {group};
            CREATE ROLE {member} LOGIN;
            CREATE ROLE {master};
            CREATE ROLE {readOnly};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1 TO {group},{master},{readOnly};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {group},{master},{readOnly};
            GRANT SELECT ON public."T_WorkOrder" TO {group},{master},{readOnly};
            GRANT SELECT,INSERT ON public."T_ProductionResult" TO {group};
            GRANT SELECT ON public."T_ProductionResult" TO {readOnly};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {member};
            """);
        const string legacy = """
            SELECT array_agg(encode(sha256(convert_to(data,'UTF8')),'hex') ORDER BY data)
              FROM (SELECT to_jsonb(w)::text AS data FROM public."T_WorkOrder" w UNION ALL
                    SELECT to_jsonb(r)::text FROM public."T_ProductionResult" r UNION ALL
                    SELECT to_jsonb(j)::text FROM cp6_main_owner_v1.operations j) prior
            """;
        var before = await Query<string[]>(legacy);
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await Query<string[]>(legacy));
        Assert.True(await Query<bool>($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_mes_exec_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                WHERE p.pronamespace='cp6_mes_exec_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.oid='cp6_mes_exec_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole))
            AND has_table_privilege('{member}','cp6_mes_exec_v1.events','INSERT')
            AND has_table_privilege('{readOnly}','cp6_mes_exec_v1.events','SELECT')
            AND NOT has_table_privilege('{readOnly}','cp6_mes_exec_v1.events','INSERT')
            """));
        var root = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var next = Guid.NewGuid();
        await Run($"""
            CREATE SCHEMA cp6_tenancy_v1;
            CREATE FUNCTION cp6_tenancy_v1.current_tenant_id() RETURNS uuid LANGUAGE sql
            SET search_path=pg_catalog AS $$ SELECT CASE WHEN session_user='{member}' THEN '{h.Tenant:D}'::uuid END $$;
            REVOKE ALL ON FUNCTION cp6_tenancy_v1.current_tenant_id() FROM PUBLIC;
            INSERT INTO cp6_main_owner_v1.operations(tenant_id,owner,operation_id,actor_id,contract,state,result_bytes,object_ids,audit_json)
            SELECT '{h.Tenant:D}',o,i,'{h.User:D}',o,'CLOSED',convert_to(jsonb_build_object()::text,'UTF8'),ARRAY[i],jsonb_build_object()
            FROM (VALUES ('Main.Mes.WorkOrderIntake.v1','{root:D}'::uuid),('Main.Mes.ProductionExecution.v1','{operation:D}'::uuid),
                         ('Main.Mes.ProductionExecution.v1','{next:D}'::uuid)) v(o,i);
            SET SESSION AUTHORIZATION {member};
            """);
        try
        {
            await Run($"""
                INSERT INTO cp6_mes_exec_v1.events(tenant_id,operation_id,root_id,occurrence_id,generation,revision,
                    domain_id,actual_id,source_id,source_revision,action,good,defect,body,digest,targets)
                VALUES('{h.Tenant:D}','{operation:D}','{root:D}',gen_random_uuid(),gen_random_uuid(),1,
                    gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),'1','START',0,0,''::bytea,encode(sha256(''::bytea),'hex'),ARRAY['WO'])
                """);
            Assert.Equal(1L, await Query<long>("SELECT count(*) FROM cp6_mes_exec_v1.events"));
            // 绕开服务校验，直接证明同一登记不能再次开工，后继也不能换发生或跳版。
            Task Append(string projection) => Run($"""
                INSERT INTO cp6_mes_exec_v1.events(tenant_id,operation_id,root_id,domain_id,occurrence_id,generation,
                    actual_id,revision,action,source_id,source_revision,good,defect,body,digest,targets)
                SELECT tenant_id,'{next:D}',root_id,domain_id,{projection},'1',0,0,body,digest,targets
                FROM cp6_mes_exec_v1.events WHERE operation_id='{operation:D}'
                """);
            Assert.Equal("23505", (await Assert.ThrowsAsync<PostgresException>(() =>
                Append("gen_random_uuid(),gen_random_uuid(),actual_id,1,'START',gen_random_uuid()"))).SqlState);
            Assert.Equal("23503", (await Assert.ThrowsAsync<PostgresException>(() =>
                Append("occurrence_id,generation,gen_random_uuid(),2,'REPORT',gen_random_uuid()"))).SqlState);
            Assert.Equal("23503", (await Assert.ThrowsAsync<PostgresException>(() =>
                Append("occurrence_id,generation,actual_id,3,'REPORT',gen_random_uuid()"))).SqlState);
            Assert.Equal("23505", (await Assert.ThrowsAsync<PostgresException>(() =>
                Append("occurrence_id,generation,actual_id,2,'REPORT',source_id"))).SqlState);
            await Append("occurrence_id,generation,actual_id,2,'REPORT',gen_random_uuid()");
            Assert.Equal(2L, await Query<long>("SELECT count(*) FROM cp6_mes_exec_v1.events"));
        }
        finally { await Run("RESET SESSION AUTHORIZATION"); }
        await Run($"REVOKE {group} FROM {member}");
        Assert.False(await Query<bool>($"SELECT has_table_privilege('{member}','cp6_mes_exec_v1.events','SELECT,INSERT')"));
    }
}
