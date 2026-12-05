using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Entity.DomainModels.Erp;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class EstimateSheetPriceMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP0406_forward_migration_retains_price_and_estimate_originals_and_derives_only_direct_group_acl()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261204161500_SheetPricePublicationV1");
        var tenant = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        var day = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        db.SheetUnitPrices.Add(new SheetUnitPrice
            { BaseCd = "BPA", CustomerCd = "模拟", RevisionDate = day, UnitPrice = 1.2345m });
        db.SheetUnitPriceEstimates.Add(new SheetUnitPriceEstimate
            { BaseCd = "BPA", CustomerCd = "模拟", RevisionDate = day, UnitPrice = 2.3456m });
        db.EstimateCalcs.Add(new EstimateCalc
            { QtnCalcNo = "SIM-WP0406", QtnCalcNoMain = 1, QtnCalcNoBranch = 1, QtnDate = day, EstimateUnitPrice = 11.234m });
        await db.SaveChangesAsync();
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        async Task Sql(string sql) { await using var query = new NpgsqlCommand(sql, connection); await query.ExecuteNonQueryAsync(); }
        async Task<T> Scalar<T>(string sql) { await using var query = new NpgsqlCommand(sql, connection); return (T)(await query.ExecuteScalarAsync())!; }
        async Task<string[]> Originals()
        {
            const string standard = """SELECT encode(sha256(convert_to(to_jsonb(p)::text,'UTF8')),'hex') FROM public."T_SheetUnitPrice" p""";
            const string estimate = """SELECT encode(sha256(convert_to(to_jsonb(p)::text,'UTF8')),'hex') FROM public."T_SheetUnitPriceEstimate" p""";
            const string run = """SELECT encode(sha256(convert_to(to_jsonb(p)::text,'UTF8')),'hex') FROM public."T_EstimateCalc" p""";
            return [await Scalar<string>(standard), await Scalar<string>(estimate), await Scalar<string>(run)];
        }
        var before = await Originals();

        var prefix = "ep_" + Guid.NewGuid().ToString("N")[..9];
        var writer = prefix + "_writer";
        var member = prefix + "_member";
        var versionReader = prefix + "_version";
        var withoutSchema = prefix + "_without_schema";
        await Sql($"""
            CREATE ROLE {writer}; CREATE ROLE {member} LOGIN;
            CREATE ROLE {versionReader}; CREATE ROLE {withoutSchema};
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_sheet_price_v1,cp6_main_owner_v1 TO {writer};
            GRANT USAGE ON SCHEMA cp6_sheet_price_v1 TO {versionReader};
            GRANT SELECT ON cp6_sheet_price_v1.versions TO {writer},{versionReader},{withoutSchema};
            GRANT INSERT ON cp6_sheet_price_v1.controls TO {writer};
            GRANT SELECT,INSERT ON public."T_EstimateCalc",cp6_main_owner_v1.operations TO {writer};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        await db.Database.MigrateAsync();

        Assert.Equal(before, await Originals());
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS (SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                     WHERE n.oid='cp6_estimate_price_v2'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                     WHERE c.relnamespace='cp6_estimate_price_v2'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT EXISTS (SELECT FROM pg_default_acl d CROSS JOIN LATERAL aclexplode(d.defaclacl) a
                     WHERE d.defaclnamespace='cp6_estimate_price_v2'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT EXISTS (SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                     WHERE p.pronamespace='cp6_estimate_price_v2'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
                AND NOT has_schema_privilege('{withoutSchema}','cp6_estimate_price_v2','USAGE')
                AND has_table_privilege('{versionReader}','cp6_estimate_price_v2.coverage_policies','SELECT')
                AND NOT has_table_privilege('{versionReader}','cp6_estimate_price_v2.source_bindings','SELECT')
                AND NOT has_table_privilege('{versionReader}','cp6_estimate_price_v2.estimate_drafts','SELECT')
                AND NOT has_table_privilege('{versionReader}','cp6_estimate_price_v2.notices','SELECT')
                AND NOT has_table_privilege('{versionReader}','cp6_main_owner_v1.operations','SELECT')
            """));

        await Sql($"SET ROLE {member}");
        Assert.Equal(0L, await Scalar<long>("SELECT count(*) FROM cp6_estimate_price_v2.coverage_policies"));
        await Sql("""
            INSERT INTO cp6_estimate_price_v2.notice_conflicts (tenant_id,event_id,body_digest,body)
                VALUES (gen_random_uuid(),gen_random_uuid(),encode(sha256(convert_to('SIMULATED','UTF8')),'hex'),
                    convert_to('SIMULATED','UTF8'))
            """);
        var draft = Guid.NewGuid();
        var creator = Guid.NewGuid();
        string AppendDraft(int revision) => $"""
            INSERT INTO cp6_estimate_price_v2.estimate_drafts(tenant_id,estimate_id,revision,creator,body)
            VALUES('{tenant}','{draft}',{revision},'{creator}',convert_to('SIMULATED','UTF8'))
            """;
        await Sql(AppendDraft(1));
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Assert.ThrowsAsync<PostgresException>(() => Sql(AppendDraft(3)))).SqlState);
        await Sql(AppendDraft(2));
        Assert.Equal(2L, await Scalar<long>("SELECT count(*) FROM cp6_estimate_price_v2.estimate_drafts"));
        Assert.Equal(0L, await Scalar<long>("SELECT count(*) FROM cp6_estimate_price_v2.source_bindings"));
        await Sql($"RESET ROLE; REVOKE {writer} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_estimate_price_v2.source_bindings','SELECT')"));
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_estimate_price_v2.estimate_drafts','SELECT')"));
        await Assert.ThrowsAsync<PostgresException>(() => Sql("DELETE FROM cp6_estimate_price_v2.estimate_drafts"));
        Assert.Equal(2L, await Scalar<long>("SELECT count(*) FROM cp6_estimate_price_v2.estimate_drafts"));

        await using var verification = await db.Database.BeginTransactionAsync();
        var store = new EstimateSheetPriceStoreV2(db);
        await store.RequireCatalog(default);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_estimate_price_v2.coverage_policies DISABLE TRIGGER est_price_coverage_fence");
        Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => store.RequireCatalog(default))).Message);
        await verification.RollbackAsync();
    }
}
