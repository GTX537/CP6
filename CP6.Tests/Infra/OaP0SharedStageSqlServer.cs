namespace CP6.Tests.Infra;

// 采购旧夹具仍引用此入口。在采购测试迁出前保留签名，禁止读取旧库配置或打开连接。
internal static class OaP0SharedStageSqlServer
{
    public static string? GetValidatedConnectionString()
        => throw new NotSupportedException("旧 OA 阶段库已停用，请使用隔离 PostgreSQL 测试库。");
}
