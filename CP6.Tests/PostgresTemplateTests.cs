using System.Security.Cryptography;
using System.Text;
using CP6.Tests.Erp;
using CP6.Tests.Platform;
using Npgsql;
using Xunit.Abstractions;
using static CP6.Tests.CurrentPermissionPostgresFixture;

namespace CP6.Tests;

[Collection("CurrentPermissionPostgres")]
public sealed class PostgresTemplateTests(CurrentPermissionPostgresFixture fixture, ITestOutputHelper output)
{
    private static string NewDatabase() => "probe_" + Guid.NewGuid().ToString("N");

    [CurrentPermissionPostgresFact]
    public async Task Concurrent_first_requests_initialize_once_and_both_observe_the_finished_schema()
    {
        var template = PostgresTemplate.Name("race", NewDatabase());
        var builds = 0;
        async Task Initialize(string name)
        {
            Interlocked.Increment(ref builds);
            await using var connection = await fixture.OpenOwnerAsync(name);
            await Sql(connection, "CREATE TABLE public.probe(id int); INSERT INTO public.probe VALUES (42)");
        }

        var databases = new[] { NewDatabase(), NewDatabase() };
        await Task.WhenAll(databases.Select(name => PostgresTemplate.CreateAsync(fixture, name, template, Initialize)));
        Assert.Equal(PostgresTemplate.Enabled ? 1 : 2, builds);
        foreach (var name in databases)
        {
            await using var connection = await fixture.OpenOwnerAsync(name);
            Assert.Equal(42, await Scalar(connection, "SELECT id FROM public.probe"));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Changed_migration_or_snapshot_builds_a_new_template()
    {
        var recipe = NewDatabase();
        var builds = 0;
        async Task<int> ReadVersion(string migration, Type snapshot)
        {
            var target = NewDatabase();
            var name = PostgresTemplate.Name("version", recipe, PostgresTemplate.MigrationIdentity([migration], snapshot));
            await PostgresTemplate.CreateAsync(fixture, target, name, async staging =>
            {
                await using var connection = await fixture.OpenOwnerAsync(staging);
                await Sql(connection, $"CREATE TABLE public.version_probe(id int); INSERT INTO public.version_probe VALUES ({++builds})");
            });
            await using var reader = await fixture.OpenOwnerAsync(target);
            return (int)(await Scalar(reader, "SELECT id FROM public.version_probe"))!;
        }

        Assert.Equal(1, await ReadVersion("001", typeof(PostgresTemplateTests)));
        Assert.Equal(2, await ReadVersion("002", typeof(PostgresTemplateTests)));
        Assert.Equal(3, await ReadVersion("002", typeof(TenantTemplateTests)));
        Assert.Equal(PostgresTemplate.Enabled ? 3 : 4, await ReadVersion("002", typeof(TenantTemplateTests)));
    }

    [CurrentPermissionPostgresFact]
    public async Task Failed_initialization_does_not_publish_a_partial_template_or_hold_the_lock()
    {
        var template = PostgresTemplate.Name("failure", NewDatabase());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PostgresTemplate.CreateAsync(fixture, NewDatabase(), template, async staging =>
            {
                await using var connection = await fixture.OpenOwnerAsync(staging);
                await Sql(connection, "CREATE TABLE public.partial_probe(id int)");
                throw new InvalidOperationException("模拟迁移中断");
            }));
        var target = NewDatabase();
        await PostgresTemplate.CreateAsync(fixture, target, template, async staging =>
        {
            await using var connection = await fixture.OpenOwnerAsync(staging);
            await Sql(connection, "CREATE TABLE public.partial_probe(id int NOT NULL)");
        });
        await using var reader = await fixture.OpenOwnerAsync(target);
        Assert.Equal(true, await Scalar(reader, "SELECT attnotnull FROM pg_attribute WHERE attrelid='public.partial_probe'::regclass AND attname='id'"));
    }

    [CurrentPermissionPostgresFact]
    public async Task An_unsealed_database_is_never_used_as_a_template()
    {
        var template = PostgresTemplate.Name("unsealed", NewDatabase());
        var target = NewDatabase();
        await using var owner = await fixture.OpenOwnerAsync("postgres");
        await Sql(owner, $"CREATE DATABASE {template}");
        var request = PostgresTemplate.CreateAsync(fixture, target, template, _ => Task.CompletedTask);
        if (PostgresTemplate.Enabled)
            await Assert.ThrowsAsync<InvalidOperationException>(() => request);
        else
            await request;
        Assert.Equal(!PostgresTemplate.Enabled, await Scalar(owner, $"SELECT EXISTS(SELECT FROM pg_database WHERE datname='{target}')"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Permission_databases_reuse_one_sealed_template_without_sharing_writes()
    {
        var tenant = Guid.NewGuid();
        var first = await fixture.CreateTables(tenant);
        await using var writer = await fixture.OpenOwnerAsync(first);
        await Sql(writer, "CREATE TABLE public.isolation_probe(id integer); INSERT INTO public.isolation_probe VALUES (1)");
        var second = await fixture.CreateTables(tenant);
        await using var reader = await fixture.OpenOwnerAsync(second);
        Assert.NotEqual(first, second);
        Assert.Equal(true, await Scalar(reader, "SELECT to_regclass('public.isolation_probe') IS NULL"));
        Assert.Equal(1L, await Scalar(writer, "SELECT count(*) FROM public.isolation_probe"));
        Assert.Equal(Environment.GetEnvironmentVariable("CP6_TEST_PG_TEMPLATE") == "0" ? 0L : 1L,
            await Scalar(reader, "SELECT count(*) FROM pg_database WHERE starts_with(datname, 'cp6_tpl_permission_') AND NOT datallowconn"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Permission_subset_matches_fresh_model_ddl()
    {
        var tenant = Guid.NewGuid();
        await TemplateEvidence.CompareAsync(fixture, output, "permission",
            await fixture.CreateTables(tenant, useTemplate: false), await fixture.CreateTables(tenant));
    }

    [CurrentPermissionPostgresFact]
    public async Task Commercial_clone_matches_fresh_core_and_integration_migrations()
    {
        async Task<string> Create(bool copy)
        {
            var scenario = await CommercialProtectionScenario.CreateAsync(fixture, useTemplate: copy);
            return new NpgsqlConnectionStringBuilder(scenario.Connection).Database!;
        }
        await TemplateEvidence.CompareAsync(fixture, output, "commercial", await Create(false), await Create(true), await Create(true));
    }
}

[Collection("TenantManagementPostgres")]
public sealed class TenantTemplateTests(TenantManagementPostgresFixture fixture, ITestOutputHelper output)
{
    [CurrentPermissionPostgresFact]
    public async Task Isolated_clone_matches_fresh_core_and_priority_migrations()
    {
        await TemplateEvidence.CompareAsync(fixture.LocalCluster, output, "tenant",
            await fixture.CreateIsolatedDatabaseAsync(forMigration: true), await fixture.CreateIsolatedDatabaseAsync(),
            await fixture.CreateIsolatedDatabaseAsync());
    }
}

internal static class TemplateEvidence
{
    internal static async Task CompareAsync(CurrentPermissionPostgresFixture fixture, ITestOutputHelper output,
        string recipe, string direct, string clone, string? secondClone = null)
    {
        Assert.NotEqual(direct, clone);
        var versions = new HashSet<Guid>();
        var expected = await InspectAsync(direct, "direct");
        var actual = await InspectAsync(clone, "candidate");
        Assert.Equal(expected, actual);
        if (secondClone is not null)
        {
            Assert.NotEqual(clone, secondClone);
            Assert.Equal(expected, await InspectAsync(secondClone, "second"));
        }
        await using var admin = await fixture.OpenOwnerAsync("postgres");
        await using var templates = new NpgsqlCommand("""
            SELECT count(*) FROM pg_database WHERE starts_with(datname, @prefix) AND NOT datallowconn
            """, admin);
        templates.Parameters.AddWithValue("prefix", $"cp6_tpl_{recipe}_");
        Assert.Equal(PostgresTemplate.Enabled ? 1L : 0L, await templates.ExecuteScalarAsync());

        if (PostgresTemplate.Enabled)
        {
            var replica = "replica_" + Guid.NewGuid().ToString("N");
            var original = Hash(await fixture.DumpForComparisonAsync(direct, schemaOnly: false));
            await Sql(admin, $"ALTER DATABASE {direct} ALLOW_CONNECTIONS false");
            await PostgresTemplate.CreateAsync(fixture, replica, direct, _ => throw new InvalidOperationException("应复制已封存的直建库。"),
                fileCopy: recipe != "permission" && OperatingSystem.IsWindows());
            var copied = Hash(await fixture.DumpForComparisonAsync(replica, schemaOnly: false));
            output.WriteLine($"PGT {recipe} raw direct={original} replica={copied}");
            Assert.Equal(original, copied);
        }

        async Task<(string Schema, string Data, string Grants, int Rows)> InspectAsync(string database, string kind)
        {
            var schema = await fixture.DumpForComparisonAsync(database, schemaOnly: true);
            var data = await fixture.DumpForComparisonAsync(database, schemaOnly: false);
            await using var owner = await fixture.OpenOwnerAsync(database);
            var grants = (string)(await Scalar(owner, """
                SELECT jsonb_build_array(datdba::regrole::text, datacl::text,
                    (SELECT jsonb_agg(to_jsonb(membership) ORDER BY roleid, member, grantor) FROM pg_auth_members AS membership),
                    (SELECT jsonb_agg(jsonb_build_array(setrole, setconfig) ORDER BY setrole)
                       FROM pg_db_role_setting WHERE setdatabase = db.oid))::text
                FROM pg_database AS db WHERE datname = current_database()
                """))!;
            var rows = 0;
            var copying = false;
            foreach (var line in data.Split('\n', StringSplitOptions.TrimEntries))
            {
                if (line == @"\.") copying = false;
                else if (copying) rows++;
                else if (line.StartsWith("COPY ", StringComparison.Ordinal)) copying = true;
            }
            Assert.Contains("CREATE TABLE", schema);
            if (recipe != "permission")
            {
                Assert.Contains("COPY public.\"__EFMigrationsHistory\"", data);
                var suffix = recipe == "tenant" ? "IdentityPriority" : "ErpIntegration";
                Assert.Contains($"COPY public.\"__EFMigrationsHistory_{suffix}\"", data);
                data = NormalizeGeneratedValues(data, versions);
            }
            var result = (Schema: Hash(schema), Data: Hash(data), Grants: Hash(grants), Rows: rows);
            output.WriteLine($"PGT {recipe} {kind} schema={result.Schema} data={result.Data} grants={result.Grants} rows={rows}");
            return result;
        }
    }

    private static string NormalizeGeneratedValues(string data, HashSet<Guid> versions)
    {
        var lines = data.ReplaceLineEndings("\n").Split('\n');
        var menuDates = new Dictionary<(int Index, int Column), DateTime>();
        var before = versions.Count;
        int column = -1;
        bool menu = false;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.StartsWith("COPY ", StringComparison.Ordinal))
            {
                var table = line.Split(' ')[1];
                var field = table switch
                {
                    "cp6_privacy_disposition_v1.restore_epoch" => "version",
                    "public.\"Sys_Langs\"" => "\"LanguageRevision\"",
                    "public.\"Sys_Menus\"" => "\"CreateDate\"",
                    _ => null
                };
                if (field is null) continue;
                menu = field == "\"CreateDate\"";
                column = Array.IndexOf(line[(line.IndexOf('(') + 1)..line.LastIndexOf(')')].Split(", "), field);
                Assert.True(column >= 0);
            }
            else if (line == @"\.") column = -1;
            else if (column >= 0)
            {
                var values = line.Split('\t');
                if (menu)
                    menuDates.Add((index, column), DateTime.Parse(values[column], System.Globalization.CultureInfo.InvariantCulture));
                else
                {
                    var version = Guid.ParseExact(values[column], "D");
                    Assert.Equal(4, version.Version);
                    Assert.True(versions.Add(version), "不同库和种子行不能共享版本标识。");
                    values[column] = "<uuid-v4>";
                    lines[index] = string.Join('\t', values);
                }
            }
        }
        Assert.Equal(3, versions.Count - before);
        Assert.NotEmpty(menuDates);
        var ordered = menuDates.Values.Distinct().Order().ToArray();
        foreach (var ((index, position), date) in menuDates)
        {
            var values = lines[index].Split('\t');
            values[position] = Array.IndexOf(ordered, date).ToString(System.Globalization.CultureInfo.InvariantCulture);
            lines[index] = string.Join('\t', values);
        }
        return string.Join('\n', lines);
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
