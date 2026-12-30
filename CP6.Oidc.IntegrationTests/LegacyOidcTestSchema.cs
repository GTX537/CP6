namespace CP6.Oidc.IntegrationTests;

// 浏览器旧夹具仍链接此文件。迁移由 PostgreSQL 迁移程序集负责，禁止手工建表。
internal static class LegacyOidcTestSchema
{
    internal static string CreateGrantTables
        => throw new NotSupportedException("旧授权表建库入口已停用，请使用 PostgreSQL 迁移。");
}
