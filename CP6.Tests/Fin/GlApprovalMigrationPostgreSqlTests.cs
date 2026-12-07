using CP6.Core.Services.Common;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class GlApprovalMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP1115_forward_preserves_legacy_original_and_derives_GL_only_direct_ACL()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261206234040_CreditPolicyRegistryV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "GL 审批前滚隔离模拟", Enable = true });
        await db.SaveChangesAsync();
        var date = new DateTime(2026, 11, 1);
        var period = await SimulatedFiscalCalendar.PrepareAsync(db, date);
        db.JournalEntries.Add(new JournalEntry { TenantId = tenant, No = "SIMULATED-GL-APPROVAL-LEGACY", SourceDocNo = "模拟原凭证",
            PeriodId = period.Id, VoucherDate = date, Status = JournalStatus.Posted, MakerId = "隔离模拟制单" });
        await db.SaveChangesAsync();
        const string original = """
            SELECT encode(sha256(convert_to(coalesce(jsonb_agg(to_jsonb(j) ORDER BY j."Id")::text,'[]'),'UTF8')),'hex')
            FROM public."Fin_JournalEntry" j
            """;
        var before = await Scalar(original);

        var suffix = Guid.NewGuid().ToString("N")[..10];
        var group = "gl_approval_" + suffix;
        var member = "gl_approval_member_" + suffix;
        var versionReader = "gl_approval_version_" + suffix;
        var commandReader = "gl_approval_command_" + suffix;
        await Execute($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {versionReader}; CREATE ROLE {commandReader};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_fin_journal_v1 TO {group},{versionReader},{commandReader};
            GRANT SELECT ON cp6_fin_journal_v1.journal_revisions TO {group},{versionReader};
            GRANT SELECT,INSERT ON cp6_fin_journal_v1.commands TO {group},{commandReader};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Scalar(original));
        Assert.Equal(true, await Scalar($"""
            SELECT NOT EXISTS (SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.nspname LIKE 'cp6_gl_approval_%' AND a.grantee IN (0,'{member}'::regrole))
            AND NOT EXISTS (SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE n.nspname LIKE 'cp6_gl_approval_%' AND a.grantee IN (0,'{member}'::regrole))
            AND NOT EXISTS (SELECT FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace CROSS JOIN LATERAL aclexplode(p.proacl) a
                WHERE n.nspname LIKE 'cp6_gl_approval_%' AND a.grantee IN (0,'{member}'::regrole))
            AND has_table_privilege('{member}','cp6_gl_approval_application_v1.receipts','SELECT')
            AND has_table_privilege('{member}','cp6_gl_approval_application_v1.receipts','INSERT')
            AND NOT has_table_privilege('{versionReader}','cp6_gl_approval_application_v1.receipts','SELECT')
            AND NOT has_table_privilege('{commandReader}','cp6_gl_approval_application_v1.receipts','SELECT')
            """));
        await Execute($"SET ROLE {member}");
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_gl_approval_application_v1.receipts"));
        await Execute("INSERT INTO cp6_gl_approval_application_v1.receipts(environment_id) SELECT gen_random_uuid() WHERE false");
        await Execute("RESET ROLE");
        await Execute($"REVOKE {group} FROM {member}; SET ROLE {member}");
        var revoked = await Assert.ThrowsAsync<PostgresException>(() => Scalar("SELECT count(*) FROM cp6_gl_approval_application_v1.receipts"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, revoked.SqlState);
        await Execute("RESET ROLE");

        async Task<object?> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
