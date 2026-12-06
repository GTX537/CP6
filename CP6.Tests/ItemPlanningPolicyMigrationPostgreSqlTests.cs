using System.Text.Json;
using CP6.Core.Persistence.Tenancy;
using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests;

[Collection("TenantManagementPostgres")]
public sealed class ItemPlanningPolicyMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    private const string Baseline = "20261205195000_EstimateFullDraftV2";
    private const string Migration = "20261206120000_ItemPlanningPolicyVersionsV1";
    private const string BaselineFingerprint = "1142d357c7fcb5202ae812741dca98c10fb7b8fac52bec4ae617c933fa0d6fdc";

    [CurrentPermissionPostgresFact]
    public async Task ItemPlanningPolicy_forward_migration_preserves_originals_and_direct_role_acl_and_projects_old_fingerprint()
    {
        var isolated = await server.CreateIsolatedDatabaseAsync(Baseline);
        await using var db = server.ContextForDatabase(isolated, new TenantContext { CurrentTenantId = Guid.NewGuid() });
        db.ItemPlanningPolicies.Add(new() { ItemCd = "SIMULATED-WP06", SafetyStock = 18.10000001m, PurchaseLeadDays = 7m });
        db.MrpRuns.Add(new() { RunNo = "SIMULATED-WP06", RunAt = DateTime.Now, Status = (int)MrpRunStatus.Completed });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var suffix = Guid.NewGuid().ToString("N");
        var runtime = "wp06_runtime_" + suffix;
        var member = "wp06_member_" + suffix;
        var master = "wp06_master_" + suffix;
        var noSchema = "wp06_no_schema_" + suffix;
        await db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {runtime}; CREATE ROLE {member}; CREATE ROLE {master}; CREATE ROLE {noSchema};
            GRANT {runtime} TO {member};
            REVOKE ALL ON SCHEMA public FROM PUBLIC;
            GRANT USAGE ON SCHEMA public TO {master},{runtime};
            GRANT SELECT,INSERT ON public."Plan_ItemPlanningPolicy",public."Plan_MrpRun" TO {runtime};
            GRANT SELECT ON public."Plan_ItemPlanningPolicy" TO {master},{noSchema};
            """);

        await db.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await Sql("SET search_path=pg_catalog");
        var (beforeCatalog, before) = await ReadCatalogAsync();
        Assert.Equal(BaselineFingerprint, before);
        const string originals = """
            SELECT pg_catalog.jsonb_build_array(
              (SELECT pg_catalog.jsonb_agg(pg_catalog.to_jsonb(p) ORDER BY p."Id") FROM public."Plan_ItemPlanningPolicy" p),
              (SELECT pg_catalog.jsonb_agg(pg_catalog.to_jsonb(r) ORDER BY r."Id") FROM public."Plan_MrpRun" r))::text
            """;
        var prior = Assert.IsType<string>(await Sql(originals));
        await db.GetService<IMigrator>().MigrateAsync(Migration);
        Assert.Equal(prior, await Sql(originals));

        var (afterCatalog, actual) = await ReadCatalogAsync();
        var projectedCatalog = JsonSerializer.SerializeToElement(new
        {
            migrations = afterCatalog.GetProperty("migrations").EnumerateArray().Where(id => id.GetString() != Migration),
            functions = afterCatalog.GetProperty("functions"),
            triggers = afterCatalog.GetProperty("triggers").EnumerateArray()
                .Where(trigger => trigger.GetProperty("schema").GetString() != "cp6_plan_policy_v1")
        });
        var projectedDifference = IdentityDirectoryCoreCatalogV1.DescribeDifference(beforeCatalog, projectedCatalog);
        Assert.Null(projectedDifference);
        var reviewedDifference = IdentityDirectoryCoreCatalogV1.DescribeDifference(IdentityDirectoryCoreCatalogV1.ReviewedCatalog, afterCatalog);
        Assert.Null(reviewedDifference);
        Assert.Equal("38a79496ef3a1c7e519315b554dcb8b7537db1941fdb3261ceec0e0c8b1a4bc4", actual);

        var auth = Assert.IsType<string>(await Sql($"""
            SELECT pg_catalog.jsonb_build_object(
              'publicOrMemberDirect', (SELECT count(*) FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a WHERE n.nspname='cp6_plan_policy_v1' AND a.grantee IN (0,'{member}'::regrole)),
              'schemaPublicOrMemberDirect', (SELECT count(*) FROM pg_catalog.pg_namespace n
                CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) a WHERE n.nspname='cp6_plan_policy_v1' AND a.grantee IN (0,'{member}'::regrole)),
              'newFunctions', (SELECT count(*) FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='cp6_plan_policy_v1'),
              'publicExecute', (SELECT count(*) FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid=p.pronamespace
                CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(p.proacl,pg_catalog.acldefault('f',p.proowner))) a
                WHERE n.nspname='cp6_plan_policy_v1' AND a.grantee=0 AND a.privilege_type='EXECUTE'),
              'namedNonOwnerDirect', (SELECT count(*) FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid=p.pronamespace
                CROSS JOIN LATERAL pg_catalog.aclexplode(p.proacl) a
                WHERE n.nspname='cp6_plan_policy_v1' AND a.grantee<>0 AND a.grantee<>p.proowner),
              'masterCanReadPolicy', pg_catalog.has_table_privilege('{master}','cp6_plan_policy_v1.revisions','SELECT'),
              'masterCanReadRun', pg_catalog.has_table_privilege('{master}','cp6_plan_policy_v1.runs','SELECT'),
              'tableOnlyCanReadPolicy', pg_catalog.has_schema_privilege('{noSchema}','cp6_plan_policy_v1','USAGE'),
              'memberCanReadRun', pg_catalog.has_table_privilege('{member}','cp6_plan_policy_v1.runs','SELECT'),
              'memberCanWritePolicy', pg_catalog.has_table_privilege('{member}','cp6_plan_policy_v1.revisions','INSERT'))::text
            """));
        using var roles = JsonDocument.Parse(auth);
        foreach (var field in new[] { "publicOrMemberDirect", "schemaPublicOrMemberDirect", "newFunctions", "publicExecute", "namedNonOwnerDirect" })
            Assert.Equal(0, roles.RootElement.GetProperty(field).GetInt32());
        foreach (var field in new[] { "masterCanReadPolicy", "memberCanReadRun", "memberCanWritePolicy" })
            Assert.True(roles.RootElement.GetProperty(field).GetBoolean());
        foreach (var field in new[] { "masterCanReadRun", "tableOnlyCanReadPolicy" })
            Assert.False(roles.RootElement.GetProperty(field).GetBoolean());

        await Sql($"SET ROLE {member}");
        await Sql($"""
            INSERT INTO cp6_plan_policy_v1.revisions (tenant_id,id,scope_key,ordinal,state,item_cd,body)
            VALUES ('{db.CurrentTenantId:D}',pg_catalog.gen_random_uuid(),repeat('0',64),1,'DRAFT','SIMULATED-ACL','\x01')
            """);
        Assert.Equal(1L, await Sql("SELECT count(*) FROM cp6_plan_policy_v1.revisions"));
        await Sql($"RESET ROLE; REVOKE {runtime} FROM {member}; SET ROLE {member}");
        var revoked = await Assert.ThrowsAsync<PostgresException>(() => Sql("SELECT count(*) FROM cp6_plan_policy_v1.revisions"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, revoked.SqlState);
        await Sql("RESET ROLE");
        var immutable = await Assert.ThrowsAsync<PostgresException>(() => Sql("DELETE FROM cp6_plan_policy_v1.revisions"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, immutable.SqlState);

        if (Environment.GetEnvironmentVariable("CP6_WP06_FINGERPRINT_EVIDENCE") is { Length: > 0 } evidence)
            await File.WriteAllTextAsync(evidence, JsonSerializer.Serialize(new { before, projectedDifference, actual, reviewedDifference, migration = Migration,
                originalsEqual = true, roles = roles.RootElement, memberInsert = true, revoked = revoked.SqlState },
                new JsonSerializerOptions { WriteIndented = true }));

        async Task<(JsonElement Catalog, string? LegacyFingerprint)> ReadCatalogAsync()
        {
            await using var transaction = await connection.BeginTransactionAsync();
            return await IdentityDirectoryCoreCatalogV1.ReadAsync(connection, transaction, default, measureLegacy: true)
                ?? throw new InvalidOperationException("隔离库缺少 Core 迁移目录。");
        }

        async Task<object?> Sql(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
    }
}
