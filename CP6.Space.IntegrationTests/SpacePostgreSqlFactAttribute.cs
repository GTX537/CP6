namespace CP6.Space.IntegrationTests;

/// <summary>业务用例只接受受管 PostgreSQL。连接、归属及双迁移历史由原串行集合核实。</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SpacePostgreSqlFactAttribute : FactAttribute
{
    public SpacePostgreSqlFactAttribute()
    {
        if (!SpaceRelationalFixture.IsSelected)
        {
            Skip = "请指定受管 PostgreSQL 空间业务测试库。";
            return;
        }

        if (Environment.GetEnvironmentVariable(SpaceRelationalFixture.ProviderVariable) != "PostgreSql")
            throw new InvalidOperationException("空间业务测试必须显式选择 PostgreSql。");
        if (SpaceMigrationTestDatabase.IsSelected)
            throw new InvalidOperationException("空间业务测试与独立迁移测试不能共用选择。");
    }
}
