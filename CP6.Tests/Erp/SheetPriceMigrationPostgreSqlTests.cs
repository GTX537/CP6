using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Entity.DomainModels.Erp;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class SheetPriceMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP0405_forward_migration_preserves_both_legacy_originals_and_only_derived_group_rights()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261204010000_StockPostingSourcesV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        var day = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        db.SheetUnitPrices.Add(new SheetUnitPrice { BaseCd = "BPA", CustomerCd = "模拟", RevisionDate = day, UnitPrice = 1.2345m });
        db.SheetUnitPriceEstimates.Add(new SheetUnitPriceEstimate { BaseCd = "BPA", CustomerCd = "模拟", RevisionDate = day, UnitPrice = 2.3456m });
        await db.SaveChangesAsync();
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        async Task Sql(string sql) { await using var query = new NpgsqlCommand(sql, connection); await query.ExecuteNonQueryAsync(); }
        async Task<T> Scalar<T>(string sql) { await using var query = new NpgsqlCommand(sql, connection); return (T)(await query.ExecuteScalarAsync())!; }
        const string standard = """SELECT encode(sha256(convert_to(to_jsonb(p)::text,'UTF8')),'hex') FROM public."T_SheetUnitPrice" p""";
        const string estimate = """SELECT encode(sha256(convert_to(to_jsonb(p)::text,'UTF8')),'hex') FROM public."T_SheetUnitPriceEstimate" p""";
        var digests = new[] { await Scalar<string>(standard), await Scalar<string>(estimate) };
        Assert.All(digests, digest => Assert.Equal(64, digest.Length));
        var prefix = "sp_" + Guid.NewGuid().ToString("N")[..9];
        var writer = prefix + "_writer";
        var member = prefix + "_member";
        var reader = prefix + "_reader";
        var withoutSchema = prefix + "_without_schema";
        await Sql($"""
            CREATE ROLE {writer}; CREATE ROLE {member} LOGIN; CREATE ROLE {reader}; CREATE ROLE {withoutSchema};
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA public TO {writer},{reader};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {writer};
            GRANT SELECT,INSERT ON public."T_SheetUnitPrice",public."T_SheetUnitPriceEstimate" TO {writer},{withoutSchema};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {writer};
            GRANT SELECT ON public."T_SheetUnitPrice",public."T_SheetUnitPriceEstimate" TO {reader};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {member};
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(digests, new[] { await Scalar<string>(standard), await Scalar<string>(estimate) });
        await using (var verification = await db.Database.BeginTransactionAsync())
        {
            var schema = new SheetPricePublicationStoreV1(db, new EphemeralDataProtectionProvider());
            await schema.RequireWriteCatalog(default);
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_sheet_price_v1.versions DISABLE TRIGGER sheet_price_immutable");
            Assert.Equal("PRICE_WRITE_CATALOG_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                schema.RequireWriteCatalog(default))).Message);
            await verification.RollbackAsync();
        }
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS (SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                     WHERE n.oid='cp6_sheet_price_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT EXISTS (SELECT FROM pg_default_acl d CROSS JOIN LATERAL aclexplode(d.defaclacl) a
                     WHERE d.defaclnamespace='cp6_sheet_price_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                     WHERE c.relnamespace='cp6_sheet_price_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT has_schema_privilege('{withoutSchema}','cp6_sheet_price_v1','USAGE')
                AND has_table_privilege('{reader}','cp6_sheet_price_v1.versions','SELECT')
                AND NOT has_table_privilege('{reader}','cp6_sheet_price_v1.previews','SELECT')
                AND NOT has_table_privilege('{reader}','cp6_sheet_price_v1.consumed_previews','SELECT')
                AND NOT has_table_privilege('{reader}','cp6_sheet_price_v1.outbox','SELECT')
                AND NOT has_table_privilege('{reader}','cp6_main_owner_v1.operations','SELECT')
            """));
        await Sql($"SET ROLE {member}");
        await Sql("""
            INSERT INTO cp6_sheet_price_v1.previews(tenant_id,id,actor_id,expires_at,body)
                VALUES (gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),clock_timestamp(),'\x01');
            """);
        Assert.Equal(1L, await Scalar<long>("SELECT count(*) FROM cp6_sheet_price_v1.previews"));
        await Sql($"RESET ROLE; REVOKE {writer} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_sheet_price_v1.previews','SELECT')"));
    }
}
