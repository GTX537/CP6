using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests;

internal static class PostgresTemplate
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("CP6_TEST_PG_TEMPLATE") != "0";

    internal static string Name(string recipe, params string[] inputs)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', inputs)));
        return $"cp6_tpl_{recipe}_{Convert.ToHexString(digest.AsSpan(0, 20)).ToLowerInvariant()}";
    }

    internal static string MigrationIdentity(IEnumerable<string> ids, Type snapshot)
        => $"{snapshot.FullName}:{snapshot.Module.ModuleVersionId:N}:{string.Join(',', ids.Order(StringComparer.Ordinal))}";

    internal static async Task CreateMigratedAsync(CurrentPermissionPostgresFixture fixture, string database,
        string recipe, params Func<string, DbContext>[] factories)
    {
        var identities = factories.Select(factory =>
        {
            using var context = factory(database);
            var assembly = context.GetService<IMigrationsAssembly>();
            var snapshot = assembly.ModelSnapshot ?? throw new InvalidOperationException("模板迁移缺少模型快照。");
            return MigrationIdentity(assembly.Migrations.Keys, snapshot.GetType());
        }).ToArray();

        await CreateAsync(fixture, database, Name(recipe, identities), async staging =>
        {
            foreach (var factory in factories)
            {
                await using var context = factory(staging);
                await context.Database.MigrateAsync();
                var applied = await context.Database.GetAppliedMigrationsAsync();
                if (!applied.Order(StringComparer.Ordinal).SequenceEqual(context.Database.GetMigrations().Order(StringComparer.Ordinal)))
                    throw new InvalidOperationException("模板实际应用的迁移与程序集不一致。");
            }
        }, fileCopy: OperatingSystem.IsWindows());

        await using var owner = await fixture.OpenOwnerAsync(database);
        await CurrentPermissionPostgresFixture.Sql(owner, """
            UPDATE cp6_privacy_disposition_v1.restore_epoch SET version = gen_random_uuid() WHERE singleton;
            ALTER TABLE public."Sys_Langs" ALTER COLUMN "LanguageRevision" TYPE uuid USING gen_random_uuid();
            """);
    }

    internal static async Task CreateAsync(CurrentPermissionPostgresFixture fixture, string database,
        string? template, Func<string, Task> initialize, bool fileCopy = false)
    {
        await using var admin = await fixture.OpenOwnerAsync("postgres");
        using var names = new NpgsqlCommandBuilder();
        var destination = names.QuoteIdentifier(database);
        if (template is null || !Enabled)
        {
            await ExecuteAsync($"CREATE DATABASE {destination}");
            await initialize(database);
            return;
        }

        await using var check = new NpgsqlCommand("SELECT pg_advisory_lock(hashtextextended(@name, 0))", admin) { CommandTimeout = 180 };
        check.Parameters.AddWithValue("name", template);
        await check.ExecuteNonQueryAsync();
        check.CommandText = """
            SELECT NOT datallowconn AND datdba = (SELECT oid FROM pg_roles WHERE rolname = current_user)
            FROM pg_database WHERE datname = @name
            """;
        var source = names.QuoteIdentifier(template);
        var sealedTemplate = await check.ExecuteScalarAsync();
        if (sealedTemplate is null)
        {
            var staging = "cp6_build_" + Guid.NewGuid().ToString("N");
            await ExecuteAsync($"CREATE DATABASE {staging}");
            await initialize(staging);
            await ExecuteAsync($"ALTER DATABASE {staging} ALLOW_CONNECTIONS false");
            await ExecuteAsync($"ALTER DATABASE {staging} RENAME TO {source}");
        }
        else if (sealedTemplate is not true)
            throw new InvalidOperationException("拒绝复制未封存或不属于夹具的模板库。");

        var strategy = fileCopy ? "FILE_COPY" : "WAL_LOG";
        await ExecuteAsync($"CREATE DATABASE {destination} TEMPLATE {source} STRATEGY {strategy}");

        async Task ExecuteAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, admin) { CommandTimeout = 180 };
            await command.ExecuteNonQueryAsync();
        }
    }
}
