using System.Text.Json;
using CP6.Core.Persistence.Tenancy;
using Npgsql;
using static CP6.Tests.Persistence.Tenancy.IdentityDirectoryPostgresFixture;

namespace CP6.Tests.Persistence.Tenancy;

[CollectionDefinition("IdentityDirectoryCoreCatalogPostgres", DisableParallelization = true)]
public sealed class IdentityDirectoryCoreCatalogPostgresCollection : ICollectionFixture<IdentityDirectoryInstallationPostgresFixture>;

[Collection("IdentityDirectoryCoreCatalogPostgres")]
public sealed class IdentityDirectoryCoreCatalogPostgresTests(IdentityDirectoryInstallationPostgresFixture postgres)
{
    private const string GenerateVariable = "CP6_CORE_REVIEW_OUTPUT";
    private const string ReplayCommand =
        "dotnet test CP6.Tests/CP6.Tests.csproj --filter FullyQualifiedName~IdentityDirectoryCoreCatalogPostgresTests.Reviewed_catalog_matches_packaged_migrations";

    [CurrentPermissionPostgresFact]
    public async Task Reviewed_catalog_matches_packaged_migrations()
    {
        await using var owner = await postgres.OpenOwner();
        await using var tx = await owner.BeginTransactionAsync();
        Assert.Equal(18, owner.PostgreSqlVersion.Major);
        var (actual, legacyFingerprint) = (await IdentityDirectoryCoreCatalogV1.ReadAsync(owner, tx, default, measureLegacy: true))!.Value;
        Assert.All(actual.GetProperty("functions").EnumerateArray(), function =>
            Assert.True(function.GetProperty("definitionSha256").ValueKind == JsonValueKind.String,
                $"缺少可审查的定义摘要 {function}"));

        var output = Environment.GetEnvironmentVariable(GenerateVariable);
        if (output is not null)
        {
            Assert.True(Path.IsPathFullyQualified(output) && Directory.Exists(output), $"{GenerateVariable} 须指向已有的绝对输出目录。");
            var projection = ProjectDependencies(actual, await ReadDependencyTables(owner, tx, actual));
            WriteNew(Path.Combine(output, "IdentityDirectoryCoreCatalogV1.json"), FormatCatalog(actual));
            WriteNew(Path.Combine(output, "IdentityDirectoryDependenciesV1.json"), FormatCatalog(projection));
            WriteNew(Path.Combine(output, "legacy-sha256.txt"), legacyFingerprint + "\n");
        }
        else
        {
            var difference = IdentityDirectoryCoreCatalogV1.DescribeDifference(IdentityDirectoryCoreCatalogV1.ReviewedCatalog, actual);
            Assert.True(difference is null, $"{difference}\n在隔离 PostgreSQL 18 设置 {GenerateVariable} 为新的输出目录后执行 {ReplayCommand}");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Identity_dependencies_match_the_reviewed_definitions()
    {
        await using var owner = await postgres.OpenOwner();
        await using var tx = await owner.BeginTransactionAsync();
        var actual = (await IdentityDirectoryCoreCatalogV1.ReadAsync(owner, tx, default))!.Value.Catalog;
        var tables = await ReadDependencyTables(owner, tx, actual);
        using var stream = typeof(IdentityDirectoryCoreCatalogPostgresTests).Assembly
            .GetManifestResourceStream("CP6.Tests.IdentityDirectoryDependenciesV1.json")!;
        using var baseline = JsonDocument.Parse(stream);
        var expected = baseline.RootElement;
        foreach (var catalog in new[] { IdentityDirectoryCoreCatalogV1.ReviewedCatalog, actual })
        {
            var projected = ProjectDependencies(catalog, tables);
            var difference = IdentityDirectoryCoreCatalogV1.DescribeDifference(expected, projected);
            Assert.True(difference is null, difference);
        }
        var expectedTables = expected.GetProperty("tables").EnumerateArray().ToDictionary(t => t.GetProperty("table").GetString()!);
        var actualTables = tables.EnumerateArray().ToDictionary(t => t.GetProperty("table").GetString()!);
        var changedTables = expectedTables.Keys.Union(actualTables.Keys).Where(name =>
            !expectedTables.TryGetValue(name, out var reviewed) || !actualTables.TryGetValue(name, out var observed)
            || !JsonElement.DeepEquals(reviewed, observed));
        Assert.Empty(changedTables);
    }

    [CurrentPermissionPostgresFact]
    public async Task Unreviewed_function_and_trigger_reject_installation_until_added_to_the_review()
    {
        await using var owner = await postgres.OpenOwner();
        await using var tx = await owner.BeginTransactionAsync();
        await Sql(owner, """
            CREATE SCHEMA catalog_probe;
            CREATE TABLE catalog_probe.sample(id integer);
            CREATE FUNCTION catalog_probe.marker() RETURNS trigger LANGUAGE plpgsql
                SET search_path=pg_catalog AS 'BEGIN RETURN NEW; END';
            REVOKE ALL ON FUNCTION catalog_probe.marker() FROM PUBLIC;
            CREATE TRIGGER sample_marker BEFORE INSERT ON catalog_probe.sample
                FOR EACH ROW EXECUTE FUNCTION catalog_probe.marker('fixture');
            """);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => IdentityDirectoryRowSecurityV1.InstallAsync(owner, tx, Logins));
        var difference = Assert.IsType<string>(error.Data[IdentityDirectoryCoreCatalogV1.MigrationDifferenceKey]);
        Assert.Contains("""额外函数 "catalog_probe"."marker"()""", difference);
        Assert.Contains("额外触发器 \"catalog_probe\".\"sample\".\"sample_marker\"", difference);
        Assert.False(await Scalar<bool>(owner, "SELECT EXISTS(SELECT FROM pg_namespace WHERE nspname='cp6_tenancy_v1')"));

        var updatedCatalog = (await IdentityDirectoryCoreCatalogV1.ReadAsync(owner, tx, default))!.Value.Catalog;
        using var reviewedUpdate = JsonDocument.Parse(FormatCatalog(updatedCatalog));
        var observedAgain = (await IdentityDirectoryCoreCatalogV1.ReadAsync(owner, tx, default))!.Value.Catalog;
        Assert.Null(IdentityDirectoryCoreCatalogV1.DescribeDifference(reviewedUpdate.RootElement, observedAgain));
        await Sql(owner, "DROP TRIGGER sample_marker ON catalog_probe.sample; DROP FUNCTION catalog_probe.marker()");
        var withoutObjects = (await IdentityDirectoryCoreCatalogV1.ReadAsync(owner, tx, default))!.Value.Catalog;
        var missing = IdentityDirectoryCoreCatalogV1.DescribeDifference(reviewedUpdate.RootElement, withoutObjects);
        Assert.Contains("""缺少函数 "catalog_probe"."marker"()""", missing);
        Assert.Contains("缺少触发器 \"catalog_probe\".\"sample\".\"sample_marker\"", missing);
    }

    [CurrentPermissionPostgresFact]
    public async Task Identity_dependency_definition_and_acl_changes_reject_installation()
    {
        await using var owner = await postgres.OpenOwner();
        foreach (var (sql, field) in new[]
        {
            ("ALTER FUNCTION cp6_identity_source_v1.read_hash(uuid) SET statement_timeout TO '1s'", "definitionSha256"),
            ("GRANT EXECUTE ON FUNCTION cp6_identity_source_v1.read_hash(uuid) TO PUBLIC", "nonOwnerAcl")
        })
        {
            await using var tx = await owner.BeginTransactionAsync();
            await Sql(owner, sql);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => IdentityDirectoryRowSecurityV1.InstallAsync(owner, tx, Logins));
            var difference = Assert.IsType<string>(error.Data[IdentityDirectoryCoreCatalogV1.MigrationDifferenceKey]);
            Assert.Contains($"""修改函数 "cp6_identity_source_v1"."read_hash"(tenant uuid)（{field}）""", difference);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Historical_identity_source_migration_layout_remains_approved()
    {
        var database = await postgres.Server.CreateIsolatedDatabaseAsync(IdentityDirectoryCoreCatalogV1.IdentitySourceLastMigration);
        await using var owner = await postgres.Server.LocalCluster.OpenOwnerAsync(database);
        await using var tx = await owner.BeginTransactionAsync();
        var (complete, difference) = await IdentityDirectoryCoreCatalogV1.CheckAsync(owner, tx, default);
        Assert.True(complete, difference);
        Assert.Null(difference);
    }

    private static JsonElement ProjectDependencies(JsonElement catalog, JsonElement tables)
    {
        var triggers = catalog.GetProperty("triggers").EnumerateArray()
            .Where(t => t.GetProperty("functionSchema").GetString() == "cp6_identity_source_v1"
                || (t.GetProperty("functionSchema").GetString() == "cp6_storage_core"
                    && (t.GetProperty("schema").GetString(), t.GetProperty("table").GetString()) is
                        ("crm_identity", "Bootstrap" or "Snapshot") or ("public", "CrmIdentityTenantGenerations")))
            .ToArray();
        var functions = catalog.GetProperty("functions").EnumerateArray()
            .Where(f => f.GetProperty("schema").GetString() == "cp6_identity_source_v1"
                || triggers.Any(t => t.GetProperty("functionSchema").GetString() == f.GetProperty("schema").GetString()
                    && t.GetProperty("functionName").GetString() == f.GetProperty("name").GetString()
                    && t.GetProperty("functionArguments").GetString() == f.GetProperty("arguments").GetString()))
            .ToArray();
        return JsonSerializer.SerializeToElement(new { migrations = Array.Empty<string>(), functions, triggers, tables });
    }

    private static async Task<JsonElement> ReadDependencyTables(NpgsqlConnection owner, NpgsqlTransaction tx, JsonElement catalog)
    {
        // v1/v2 安装器的目录与授权原表，以及来源登记、原件与写入门实际保护的表。
        var writerTables = catalog.GetProperty("triggers").EnumerateArray()
            .Where(t => t.GetProperty("functionSchema").GetString() == "cp6_identity_source_v1")
            .Select(t => TenantStorageProvisioner.Q(t.GetProperty("schema").GetString()!) + "."
                + TenantStorageProvisioner.Q(t.GetProperty("table").GetString()!));
        string[] tables = [.. IdentityDirectoryRowSecurityV1.Tables, IdentityDirectoryAuthorizationV2.TenantTable,
            IdentityDirectoryAuthorizationV2.TokenTable, .. writerTables];
        await Sql(owner, "SET LOCAL search_path = pg_catalog");
        await using var query = new NpgsqlCommand("""
            SELECT jsonb_agg(jsonb_build_object('table',c.oid::regclass::text,'definitionSha256',
                encode(sha256(convert_to(jsonb_build_array(c.relkind,c.relowner=current_user::regrole,
                    c.relrowsecurity,c.relforcerowsecurity,
                    (SELECT jsonb_agg(jsonb_build_array(a.attname,format_type(a.atttypid,a.atttypmod),a.attnotnull,
                        a.attcollation::regcollation::text,a.attidentity,a.attgenerated,pg_get_expr(d.adbin,d.adrelid))
                        ORDER BY a.attnum) FROM pg_attribute a LEFT JOIN pg_attrdef d ON d.adrelid=a.attrelid AND d.adnum=a.attnum
                        WHERE a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped),
                    (SELECT jsonb_agg(jsonb_build_array(k.conname,pg_get_constraintdef(k.oid)) ORDER BY k.conname COLLATE "C")
                        FROM pg_constraint k WHERE k.conrelid=c.oid))::text,'UTF8')),'hex'))
                ORDER BY c.oid::regclass::text COLLATE "C")::text
            FROM pg_class c WHERE c.oid=ANY(@tables::regclass[])
            """, owner, tx);
        query.Parameters.AddWithValue("tables", tables);
        using var result = JsonDocument.Parse((string)(await query.ExecuteScalarAsync())!);
        return result.RootElement.Clone();
    }

    private static string FormatCatalog(JsonElement catalog)
    {
        // 每个对象占一行，便于逐对象审阅迁移差异。
        var sections = catalog.EnumerateObject().Select(section =>
        {
            var rows = section.Value.EnumerateArray().Select(entry => "    " + JsonSerializer.Serialize(entry)).ToArray();
            return $"  \"{section.Name}\": " + (rows.Length == 0 ? "[]" : "[\n" + string.Join(",\n", rows) + "\n  ]");
        });
        return "{\n" + string.Join(",\n", sections) + "\n}\n";
    }

    private static void WriteNew(string path, string value)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream);
        writer.Write(value);
    }
}
