using CP6.Core.Services.Common;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class ArSourceMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP1162_acl_derives_direct_original_read_and_writer_grants_and_revokes_member_access()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261206140000_GlSourceApplicationV1");
        var tenant = Guid.NewGuid();
        var ledger = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "隔离授权模拟租户" });
        await db.SaveChangesAsync();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var group = "ar_all_" + suffix;
        var member = "ar_member_" + suffix;
        var partial = "ar_partial_" + suffix;
        var noUsage = "ar_no_usage_" + suffix;

        await Execute($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {partial}; CREATE ROLE {noUsage};
            GRANT {group} TO {member};
            GRANT SELECT ON public."Fin_ArInvoice",public."Fin_ArInvoiceLine",public."Fin_ArSettlement",public."Fin_Receipt"
                TO {group},{noUsage};
            GRANT SELECT ON public."Fin_ArInvoice" TO {partial};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {group};
            GRANT INSERT ON cp6_main_owner_v1.operations TO {group},{noUsage};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(true, await Scalar($"""
            SELECT NOT EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.oid='cp6_fin_ar_source_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_fin_ar_source_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                WHERE p.pronamespace='cp6_fin_ar_source_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
            AND NOT has_schema_privilege('{partial}','cp6_fin_ar_source_v1','USAGE')
            AND has_table_privilege('{noUsage}','cp6_fin_ar_source_v1.facts','SELECT')
            AND NOT has_table_privilege('{noUsage}','cp6_fin_ar_source_v1.publications','INSERT')
            AND NOT has_table_privilege('{member}','cp6_fin_ar_source_v1.certificates','INSERT')
            AND NOT has_table_privilege('{member}','cp6_fin_ar_source_v1.legacy_mappings','INSERT')
            """));
        await Execute($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ('{tenant}','{ledger}','SIMULATED-ACL','REAL','SIMULATED','SIMULATED','CNY','2026-11-01');
            BEGIN; SET LOCAL ROLE {member};
            """);
        var original = "SIMULATED: receipt accounting original"u8.ToArray();
        var factId = Guid.NewGuid();
        var fact = new ArSourceFactV1(factId, "D25", new("Finance AR", factId, 1, "D25", GlSourceWireV1.Hash(original)),
            Guid.NewGuid(), "SIMULATED", "CNY", "CNY", new(2026, 11, 1), 10, 10, original, []);
        var json = JsonSerializer.Serialize(new ArSourceBatchV1([fact], [], []), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO cp6_fin_ar_source_v1.publications(tenant_id,ledger_id,id,payload)
            VALUES (@tenant,@ledger,@id,@payload::jsonb)
            """, connection))
        {
            insert.Parameters.AddWithValue("tenant", tenant);
            insert.Parameters.AddWithValue("ledger", ledger);
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            insert.Parameters.AddWithValue("payload", json);
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        }
        Assert.Equal(1L, await Scalar("SELECT count(*) FROM cp6_fin_ar_source_v1.facts"));
        await Execute($"ROLLBACK; REVOKE {group} FROM {member}");
        Assert.Equal(false, await Scalar($"SELECT has_table_privilege('{member}','cp6_fin_ar_source_v1.facts','SELECT')"));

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
    public async Task WP1162_forward_preserves_legacy_and_records_new_writer_activity_without_facts()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261206140000_GlSourceApplicationV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "隔离模拟租户", Enable = true });
        var invoice = new ArInvoice
        {
            Id = Guid.NewGuid(), TenantId = tenant, No = "SIMULATED-AR-LEGACY", CustomerId = "SIMULATED",
            InvoiceDate = new DateTime(2026, 11, 1), DueDate = new DateTime(2026, 12, 1),
            CurrencyCd = "CNY", GrossAmount = 100, Status = ArInvoiceStatus.Posted, Creator = "模拟制单",
        };
        db.ArInvoices.Add(invoice);
        await db.SaveChangesAsync();

        const string legacy = """
            SELECT encode(sha256(convert_to(jsonb_build_array(
              (SELECT jsonb_agg(to_jsonb(i) ORDER BY i."Id") FROM public."Fin_ArInvoice" i),
              (SELECT jsonb_agg(to_jsonb(i) ORDER BY i."Id") FROM public."Fin_ArInvoiceLine" i),
              (SELECT jsonb_agg(to_jsonb(r) ORDER BY r."Id") FROM public."Fin_Receipt" r),
              (SELECT jsonb_agg(to_jsonb(s) ORDER BY s."Id") FROM public."Fin_ArSettlement" s))::text,'UTF8')),'hex')
            """;
        var before = await Scalar(legacy);
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Scalar(legacy));
        Assert.True((bool)(await Scalar("SELECT to_regclass('cp6_fin_ar_source_v1.facts') IS NOT NULL"))!);
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_fin_ar_source_v1.facts"));
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_fin_ar_source_v1.legacy_activity"));

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            invoice.Status = ArInvoiceStatus.Reversed;
            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }
        Assert.Equal(before, await Scalar(legacy));
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_fin_ar_source_v1.legacy_activity"));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Fin_ArInvoice" SET "SettledAmount"=10 WHERE "Id"={invoice.Id}
            """);
        Assert.Equal(invoice.Id, await Scalar("SELECT original_id FROM cp6_fin_ar_source_v1.legacy_activity"));
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM cp6_fin_ar_source_v1.facts"));

        async Task<object?> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
    }
}
