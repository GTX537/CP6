using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0905_forward_direct_acl_revoke_and_originals()
    {
        var name = await server.CreateIsolatedDatabaseAsync("20261224080000_StockReservationPoolGateV1");
        await using var h = await SeedForDatabase(name);
        var f = await PrepareExecution(h);
        var start = await SendExecution(f, 0, "START");
        await ApplyExecution(f, start);
        await using var db = await server.LocalCluster.OpenOwnerAsync(name);
        var writer = "ipqc_" + Guid.NewGuid().ToString("N")[..12];
        var member = writer + "_member";
        var versions = writer + "_versions";
        var reader = writer + "_reader";
        async Task Run(string sql) => await new NpgsqlCommand(sql, db).ExecuteNonQueryAsync();
        async Task<T> Query<T>(string sql) => (T)(await new NpgsqlCommand(sql, db).ExecuteScalarAsync())!;
        await Run($"""
            CREATE ROLE {writer}; CREATE ROLE {member} LOGIN; CREATE ROLE {versions}; CREATE ROLE {reader};
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1,cp6_mes_exec_v1,cp6_mes_wo_exec_v1,
                cp6_quality_policy_v1,cp6_mes_output_v1 TO {writer},{reader},{versions};
            GRANT SELECT ON public."T_WorkOrder",cp6_quality_policy_v1.revisions TO {writer},{reader},{versions};
            GRANT SELECT ON public."T_QualityInspection",cp6_main_owner_v1.operations,cp6_mes_exec_v1.events,
                cp6_mes_wo_exec_v1.decisions,cp6_mes_output_v1.outputs,cp6_mes_output_v1.deliveries,
                cp6_quality_policy_v1.task_contexts,cp6_quality_policy_v1.family_cuts,
                cp6_quality_policy_v1.effect_uses TO {writer},{reader};
            GRANT INSERT ON public."T_QualityInspection",cp6_main_owner_v1.operations,
                cp6_quality_policy_v1.task_contexts,cp6_quality_policy_v1.family_cuts,
                cp6_quality_policy_v1.effect_uses TO {writer};
            GRANT EXECUTE ON FUNCTION cp6_mes_exec_v1.mapped_tenant() TO {writer},{reader};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            """);
        const string originals = """
            SELECT array_agg(encode(sha256(convert_to(data,'UTF8')),'hex') ORDER BY data)
            FROM (SELECT to_jsonb(e)::text AS data FROM cp6_mes_exec_v1.events e UNION ALL
                SELECT to_jsonb(d)::text FROM cp6_mes_wo_exec_v1.decisions d UNION ALL
                SELECT to_jsonb(i)::text FROM cp6_mes_wo_exec_v1.inbox i UNION ALL
                SELECT to_jsonb(j)::text FROM cp6_main_owner_v1.operations j UNION ALL
                SELECT to_jsonb(q)::text FROM cp6_quality_policy_v1.task_contexts q UNION ALL
                SELECT to_jsonb(o)::text FROM cp6_mes_output_v1.outputs o) prior
            """;
        var before = await Query<string[]>(originals);
        Assert.NotEmpty(before);
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await Query<string[]>(originals));
        Assert.True(await Query<bool>($"""
            SELECT NOT EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.oid='cp6_ipqc_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole,'{versions}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_ipqc_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole,'{versions}'::regrole))
            AND (SELECT count(*)>0 AND bool_and(relrowsecurity AND relforcerowsecurity
                AND has_table_privilege('{reader}',oid,'SELECT') AND NOT has_table_privilege('{reader}',oid,'INSERT')
                AND has_table_privilege('{member}',oid,'SELECT') AND has_table_privilege('{member}',oid,'INSERT'))
                FROM pg_class WHERE relnamespace='cp6_ipqc_v1'::regnamespace AND relkind='r')
            """));
        await Run($"""
            CREATE SCHEMA cp6_tenancy_v1;
            CREATE FUNCTION cp6_tenancy_v1.current_tenant_id() RETURNS uuid LANGUAGE sql
            SET search_path=pg_catalog AS $$ SELECT CASE WHEN session_user='{member}' THEN '{h.Tenant:D}'::uuid END $$;
            REVOKE ALL ON FUNCTION cp6_tenancy_v1.current_tenant_id() FROM PUBLIC;
            SET SESSION AUTHORIZATION {member};
            """);
        try
        {
            Assert.Equal(0L, await Query<long>("SELECT count(*) FROM cp6_ipqc_v1.tasks"));
            // 已通过租户和写权门，缺少已提交目录时必须由外键拒绝，不补造目录或来源。
            var missing = await Assert.ThrowsAsync<PostgresException>(() => Run($"""
                INSERT INTO cp6_ipqc_v1.sources(tenant_id,environment_id,mode,root_id,source_id,source_revision,
                    stage,domain_owner,domain_id,directory_revision,directory_digest,body,digest)
                VALUES('{h.Tenant:D}','{ScopeEnvironment:D}','DEMO','{f.Root:D}','{start.Fact.Id:D}','1','IPQC',
                    'Main.Mes.IpqcSource.v1','{start.Fact.Id:D}',1,'{start.Fact.Digest}',''::bytea,encode(sha256(''::bytea),'hex'))
                """));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missing.SqlState);
        }
        finally { await Run("RESET SESSION AUTHORIZATION"); }
        await Run($"REVOKE {writer} FROM {member}");
        Assert.False(await Query<bool>($"SELECT has_table_privilege('{member}','cp6_ipqc_v1.tasks','SELECT,INSERT')"));
    }
}
