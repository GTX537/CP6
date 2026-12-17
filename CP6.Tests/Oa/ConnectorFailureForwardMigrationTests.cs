using System.Security.Cryptography;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task OaConnFailureRoute_forward_migration_preserves_result_bytes_and_only_derives_direct_acl()
    {
        const string baseline = "20261212224700_CommercialIntakeAuthorityV1";
        const string candidate = "20261213140000_OaConnectorFailureRecoveryV1";
        var database = await server.CreateIsolatedDatabaseAsync(baseline);
        await using var h = await SeedForDatabase(database);
        await RegisterScope(h);
        await ConnPeople(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, ConnSettings());
        var maker = new ConnApi(host, await Login(host, h));
        var root = await CreateResultConnector(h, maker, "failure-forward-migration");
        var job = await DispatchJob(h, root, "failure-forward-migration");
        var body = "{\"subject\":\"存量原键\"}"u8.ToArray();
        var payload = OriginalConnectorResult();
        var result = Guid.NewGuid();
        var quarantine = "{\"unexpected\":1}"u8.ToArray();
        // 由旧表约束校验这组模拟存量原件。切断当前 worker 对新表的依赖后只重放候选迁移。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_oa_conn_v1.runtime_members(tenant_id,environment_id,root_id,version_id,kind,id,state)
            VALUES({h.Tenant},{ScopeEnvironment},{root.Id},{root.Version},'DISPATCH',{job.Id},'SENT');
            INSERT INTO cp6_oa_conn_v1.dispatch_admissions(tenant_id,environment_id,job_id,instance_id,token_id,node_id,flow_version_id,
                root_id,version_id,source_kind,operation,profile_id,profile_revision,control_revision,starter_id,permission_domain,
                authority_epoch,authority_revision,service_registration,disclosure_decision,owner_decision,allows_uncertain_first_call,simulated,
                worker_id,claim_at,first_attempt,effect_key,transport_key,input_bytes,input_sha256,admitted_at)
            SELECT v.tenant_id,v.environment_id,{job.Id},{job.InstanceId},{job.TokenId},{job.NodeId},i."FlowDefVersionId",v.root_id,v.id,
                'TENANT','lookup-v1',v.profile_id,c.revision,r.revision,{h.User},f.permission_domain,f.epoch,f.row_version,
                'simulated-service/1','simulated-disclosure/1','simulated-owner/1',false,true,'forward-fixture',clock_timestamp(),1,
                encode(sha256(uuid_send({job.Id})),'hex'),encode(sha256({body}),'hex'),{body},encode(sha256({body}),'hex'),clock_timestamp()
            FROM cp6_oa_conn_v1.versions v
            JOIN cp6_oa_conn_v1.roots r ON (r.tenant_id,r.environment_id,r.id)=(v.tenant_id,v.environment_id,v.root_id)
            JOIN cp6_oa_conn_v1.profile_control c ON (c.tenant_id,c.environment_id,c.profile_id)=(v.tenant_id,v.environment_id,v.profile_id)
            JOIN cp6_scope_authorization_v1.fences f ON (f.tenant_id,f.environment_id)=(v.tenant_id,v.environment_id) AND f.logical_domain='WF_AUTH'
            JOIN public."Wf_FlowInstance" i ON i."TenantId"=v.tenant_id AND i."Id"={job.InstanceId}
            WHERE v.tenant_id={h.Tenant} AND v.environment_id={ScopeEnvironment} AND v.root_id={root.Id} AND v.id={root.Version};
            INSERT INTO cp6_oa_conn_v1.result_inbox(tenant_id,environment_id,job_id,id,service_registration,schema_ref,proof_ref,
                payload,payload_sha256,mapping_sha256,received_attempt)
            VALUES({h.Tenant},{ScopeEnvironment},{job.Id},{result},'simulated-service/1','response-v1','forward-fixture',
                {payload},encode(sha256({payload}),'hex'),encode(sha256({body}),'hex'),1);
            INSERT INTO cp6_oa_conn_v1.result_quarantine(tenant_id,environment_id,job_id,payload_sha256,payload,reason)
            VALUES({h.Tenant},{ScopeEnvironment},{job.Id},encode(sha256({quarantine}),'hex'),{quarantine},'RESULT_SCHEMA_INVALID')
            """);
        var original = await FailureMigrationFacts(h, job.Id);
        var before = (await h.Db.Database.GetAppliedMigrationsAsync()).ToArray();
        Assert.Equal(baseline, before.Last());
        Assert.Equal(3, original.Length);

        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1218_failure_group;
            CREATE ROLE wp1218_failure_member IN ROLE wp1218_failure_group;
            CREATE ROLE wp1218_catalog_only;
            GRANT USAGE ON SCHEMA cp6_oa_conn_v1 TO wp1218_failure_group,wp1218_catalog_only;
            GRANT SELECT, INSERT ON cp6_oa_conn_v1.result_applications TO wp1218_failure_group;
            GRANT SELECT ON cp6_oa_conn_v1.versions TO wp1218_catalog_only;
            ALTER DEFAULT PRIVILEGES IN SCHEMA cp6_oa_conn_v1 GRANT SELECT ON TABLES TO PUBLIC;
            """);
        await h.Db.GetService<IMigrator>().MigrateAsync(candidate);
        Assert.Equal(before.Append(candidate), await h.Db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(original, await FailureMigrationFacts(h, job.Id));
        foreach (var sample in original)
            output.WriteLine($"终态迁移保留原件 SHA-256 {Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sample)))}。");
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT NOT EXISTS (
                SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_oa_conn_v1'::regnamespace
                    AND c.relname IN ('result_assessments','failure_retry_attempts','terminal_failures','failure_applications','failure_outbox')
                    AND a.grantee IN (0,'wp1218_failure_member'::regrole,'wp1218_catalog_only'::regrole))
              AND has_table_privilege('wp1218_failure_group','cp6_oa_conn_v1.terminal_failures','SELECT')
              AND has_table_privilege('wp1218_failure_group','cp6_oa_conn_v1.terminal_failures','INSERT')
              AND has_table_privilege('wp1218_failure_member','cp6_oa_conn_v1.terminal_failures','SELECT')
              AND has_table_privilege('wp1218_failure_member','cp6_oa_conn_v1.terminal_failures','INSERT')
              AND NOT has_table_privilege('wp1218_catalog_only','cp6_oa_conn_v1.terminal_failures','SELECT') AS "Value"
            """).SingleAsync());
        await h.Db.Database.ExecuteSqlRawAsync("REVOKE wp1218_failure_group FROM wp1218_failure_member");
        Assert.False(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT has_table_privilege('wp1218_failure_member','cp6_oa_conn_v1.terminal_failures','SELECT') AS "Value"
            """).SingleAsync());
    }

    private static Task<string[]> FailureMigrationFacts(Harness h, Guid job) => h.Db.Database.SqlQuery<string>($"""
        SELECT sample AS "Value" FROM (
            SELECT '1:'||to_jsonb(a)::text AS sample FROM cp6_oa_conn_v1.dispatch_admissions a
            WHERE a.tenant_id={h.Tenant} AND a.environment_id={ScopeEnvironment} AND a.job_id={job}
            UNION ALL
            SELECT '2:'||to_jsonb(r)::text FROM cp6_oa_conn_v1.result_inbox r
            WHERE r.tenant_id={h.Tenant} AND r.environment_id={ScopeEnvironment} AND r.job_id={job}
            UNION ALL
            SELECT '3:'||to_jsonb(q)::text FROM cp6_oa_conn_v1.result_quarantine q
            WHERE q.tenant_id={h.Tenant} AND q.environment_id={ScopeEnvironment} AND q.job_id={job}
        ) facts ORDER BY sample
        """).ToArrayAsync();
}
