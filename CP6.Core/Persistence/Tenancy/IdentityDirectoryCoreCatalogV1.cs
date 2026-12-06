using System.Text.Json;
using Npgsql;

namespace CP6.Core.Persistence.Tenancy;

/// <summary>完整 PostgreSQL Core 迁移布局的函数和触发器准入目录。</summary>
internal static class IdentityDirectoryCoreCatalogV1
{
    // 历史身份来源安装仍使用原审查摘要。当前布局以逐对象目录为准。
    private const string IdentitySourceFingerprint = "a08eb44592c403335c7b76dfe19c4945ef3e40dc023bf663eb3abd14dabd1742";
    internal const string IdentitySourceLastMigration = "20261117110000_IdentitySourcePublicationV1";
    private const string ResourceName = "CP6.IdentityDirectoryCoreCatalogV1.json";
    private static readonly Lazy<JsonElement> Reviewed = new(() =>
    {
        using var stream = typeof(IdentityDirectoryCoreCatalogV1).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("缺少 Core 逐对象审查目录。");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    });
    internal static JsonElement ReviewedCatalog => Reviewed.Value;
    internal const string MigrationDifferenceKey = "CoreMigrationDifference";

    internal static async Task<(bool Complete, string? Difference)> CheckAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, CancellationToken ct)
    {
        var observed = await ReadAsync(connection, transaction, ct).ConfigureAwait(false);
        if (observed is null)
            return (false, null);
        if (observed.Value.LegacyFingerprint == IdentitySourceFingerprint)
            return (true, null);
        var difference = DescribeDifference(ReviewedCatalog, observed.Value.Catalog);
        return (difference is null, difference);
    }

    internal static async Task<(JsonElement Catalog, string? LegacyFingerprint)?> ReadAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, CancellationToken ct, bool measureLegacy = false)
    {
        await using var preflight = new NpgsqlCommand("""
            SELECT pg_catalog.current_setting('search_path') WHERE pg_catalog.to_regclass('public."__EFMigrationsHistory"') IS NOT NULL
            """, connection, transaction);
        if (await preflight.ExecuteScalarAsync(ct).ConfigureAwait(false) is not string originalSearchPath)
            return null;

        await using var setting = new NpgsqlCommand("SELECT pg_catalog.set_config('search_path', @path, true)", connection, transaction);
        setting.Parameters.AddWithValue("path", "pg_catalog");
        await using var query = new NpgsqlCommand(CatalogSql, connection, transaction);
        query.Parameters.AddWithValue("measureLegacy", measureLegacy);
        query.Parameters.AddWithValue("sourceMigration", IdentitySourceLastMigration);
        await setting.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        (JsonElement Catalog, string? LegacyFingerprint) observed;
        await using (var reader = await query.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            await reader.ReadAsync(ct).ConfigureAwait(false);
            using var document = JsonDocument.Parse(reader.GetString(0));
            observed = (document.RootElement.Clone(), reader.IsDBNull(1) ? null : reader.GetString(1));
        }
        setting.Parameters["path"].Value = originalSearchPath;
        await setting.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return observed;
    }

    internal static string? DescribeDifference(JsonElement expected, JsonElement actual)
    {
        var differences = new List<string>();
        if (!JsonElement.DeepEquals(expected.GetProperty("migrations"), actual.GetProperty("migrations")))
        {
            var expectedIds = MigrationIds(expected);
            var actualIds = MigrationIds(actual);
            var missing = expectedIds.Except(actualIds, StringComparer.Ordinal);
            var extra = actualIds.Except(expectedIds, StringComparer.Ordinal);
            differences.Add($"Core 迁移历史与已批准集合的差异为缺少 {JsonSerializer.Serialize(missing)}、额外 {JsonSerializer.Serialize(extra)}。");
        }
        CompareObjects(expected, actual, "functions", "函数", FunctionKey, differences);
        CompareObjects(expected, actual, "triggers", "触发器", TriggerKey, differences);
        return differences.Count == 0 ? null : "Core 逐对象审查目录不匹配。\n" + string.Join('\n', differences);
    }

    private static string[] MigrationIds(JsonElement catalog) =>
        catalog.GetProperty("migrations").EnumerateArray().Select(id => id.GetString()!).ToArray();

    private static void CompareObjects(JsonElement expected, JsonElement actual, string section, string label,
        Func<JsonElement, (string Schema, string Name, string Detail)> keyOf, List<string> differences)
    {
        var reviewed = expected.GetProperty(section).EnumerateArray().ToDictionary(keyOf);
        var observed = actual.GetProperty(section).EnumerateArray().ToDictionary(keyOf);
        foreach (var (key, entry) in reviewed)
        {
            if (!observed.TryGetValue(key, out var found))
                differences.Add($"缺少{label} {FormatKey(key)}");
            else if (!JsonElement.DeepEquals(entry, found))
            {
                var fields = entry.EnumerateObject().Select(p => p.Name).Union(found.EnumerateObject().Select(p => p.Name))
                    .Where(field => !entry.TryGetProperty(field, out var before) || !found.TryGetProperty(field, out var after)
                        || !JsonElement.DeepEquals(before, after));
                differences.Add($"修改{label} {FormatKey(key)}（{string.Join("、", fields)}）");
            }
        }
        foreach (var key in observed.Keys.Except(reviewed.Keys))
            differences.Add($"额外{label} {FormatKey(key)}");

        string FormatKey((string Schema, string Name, string Detail) key)
        {
            // 目录名称可能含引号或控制字符，诊断只显示转义后的标识和参数签名。
            var qualified = $"{JsonSerializer.Serialize(key.Schema)}.{JsonSerializer.Serialize(key.Name)}";
            return section == "functions" ? $"{qualified}({JsonSerializer.Serialize(key.Detail)[1..^1]})"
                : $"{qualified}.{JsonSerializer.Serialize(key.Detail)}";
        }
    }

    private static (string, string, string) FunctionKey(JsonElement entry) =>
        (entry.GetProperty("schema").GetString()!, entry.GetProperty("name").GetString()!, entry.GetProperty("arguments").GetString()!);

    private static (string, string, string) TriggerKey(JsonElement entry) =>
        (entry.GetProperty("schema").GetString()!, entry.GetProperty("table").GetString()!, entry.GetProperty("name").GetString()!);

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

    // 同一快照提供逐对象目录和旧摘要的投影。反解析在 pg_catalog 路径下执行，
    // 触发器定义摘要同时约束 WHEN、列、转换表和可延迟属性等完整 DDL。
    private const string CatalogSql = """
        WITH migrations AS (
            SELECT jsonb_agg("MigrationId" ORDER BY "MigrationId" COLLATE "C") AS ids
            FROM public."__EFMigrationsHistory"
        ), functions AS (
            SELECT p.oid,n.nspname AS schema,p.proname AS name,pg_get_function_identity_arguments(p.oid) AS arguments,
                CASE WHEN p.prokind='a' THEN NULL ELSE replace(pg_get_functiondef(p.oid),chr(13)||chr(10),chr(10)) END AS definition,
                p.prokind,p.prosecdef,p.proowner=current_user::regrole AS installer_owns,
                coalesce(acl.normalized,'[]') AS acl,coalesce(acl.legacy,'[]') AS legacy_acl
            FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
            CROSS JOIN LATERAL (
                SELECT jsonb_agg(jsonb_build_object('grantee',a.name,'public',a.grantee=0,
                            'privilege',a.privilege_type,'grantable',a.is_grantable)
                            ORDER BY a.grantee=0 DESC,a.name COLLATE "C",a.privilege_type COLLATE "C",a.is_grantable) AS normalized,
                       jsonb_agg(jsonb_build_array(a.name,a.privilege_type,a.is_grantable)
                            ORDER BY a.grantee,a.privilege_type COLLATE "C") AS legacy
                FROM (
                    SELECT a.*,CASE WHEN a.grantee=0 THEN 'PUBLIC' ELSE pg_get_userbyid(a.grantee)::text END AS name
                    FROM aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a WHERE a.grantee<>p.proowner
                ) a
            ) acl
            WHERE n.nspname !~ '^pg_' AND n.nspname<>'information_schema'
        ), triggers AS (
            SELECT t.tgfoid,ns.nspname AS schema,c.relname AS relation,t.tgname AS name,t.tgtype,t.tgenabled,
                fn.nspname AS function_schema,p.proname AS function_name,pg_get_function_identity_arguments(p.oid) AS function_arguments,
                t.tgnargs,encode(t.tgargs,'hex') AS arguments_hex,
                replace(pg_get_triggerdef(t.oid),chr(13)||chr(10),chr(10)) AS definition
            FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid JOIN pg_namespace ns ON ns.oid=c.relnamespace
            JOIN pg_proc p ON p.oid=t.tgfoid JOIN pg_namespace fn ON fn.oid=p.pronamespace
            WHERE NOT t.tgisinternal AND (
                (ns.nspname !~ '^pg_' AND ns.nspname<>'information_schema')
                OR (fn.nspname !~ '^pg_' AND fn.nspname<>'information_schema'))
        )
        SELECT jsonb_build_object(
            'migrations',coalesce(m.ids,'[]'),
            'functions',coalesce((
                SELECT jsonb_agg(jsonb_build_object(
                    'schema',f.schema,'name',f.name,'arguments',f.arguments,
                    'definitionSha256',encode(sha256(convert_to(f.definition,'UTF8')),'hex'),
                    'kind',f.prokind,'securityDefiner',f.prosecdef,
                    'owner',CASE WHEN f.installer_owns THEN 'installer' ELSE 'other' END,'nonOwnerAcl',f.acl)
                    ORDER BY f.schema COLLATE "C",f.name COLLATE "C",f.arguments COLLATE "C")
                FROM functions f),'[]'),
            'triggers',coalesce((
                SELECT jsonb_agg(jsonb_build_object(
                    'schema',t.schema,'table',t.relation,'name',t.name,'type',t.tgtype,'enabled',t.tgenabled,
                    'functionSchema',t.function_schema,'functionName',t.function_name,'functionArguments',t.function_arguments,
                    'argumentCount',t.tgnargs,'argumentsHex',t.arguments_hex,
                    'definitionSha256',encode(sha256(convert_to(t.definition,'UTF8')),'hex'))
                    ORDER BY t.schema COLLATE "C",t.relation COLLATE "C",t.name COLLATE "C")
                FROM triggers t),'[]'))::text,
            CASE WHEN @measureLegacy OR m.ids ->> -1 = @sourceMigration THEN
                encode(sha256(convert_to(jsonb_build_array(m.ids,(
                    SELECT jsonb_agg(jsonb_build_array(f.schema,f.name,f.arguments,f.definition,f.installer_owns,f.legacy_acl,
                        coalesce((SELECT jsonb_agg(jsonb_build_array(t.schema,t.relation,t.name,t.tgtype,t.tgenabled,t.definition)
                            ORDER BY t.schema COLLATE "C",t.relation COLLATE "C",t.name COLLATE "C")
                            FROM triggers t WHERE t.tgfoid=f.oid),'[]'))
                        ORDER BY f.schema COLLATE "C",f.name COLLATE "C",f.arguments COLLATE "C")
                    FROM functions f))::text,'UTF8')),'hex')
            END
        FROM migrations m
        """;
}
