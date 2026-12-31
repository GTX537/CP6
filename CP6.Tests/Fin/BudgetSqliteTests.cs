using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Fin;

public class BudgetSqliteTests
{
    [Fact]
    public void BudgetLine_unique_index_uses_normalized_dimensions_and_tenant()
    {
        // 只核 SQLite 模型结构，真实唯一性和并发冲突由 PostgreSQL 关系测试验证。
        using var db = new CP6Context(new DbContextOptionsBuilder<CP6Context>()
            .UseSqlite("Data Source=:memory:").Options);
        var line = db.Model.FindEntityType(typeof(BudgetLine))!;
        var index = line.GetIndexes().Single(i => i.GetDatabaseName() == "UX_Fin_BudgetLine_Dim");
        Assert.True(index.IsUnique);
        Assert.Equal(new[] { "TenantId", "VersionId", "AccountId", "CostCenterKey", "CostObjectTypeKey", "CostObjectIdKey" },
            index.Properties.Select(p => p.Name));
        Assert.True(line.FindProperty(nameof(BudgetLine.RowVersion))!.IsConcurrencyToken);
    }
}
