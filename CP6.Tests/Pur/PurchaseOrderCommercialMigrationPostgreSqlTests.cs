using CP6.Core.Services.Common;
using CP6.Entity.DomainModels.Pur;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Pur;

[Collection("TenantManagementPostgres")]
public sealed class PurchaseOrderCommercialMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task Forward_preserves_each_old_order_and_exact_eight_place_quantity_and_derives_only_direct_grants()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261203070000_QualityFinalGateV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        db.PurchaseOrders.Add(new PurchaseOrder
        {
            PoNo = "PO-SIM-OLD",
            SupplierId = "模拟",
            OrderDate = new DateTime(2026, 12, 1),
            Status = PoStatus.Confirmed,
            Lines = [new() { PoNo = "PO-SIM-OLD", LineNo = 1, ItemId = "历史物料", Qty = 1.12345678m, UnitPrice = 23.4567m }]
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        async Task Sql(string sql) { await using var cmd = new NpgsqlCommand(sql, connection); await cmd.ExecuteNonQueryAsync(); }
        async Task<string> Scalar(string sql) { await using var cmd = new NpgsqlCommand(sql, connection); return Convert.ToString(await cmd.ExecuteScalarAsync())!; }
        const string header = """SELECT encode(sha256(convert_to(to_jsonb(p)::text,'UTF8')),'hex') FROM public."Pur_PurchaseOrder" p WHERE p."PoNo"='PO-SIM-OLD'""";
        const string line = """SELECT encode(sha256(convert_to(to_jsonb(p)::text,'UTF8')),'hex') FROM public."Pur_PurchaseOrderLine" p WHERE p."PoNo"='PO-SIM-OLD'""";
        var before = new[] { await Scalar(header), await Scalar(line) };
        Assert.All(before, hash => Assert.Equal(64, hash.Length));
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var business = "po_b_" + suffix;
        var member = "po_m_" + suffix;
        var incomplete = "po_i_" + suffix;
        var noUsage = "po_n_" + suffix;
        await Sql($"""
            CREATE ROLE {business}; CREATE ROLE {member} LOGIN; CREATE ROLE {incomplete}; CREATE ROLE {noUsage};
            GRANT {business} TO {member};
            GRANT USAGE ON SCHEMA cp6_rfq_v1,cp6_main_owner_v1 TO {business};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {noUsage};
            GRANT SELECT,INSERT ON public."Pur_PurchaseOrder",public."Pur_PurchaseOrderLine",cp6_main_owner_v1.operations TO {business},{noUsage};
            GRANT SELECT ON cp6_main_owner_v1.pr_claims,cp6_rfq_v1.records TO {business},{noUsage};
            GRANT SELECT ON public."Pur_PurchaseOrder" TO {incomplete};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        await db.Database.MigrateAsync();
        await CP6.Core.Services.Pur.PurchaseOrderCommercialOwner.RequireWriteCatalog(db, default);
        await using (var verification = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_po_v1.events DISABLE TRIGGER po_immutable");
            var blocked = await Assert.ThrowsAsync<CP6.Core.Services.Erp.OrderPriceCorrectionException>(() =>
                CP6.Core.Services.Pur.PurchaseOrderCommercialOwner.RequireWriteCatalog(db, default));
            Assert.Equal("PO_WRITE_CATALOG_UNPROVEN", blocked.Message);
            await verification.RollbackAsync();
        }
        Assert.Equal(before, new[] { await Scalar(header), await Scalar(line) });
        Assert.Equal(1.12345678m, (await db.PurchaseOrderLines.AsNoTracking().SingleAsync()).Qty);
        Assert.Equal("0", await Scalar("SELECT count(*) FROM cp6_po_v1.orders"));
        Assert.Equal("True", await Scalar($"""
            SELECT NOT EXISTS(SELECT FROM pg_namespace s CROSS JOIN LATERAL aclexplode(s.nspacl) x
                WHERE s.oid='cp6_po_v1'::regnamespace AND x.grantee IN (0,'{member}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_default_acl a CROSS JOIN LATERAL aclexplode(a.defaclacl) x
                WHERE a.defaclnamespace='cp6_po_v1'::regnamespace AND x.grantee IN (0,'{member}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) x
                WHERE c.relnamespace='cp6_po_v1'::regnamespace AND x.grantee IN (0,'{member}'::regrole))
            AND NOT EXISTS(SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) x
                WHERE p.pronamespace='cp6_po_v1'::regnamespace AND x.grantee IN (0,'{member}'::regrole))
            AND NOT has_table_privilege('{incomplete}','cp6_po_v1.commands','SELECT')
            AND NOT has_table_privilege('{noUsage}','cp6_po_v1.orders','INSERT')
            """));
        await Sql($"SET ROLE {member}");
        Assert.Equal("True", await Scalar("""
            SELECT has_schema_privilege('cp6_po_v1','USAGE') AND has_table_privilege('cp6_po_v1.revisions','INSERT')
              AND has_table_privilege('cp6_po_v1.commands','SELECT') AND NOT has_table_privilege('cp6_po_v1.evidence','INSERT')
            """));
        await Sql($"RESET ROLE; REVOKE {business} FROM {member}");
        Assert.Equal("False", await Scalar($"SELECT has_table_privilege('{member}','cp6_po_v1.revisions','INSERT')"));
    }
}
