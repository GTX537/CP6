using CP6.Core.Services.Common;
using CP6.Entity.DomainModels.Erp;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class CreditPolicyMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP1107_booking_forward_preserves_sources_and_never_grants_inherited_rights_directly()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261216150000_BudgetApprovalV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        db.Sys_Tenants.Add(new() { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "隔离模拟预留迁移" });
        await db.SaveChangesAsync();
        db.BusinessPartners.Add(new() { BpCd = "SIM-BOOK", BpName = "模拟信用原件", BaseCd = "SIM", CreditLimit = 100 });
        await db.SaveChangesAsync();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var full = "booking_group_" + suffix;
        var member = "booking_member_" + suffix;
        var master = "booking_master_" + suffix;
        var ledger = Guid.NewGuid();
        var bp = Guid.NewGuid();
        await Query($"""
            CREATE ROLE {full}; CREATE ROLE {member} LOGIN; CREATE ROLE {master};
            GRANT {full} TO {member};
            GRANT USAGE ON SCHEMA cp6_fin_credit_v1,cp6_main_owner_v1 TO {full},{master};
            GRANT EXECUTE ON FUNCTION cp6_fin_credit_v1.runtime_tenant() TO {full};
            GRANT SELECT ON cp6_fin_credit_v1.exposure_directories TO {full},{master};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {full};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT,UPDATE ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ('{tenant}','{ledger}','SIM-ACL','REAL','SIM-LE','SIM-GL','CNY','2026-11-01');
            INSERT INTO cp6_fin_credit_v1.scope_roots(tenant_id,ledger_id,binding_id,source_digest,source,target)
            VALUES ('{tenant}','{ledger}','{Guid.NewGuid()}',sha256('SIM'::bytea),'SIM'::bytea,'SIM'::bytea);
            """);
        const string originals = """
            SELECT jsonb_agg(encode(sha256(convert_to(original,'UTF8')),'hex') ORDER BY original)::text
            FROM (SELECT to_jsonb(t)::text original FROM public."T_WebBusinessPartner" t
                UNION ALL SELECT to_jsonb(t)::text FROM cp6_bp_finance_ref_v1.versions t
                UNION ALL SELECT to_jsonb(t)::text FROM cp6_fin_credit_v1.scope_roots t
                UNION ALL SELECT to_jsonb(t)::text FROM cp6_fin_credit_v1.exposure_directories t
                UNION ALL SELECT to_jsonb(t)::text FROM cp6_main_owner_v1.operations t) sources
            """;
        var before = await Query(originals);
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Query(originals));
        Assert.Equal(true, await Query($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_fin_credit_v1'::regnamespace AND c.relname IN ('booking_events','booking_outbox','writer_epochs')
                  AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                WHERE p.pronamespace='cp6_fin_credit_v1'::regnamespace AND p.proname IN ('capture_booking','fence_legacy')
                  AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole))
            """));
        await Query($"BEGIN; SET LOCAL ROLE {member}");
        Assert.Equal(1L, await Query($"""
            INSERT INTO cp6_fin_credit_v1.booking_events(tenant_id,ledger_id,partner_id,revision,operation_id,actor_id,kind,body,digest)
            VALUES ('{tenant}','{ledger}','{bp}',1,'{Guid.NewGuid()}','{Guid.NewGuid()}','ADMIN','SIM'::bytea,sha256('SIM'::bytea));
            SELECT count(*) FROM cp6_fin_credit_v1.booking_events
            """));
        await Query($"ROLLBACK; REVOKE {full} FROM {member}");
        Assert.Equal(false, await Query($"SELECT has_table_privilege('{member}','cp6_fin_credit_v1.booking_events','SELECT,INSERT')"));

        async Task<object?> Query(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1106_exposure_forward_migration_preserves_originals_and_uses_direct_owner_acl()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261207020000_SalesOrderDraftV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        db.Sys_Tenants.Add(new() { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "隔离模拟敞口迁移" });
        db.BusinessPartners.Add(new() { BpCd = "SIM-CREDIT", BpName = "隔离模拟伙伴", BaseCd = "SIM", CreditLimit = 30 });
        await db.SaveChangesAsync();

        const string originals = """
            SELECT jsonb_build_array(
                (SELECT jsonb_agg(encode(sha256(convert_to(to_jsonb(x)::text,'UTF8')),'hex') ORDER BY x."Id")
                    FROM public."T_WebBusinessPartner" x),
                (SELECT jsonb_agg(encode(sha256(convert_to(to_jsonb(x)::text,'UTF8')),'hex') ORDER BY x.tenant_id,x.owner,x.source_id,x.version)
                    FROM cp6_bp_finance_ref_v1.versions x)
            )::text
            """;
        var before = await Scalar(originals);
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var full = "exposure_full_" + suffix;
        var member = "exposure_member_" + suffix;
        var policy = "exposure_policy_" + suffix;
        var noUsage = "exposure_no_usage_" + suffix;
        await Execute($"""
            CREATE ROLE {full}; CREATE ROLE {member} LOGIN; CREATE ROLE {policy}; CREATE ROLE {noUsage};
            GRANT {full} TO {member};
            GRANT USAGE ON SCHEMA cp6_fin_credit_v1 TO {full},{policy},{noUsage};
            GRANT EXECUTE ON FUNCTION cp6_fin_credit_v1.runtime_tenant() TO {full},{policy},{noUsage};
            GRANT USAGE ON SCHEMA cp6_sales_order_source_v1,cp6_main_owner_v1 TO {full},{noUsage};
            GRANT USAGE ON SCHEMA cp6_fin_ar_source_v1 TO {full};
            GRANT SELECT ON cp6_fin_credit_v1.authority_evidence TO {full},{policy},{noUsage};
            GRANT SELECT ON cp6_sales_order_source_v1.confirmed_scopes,cp6_fin_ar_source_v1.facts,cp6_main_owner_v1.operations
                TO {full},{noUsage};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Scalar(originals));
        Assert.Equal(true, await Scalar($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.oid='cp6_fin_credit_v1.exposure_directories'::regclass AND a.grantee IN (0,'{member}'::regrole))
                AND NOT EXISTS(SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                    WHERE p.oid='cp6_fin_credit_v1.capture_exposure_directory()'::regprocedure AND a.grantee IN (0,'{member}'::regrole))
                AND has_table_privilege('{member}','cp6_fin_credit_v1.exposure_directories','SELECT')
                AND NOT has_table_privilege('{member}','cp6_fin_credit_v1.exposure_directories','INSERT')
                AND NOT has_table_privilege('{policy}','cp6_fin_credit_v1.exposure_directories','SELECT')
                AND NOT has_table_privilege('{noUsage}','cp6_fin_credit_v1.exposure_directories','SELECT')
            """));
        await Execute($"BEGIN; SET LOCAL ROLE {member}");
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_fin_credit_v1.exposure_directories"));
        await Execute($"ROLLBACK; REVOKE {full} FROM {member}");
        Assert.Equal(false, await Scalar($"SELECT has_table_privilege('{member}','cp6_fin_credit_v1.exposure_directories','SELECT')"));

        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        async Task<object?> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1105_forward_migration_preserves_legacy_limit_bytes_and_uses_direct_acl()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261206205000_ArSourcePublicationV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "隔离模拟迁移" });
        await db.SaveChangesAsync();
        db.BusinessPartners.AddRange(
            new BusinessPartner { BpCd = "SIM-NULL", BpName = "未配置额度", BaseCd = "SIM", CreditLimit = null },
            new BusinessPartner { BpCd = "SIM-ZERO", BpName = "观察零额度", BaseCd = "SIM", CreditLimit = 0 },
            new BusinessPartner { BpCd = "SIM-POSITIVE", BpName = "原额度观察", BaseCd = "SIM", CreditLimit = 123456.78m });
        await db.SaveChangesAsync();

        // 沿用旧表触发器生成三份观察原件，再逐份比较前滚前后的摘要。
        Assert.Equal(3L, await Scalar($"""
            SELECT count(*) FROM cp6_bp_finance_ref_v1.versions
            WHERE tenant_id='{tenant}' AND owner='Main.Erp.BusinessPartner.CreditLimit.v1'
            """));
        const string legacy = """
            SELECT jsonb_build_array(
                (SELECT jsonb_agg(encode(sha256(convert_to(to_jsonb(b)::text,'UTF8')),'hex') ORDER BY b."Id")
                    FROM public."T_WebBusinessPartner" b),
                (SELECT jsonb_agg(encode(sha256(convert_to(to_jsonb(v)::text,'UTF8')),'hex') ORDER BY v.tenant_id,v.owner,v.source_id,v.version)
                    FROM cp6_bp_finance_ref_v1.versions v)
            )::text
            """;
        var before = await Scalar(legacy);
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var full = "credit_full_" + suffix;
        var member = "credit_member_" + suffix;
        var policy = "credit_policy_" + suffix;
        var noUsage = "credit_nousage_" + suffix;
        var partial = "credit_partial_" + suffix;
        await Execute($"""
            CREATE ROLE {full}; CREATE ROLE {member} LOGIN; CREATE ROLE {policy}; CREATE ROLE {noUsage}; CREATE ROLE {partial};
            GRANT {full} TO {member};
            GRANT USAGE ON SCHEMA cp6_fin_mfg_v1 TO {full},{policy};
            GRANT SELECT ON cp6_fin_mfg_v1.ledgers,cp6_fin_mfg_v1.members,public."T_WebBusinessPartner" TO {full},{policy},{noUsage};
            GRANT SELECT ON public."T_WebBusinessPartner" TO {partial};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {full};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {full};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT,UPDATE ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SEQUENCES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Scalar(legacy));
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_fin_credit_v1.policies"));
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_fin_credit_v1.scope_bindings"));
        Assert.Equal(true, await Scalar($"""
            SELECT NOT EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                 WHERE n.oid='cp6_fin_credit_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    WHERE c.relnamespace='cp6_fin_credit_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT EXISTS(SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                    WHERE p.pronamespace='cp6_fin_credit_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND has_table_privilege('{policy}','cp6_fin_credit_v1.policies','SELECT')
                AND NOT has_table_privilege('{policy}','cp6_fin_credit_v1.binding_uses','SELECT')
                AND NOT has_table_privilege('{policy}','cp6_fin_credit_v1.reference_bindings','SELECT')
                AND NOT has_table_privilege('{policy}','cp6_fin_credit_v1.scope_bindings','INSERT')
                AND NOT has_schema_privilege('{noUsage}','cp6_fin_credit_v1','USAGE')
                AND NOT has_schema_privilege('{partial}','cp6_fin_credit_v1','USAGE')
                AND has_table_privilege('{member}','cp6_fin_credit_v1.binding_uses','INSERT')
            """));

        var ledger = Guid.NewGuid();
        var scope = Guid.NewGuid();
        var reference = Guid.NewGuid();
        var actor = Guid.NewGuid();
        // 此组仅检验数据库角色。登记内容为隔离 ACL 探针，业务合同由独立用例核实。
        await Execute($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ('{tenant}','{ledger}','SIM-ACL','REAL','SIM-LE','SIM-GL','CNY','2026-11-01');
            INSERT INTO cp6_fin_credit_v1.scope_roots(tenant_id,ledger_id,binding_id,source_digest,source,target)
            VALUES ('{tenant}','{ledger}','{scope}',sha256('SIM-ACL-SOURCE'::bytea),'SIM-ACL-SOURCE'::bytea,'SIM-ACL-TARGET'::bytea);
            INSERT INTO cp6_fin_credit_v1.scope_bindings
                (tenant_id,ledger_id,binding_id,revision,state,valid_from,digest,original,registered_by)
            VALUES ('{tenant}','{ledger}','{scope}',1,'ACTIVE','2026-11-01T00:00:00Z',repeat('a',64),'SIM-ACL-SCOPE'::bytea,'{actor}');
            INSERT INTO cp6_fin_credit_v1.reference_bindings
                (tenant_id,ledger_id,scope_revision,scope_digest,binding_id,revision,digest,source_ref,source_hash,original_wire,wire_hash,
                 consumer,consumer_rule,adapter_id,adapter_version,adapter_purpose,original,registered_by)
            VALUES ('{tenant}','{ledger}',1,repeat('a',64),'{reference}',1,repeat('b',64),'SIM-ACL-REF'::bytea,
                sha256('SIM-ACL-REF'::bytea),'SIM-ACL-REF'::bytea,sha256('SIM-ACL-REF'::bytea),'SIM-CONSUMER','SIM-ACL-RULE'::bytea,'SIM-ADAPTER','1',
                'IDENTITY_ADAPTATION_ONLY','SIM-ACL-REF'::bytea,'{actor}');
            """);
        await Execute($"BEGIN; SET LOCAL ROLE {member}");
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_fin_credit_v1.binding_uses"));
        await Execute($"""
            INSERT INTO cp6_fin_credit_v1.binding_uses
                (tenant_id,ledger_id,operation_key,scope_revision,ref_id,ref_revision,ref_digest,actor_id,request,original)
            VALUES ('{tenant}','{ledger}','SIM-ACL-USE'::bytea,1,'{reference}',1,repeat('b',64),'{actor}',
                'SIM-ACL-REQUEST'::bytea,'SIM-ACL-RESULT'::bytea)
            """);
        Assert.Equal(1L, await Scalar("SELECT count(*) FROM cp6_fin_credit_v1.binding_uses"));
        await Execute($"ROLLBACK; REVOKE {full} FROM {member}");
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_fin_credit_v1.binding_uses"));
        Assert.Equal(false, await Scalar($"SELECT has_table_privilege('{member}','cp6_fin_credit_v1.binding_uses','SELECT')"));
        Assert.Equal(false, await Scalar($"SELECT has_table_privilege('{member}','cp6_fin_credit_v1.binding_uses','INSERT')"));

        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        async Task<object?> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
    }
}
