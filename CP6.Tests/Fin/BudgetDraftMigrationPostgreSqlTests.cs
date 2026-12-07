using CP6.Core.Services.Common;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class BudgetDraftMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP1112_forward_preserves_legacy_rows_and_derives_only_direct_original_grants()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261206205000_ArSourcePublicationV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "SIMULATED 前滚租户", Enable = true });
        var legacy = new Budget { FiscalYear = 2027, Name = "SIMULATED 历史预算", No = "SIM-2027" };
        db.Budgets.Add(legacy);
        await db.SaveChangesAsync();
        var legacyVersion = new BudgetVersion { Name = "SIMULATED 旧版本", BudgetId = legacy.Id, VersionNo = 1 };
        db.BudgetVersions.Add(legacyVersion);
        await db.SaveChangesAsync();

        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var group = "budget_original_" + suffix;
        var member = "budget_member_" + suffix;
        var versionsOnly = "budget_version_" + suffix;
        var noUsage = "budget_no_usage_" + suffix;
        await Execute($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {versionsOnly}; CREATE ROLE {noUsage};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1 TO {group};
            GRANT SELECT, INSERT, UPDATE ON public."Fin_Budget",public."Fin_BudgetVersion" TO {group};
            GRANT SELECT, INSERT ON public."Fin_BudgetLine",public."Fin_BudgetLinePeriod",cp6_main_owner_v1.operations TO {group};
            GRANT SELECT ON public."Fin_BudgetVersion" TO {versionsOnly};
            GRANT SELECT ON cp6_main_owner_v1.operations,public."Fin_BudgetLinePeriod" TO {noUsage};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT, INSERT, UPDATE ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        var before = await LegacyHashes();
        await db.Database.MigrateAsync();
        Assert.Equal(before, await LegacyHashes());
        Assert.True((bool)(await Scalar($"""
            SELECT NOT EXISTS (
                SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                  WHERE n.oid='cp6_fin_budget_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole)
            ) AND NOT EXISTS (
                SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                  WHERE c.relnamespace='cp6_fin_budget_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole)
            ) AND NOT EXISTS (
                SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                  WHERE p.pronamespace='cp6_fin_budget_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole)
            ) AND has_table_privilege('{member}','cp6_fin_budget_v1.originals','SELECT,INSERT')
              AND has_column_privilege('{member}','cp6_fin_budget_v1.roots','last_version','UPDATE')
              AND NOT has_column_privilege('{member}','cp6_fin_budget_v1.roots','calendar_id','UPDATE')
              AND NOT has_table_privilege('{versionsOnly}','cp6_fin_budget_v1.originals','SELECT')
              AND NOT has_schema_privilege('{noUsage}','cp6_fin_budget_v1','USAGE')
            """))!);
        var ledger = Guid.NewGuid();
        await Execute($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ('{tenant}','{ledger}','SIMULATED','REAL','SIMULATED','SIMULATED','CNY','2027-01-01');
            BEGIN;
            SET LOCAL ROLE {member};
            INSERT INTO cp6_fin_budget_v1.roots(tenant_id,ledger_id,id,calendar_id,fiscal_year,name,currency)
            VALUES ('{tenant}','{ledger}',gen_random_uuid(),gen_random_uuid(),2028,'SIMULATED','CNY');
            UPDATE cp6_fin_budget_v1.roots SET last_version=1 WHERE tenant_id='{tenant}';
            """);
        Assert.Equal(1, await Scalar("SELECT last_version FROM cp6_fin_budget_v1.roots"));
        await Execute($"ROLLBACK; REVOKE {group} FROM {member}");
        Assert.Equal(false, await Scalar($"SELECT has_table_privilege('{member}','cp6_fin_budget_v1.originals','SELECT')"));

        async Task<string[]> LegacyHashes()
        {
            var hashes = new List<string>();
            foreach (var table in new[] { "Fin_Budget", "Fin_BudgetVersion", "Fin_BudgetLine", "Fin_BudgetLinePeriod" })
                hashes.Add((string)(await Scalar($"""
                    SELECT encode(sha256(convert_to(coalesce(jsonb_agg(to_jsonb(t) ORDER BY t."Id")::text,'[]'),'UTF8')),'hex')
                    FROM public."{table}" t
                    """))!);
            return hashes.ToArray();
        }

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
