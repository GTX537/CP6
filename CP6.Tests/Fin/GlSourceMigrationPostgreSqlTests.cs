using System.Text.Json;
using CP6.Core.Persistence.Tenancy;
using CP6.Core.Services.Common;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Sys;
using CP6.Persistence.PostgreSql;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit.Abstractions;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class GlSourceMigrationPostgreSqlTests(TenantManagementPostgresFixture server, ITestOutputHelper output)
{
    [CurrentPermissionPostgresFact]
    public async Task WP1114_forward_derives_original_acl_and_preserves_legacy_voucher()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261206120000_ItemPlanningPolicyVersionsV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "前滚模拟租户", Enable = true });
        if (!await db.Sys_Menus.AnyAsync(menu => menu.MenuKey == "fin-journal"))
            db.Sys_Menus.Add(new Sys_Menu { MenuId = 32711, MenuKey = "fin-journal", MenuName = "模拟记账凭证", Enable = true });
        await db.SaveChangesAsync();
        var date = new DateTime(2026, 11, 1);
        var period = await SimulatedFiscalCalendar.PrepareAsync(db, date);
        db.JournalEntries.Add(new JournalEntry { TenantId = tenant, No = "SIMULATED-GL", SourceDocNo = "模拟原凭证",
            PeriodId = period.Id, VoucherDate = date, Status = JournalStatus.Posted, MakerId = "模拟制单" });
        await db.SaveChangesAsync();
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var group = "gl_original_" + suffix;
        var member = "gl_member_" + suffix;
        var policyReader = "gl_policy_" + suffix;
        var withoutUsage = "gl_no_schema_" + suffix;
        await Execute($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {policyReader}; CREATE ROLE {withoutUsage};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_fin_policy_v1 TO {policyReader};
            GRANT SELECT ON cp6_fin_policy_v1.versions TO {policyReader}, {withoutUsage};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {group};
            GRANT SELECT, INSERT ON cp6_main_owner_v1.operations TO {group};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT, INSERT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        const string oldDigest = """
            SELECT encode(sha256(convert_to(coalesce(jsonb_agg(to_jsonb(j) ORDER BY j."Id")::text,'[]'),'UTF8')),'hex')
            FROM public."Fin_JournalEntry" j
            """;
        var before = await Scalar(oldDigest);
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Scalar(oldDigest));
        var newerTenant = Guid.NewGuid();
        db.Sys_Tenants.Add(new Sys_Tenant { Id = newerTenant, TenantCode = newerTenant.ToString("N"), TenantName = "新装模拟租户", Enable = true });
        await db.SaveChangesAsync();
        GlJournalPermissionSeedV1.EnsureDeclared(db);
        GlJournalPermissionSeedV1.EnsureDeclared(db);
        Assert.Equal(4L, await Scalar($"""
            SELECT count(*) FROM public."Sys_MenuAction" a JOIN public."Sys_Menus" m USING ("MenuId")
            WHERE m."MenuKey"='fin-journal' AND a."TenantId" IN ('{tenant}','{newerTenant}')
                AND a."ActionCode" IN ('prepare','revise')
            """));
        Assert.Equal(0L, await Scalar($"""
            SELECT count(*) FROM public."Sys_RoleAction" a JOIN public."Sys_Menus" m USING ("MenuId")
            WHERE m."MenuKey"='fin-journal' AND a."TenantId" IN ('{tenant}','{newerTenant}')
                AND a."ActionCode" IN ('prepare','revise')
            """));
        Assert.Equal(true, await Scalar($"""
            SELECT NOT EXISTS(
                SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.oid=to_regnamespace('cp6_fin_journal_v1') AND a.grantee IN (0,'{member}'::regrole)
            ) AND NOT EXISTS (
                SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace=to_regnamespace('cp6_fin_journal_v1') AND a.grantee IN (0,'{member}'::regrole)
            ) AND NOT EXISTS (
                SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                WHERE p.pronamespace=to_regnamespace('cp6_fin_journal_v1') AND a.grantee IN (0,'{member}'::regrole)
            ) AND has_table_privilege('{member}',to_regclass('cp6_fin_journal_v1.commands'),'SELECT,INSERT')
              AND NOT has_table_privilege('{policyReader}',to_regclass('cp6_fin_journal_v1.commands'),'SELECT')
              AND NOT has_schema_privilege('{withoutUsage}',to_regnamespace('cp6_fin_journal_v1'),'USAGE')
            """));
        var ledger = Guid.NewGuid();
        await Execute($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ('{tenant}','{ledger}','ACL-SIMULATED','REAL','ACL-SIMULATED','ACL-SIMULATED','CNY','2026-11-01');
            BEGIN; SET LOCAL ROLE {member};
            INSERT INTO cp6_fin_journal_v1.inbox(tenant_id,ledger_id,producer,transport_id,actor_id,digest,original)
            VALUES ('{tenant}','{ledger}','Finance Costing',gen_random_uuid(),gen_random_uuid(),repeat('a',64),decode('abcd','hex'));
            """);
        Assert.Equal(1L, await Scalar("SELECT count(*) FROM cp6_fin_journal_v1.inbox"));
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_fin_journal_v1.commands"));
        await Execute($"ROLLBACK; REVOKE {group} FROM {member}");
        Assert.Equal(false, await Scalar($"SELECT has_table_privilege('{member}','cp6_fin_journal_v1.commands','SELECT')"));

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
    public async Task WP1114_core_catalog_projection_recovers_predecessor_fingerprint()
    {
        const string predecessor = "20261206120000_ItemPlanningPolicyVersionsV1";
        const string migration = "20261206140000_GlSourceApplicationV1";
        const string journalSchema = "cp6_fin_journal_v1";
        var database = await server.CreateIsolatedDatabaseAsync(predecessor);
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = Guid.NewGuid() });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var (before, predecessorFingerprint) = await ReadCatalogAsync();
        await db.GetService<IMigrator>().MigrateAsync(migration);
        var (after, currentFingerprint) = await ReadCatalogAsync();

        var projected = JsonSerializer.SerializeToElement(new
        {
            migrations = after.GetProperty("migrations").EnumerateArray().Where(id => id.GetString() != migration),
            functions = after.GetProperty("functions").EnumerateArray()
                .Where(function => function.GetProperty("schema").GetString() != journalSchema),
            triggers = after.GetProperty("triggers").EnumerateArray()
                .Where(trigger => trigger.GetProperty("schema").GetString() != journalSchema
                    && !(trigger.GetProperty("schema").GetString() == "public"
                        && trigger.GetProperty("table").GetString() == "Fin_JournalEntry"
                        && trigger.GetProperty("name").GetString() == "gl_native_journal_guard"))
        });
        Assert.Null(IdentityDirectoryCoreCatalogV1.DescribeDifference(before, projected));
        output.WriteLine($"GL 迁移前目录摘要 {predecessorFingerprint}，迁移后目录摘要 {currentFingerprint}，投影无差异。");
        Assert.Equal("38a79496ef3a1c7e519315b554dcb8b7537db1941fdb3261ceec0e0c8b1a4bc4", predecessorFingerprint);
        Assert.Equal("338df21b3a11afdfa45c05866f60973bd14e4572c4aadb4babf342ed9af499ce", currentFingerprint);

        async Task<(JsonElement Catalog, string? LegacyFingerprint)> ReadCatalogAsync()
        {
            await using var transaction = await connection.BeginTransactionAsync();
            return await IdentityDirectoryCoreCatalogV1.ReadAsync(connection, transaction, default, measureLegacy: true)
                ?? throw new InvalidOperationException("隔离库缺少 Core 迁移目录。");
        }
    }
}
