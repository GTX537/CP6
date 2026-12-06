using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Core.Persistence.Tenancy;

/// <summary>Verified function and trigger catalog of the complete PostgreSQL Core migration layout.</summary>
internal static class IdentityDirectoryCoreCatalogV1
{
    // PostgreSQL 18 的完整迁移目录，分别截至身份来源发布和 WP04-07。
    private const string IdentitySourceFingerprint = "a08eb44592c403335c7b76dfe19c4945ef3e40dc023bf663eb3abd14dabd1742";
    private const string ReviewedCoreFingerprint = "38a79496ef3a1c7e519315b554dcb8b7537db1941fdb3261ceec0e0c8b1a4bc4";
    private const string IdentitySourceLastMigration = "20261117110000_IdentitySourcePublicationV1";
    private const string ReviewedCoreLastMigration = "20261206120000_ItemPlanningPolicyVersionsV1";
    internal const string MigrationDifferenceKey = "CoreMigrationDifference";

    internal static async Task<bool?> MatchesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var preflight = new NpgsqlCommand("""
            SELECT current_setting('search_path') WHERE pg_catalog.to_regclass('public."__EFMigrationsHistory"') IS NOT NULL
            """, connection, transaction);
        if (await preflight.ExecuteScalarAsync(ct).ConfigureAwait(false) is not string originalSearchPath)
            return null;

        await using var setting = new NpgsqlCommand("SELECT pg_catalog.set_config('search_path', @path, true)", connection, transaction);
        setting.Parameters.AddWithValue("path", "pg_catalog");
        await using var fingerprint = new NpgsqlCommand(FingerprintSql, connection, transaction);
        await setting.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        var observed = await fingerprint.ExecuteScalarAsync(ct).ConfigureAwait(false);
        setting.Parameters["path"].Value = originalSearchPath;
        await setting.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return observed is IdentitySourceFingerprint or ReviewedCoreFingerprint;
    }

    internal static async Task<string> DescribeMigrationDifferenceAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var history = new NpgsqlCommand("""
            SELECT ARRAY(SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId" COLLATE "C")
            """, connection, transaction);
        var actual = (string[])(await history.ExecuteScalarAsync(ct).ConfigureAwait(false))!;

        // 程序包中的迁移 ID 只用于诊断。完整目录的准入只认固定指纹。
        var database = new DatabaseOptions(DatabaseProvider.PostgreSql);
        var profile = DatabaseMigrationProfile.For(database, DatabaseContextKind.Core);
        var settings = new NpgsqlConnectionStringBuilder(connection.ConnectionString) { SearchPath = "public" };
        using var model = new CP6Context(DatabaseContextOptions.Configure(new DbContextOptionsBuilder<CP6Context>(),
            database, settings.ConnectionString, profile.MigrationsAssembly, profile.HistoryTable, profile.HistorySchema).Options);
        var packaged = model.Database.GetMigrations().ToArray();
        var difference = new[] { ReviewedCoreLastMigration, IdentitySourceLastMigration }
            .Select(last =>
            {
                var expected = packaged.Where(id => string.CompareOrdinal(id, last) <= 0).ToArray();
                return (Last: last, Missing: expected.Except(actual, StringComparer.Ordinal).ToArray(),
                    Extra: actual.Except(expected, StringComparer.Ordinal).ToArray());
            })
            .MinBy(delta => delta.Missing.Length + delta.Extra.Length);
        return $"Core 目录指纹不匹配。Core 迁移历史与已批准集合的差异（截至 {difference.Last}）为缺少 {JsonSerializer.Serialize(difference.Missing)}、额外 {JsonSerializer.Serialize(difference.Extra)}。";
    }

    internal static async Task RevokePublicExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var grants = new NpgsqlCommand("""
            SELECT string_agg(pg_catalog.format('REVOKE EXECUTE ON %s %I.%I(%s) FROM PUBLIC',
                CASE WHEN p.prokind='p' THEN 'PROCEDURE' ELSE 'FUNCTION' END,
                n.nspname,p.proname,pg_catalog.pg_get_function_identity_arguments(p.oid)),';')
            FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid=p.pronamespace
            WHERE n.nspname !~ '^pg_' AND n.nspname<>'information_schema'
              AND EXISTS(SELECT FROM pg_catalog.aclexplode(coalesce(p.proacl,pg_catalog.acldefault('f',p.proowner))) a
                WHERE a.grantee=0 AND a.privilege_type='EXECUTE')
            """, connection, transaction);
        if (await grants.ExecuteScalarAsync(ct).ConfigureAwait(false) is string revoke)
        {
            await using var command = new NpgsqlCommand(revoke, connection, transaction);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    // Deparsed definitions include function flags, SET options and full bodies. Trigger
    // definitions and enable states pin the use of reviewed functions as well as their definitions.
    private const string FingerprintSql = """
        SELECT encode(sha256(convert_to(jsonb_build_array(
            (SELECT jsonb_agg("MigrationId" ORDER BY "MigrationId" COLLATE "C") FROM public."__EFMigrationsHistory"),
            (SELECT jsonb_agg(jsonb_build_array(n.nspname,p.proname,pg_get_function_identity_arguments(p.oid),
                CASE WHEN p.prokind='a' THEN NULL ELSE replace(pg_get_functiondef(p.oid),chr(13)||chr(10),chr(10)) END,
                p.proowner=current_user::regrole,
                coalesce((SELECT jsonb_agg(jsonb_build_array(CASE WHEN a.grantee=0 THEN 'PUBLIC' ELSE pg_get_userbyid(a.grantee)::text END,
                           a.privilege_type,a.is_grantable) ORDER BY a.grantee,a.privilege_type COLLATE "C")
                          FROM aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a WHERE a.grantee<>p.proowner),'[]'),
                (SELECT coalesce(jsonb_agg(jsonb_build_array(ns.nspname,c.relname,t.tgname,t.tgtype,t.tgenabled,
                           replace(pg_get_triggerdef(t.oid),chr(13)||chr(10),chr(10)))
                           ORDER BY ns.nspname COLLATE "C",c.relname COLLATE "C",t.tgname COLLATE "C"),'[]')
                 FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid JOIN pg_namespace ns ON ns.oid=c.relnamespace
                 WHERE t.tgfoid=p.oid AND NOT t.tgisinternal))
                 ORDER BY n.nspname COLLATE "C",p.proname COLLATE "C",pg_get_function_identity_arguments(p.oid) COLLATE "C")
             FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
             WHERE n.nspname !~ '^pg_' AND n.nspname<>'information_schema')
        )::text,'UTF8')),'hex')
        """;
}
