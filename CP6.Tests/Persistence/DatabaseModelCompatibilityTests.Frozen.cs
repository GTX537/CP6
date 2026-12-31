using System.Linq.Expressions;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Entity;
using CP6.Entity.DomainModels.Pur;
using CP6.Entity.DomainModels.Sys;
using CP6.Entity.DomainModels.Wf;
using CP6.Entity.DomainModels.Wms;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Tests.Persistence;

public sealed partial class DatabaseModelCompatibilityTests
{
    // 旧快照没有查询表达式和 PostgreSQL 的新增列。分别用已采用的隔离规则和迁移快照补足。
    private static Dictionary<string, string[]> FrozenEntities(string kind)
    {
        using var resource = typeof(DatabaseModelCompatibilityTests).Assembly
            .GetManifestResourceStream("CP6.Tests.Persistence.SqlServerD6074aaaContracts")!;
        using var frozen = JsonDocument.Parse(resource);
        Assert.Equal("d6074aaad3098b61adaeda902b92bf24b3eb0c04", frozen.RootElement.GetProperty("BaseSha").GetString());
        var contexts = frozen.RootElement.GetProperty("Contexts");
        Assert.Equal(ContextKinds.Order(), contexts.EnumerateObject().Select(p => p.Name).Order());
        var entities = contexts.GetProperty(kind).EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString()!.Split('\n'), StringComparer.Ordinal);
        Assert.Equal(kind switch { "Core" => 232, "Space" => 83, "IdentityPriority" => 4, "ErpIntegration" => 8,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)) }, entities.Count);
        return entities;
    }

    [Theory]
    [MemberData(nameof(Contexts))]
    public void Postgre_sql_matches_the_adopted_migration_snapshot(string kind)
    {
        using var context = DesignContext(kind, DatabaseProvider.PostgreSql);
        var assembly = context.GetService<IMigrationsAssembly>();
        Assert.Equal("CP6.Persistence.PostgreSql", assembly.Assembly.GetName().Name);
        Assert.NotEmpty(assembly.Migrations);
        var snapshot = Assert.IsAssignableFrom<ModelSnapshot>(assembly.ModelSnapshot).Model;
        var model = DesignModel(context);
        Assert.Equal(snapshot.GetEntityTypes().Select(e => e.Name).Order(), model.GetEntityTypes().Select(e => e.Name).Order());
        foreach (var expected in snapshot.GetEntityTypes())
        {
            var actual = AssertEntity(model, expected.Name);
            Assert.Equal(expected.GetProperties().Select(p => p.Name).Order(), actual.GetProperties().Select(p => p.Name).Order());
            foreach (var property in expected.GetProperties())
            {
                var current = AssertProperty(actual, property.Name);
                Assert.Equal(property.GetColumnType(), current.GetColumnType());
                Assert.Equal(property.GetMaxLength(), current.GetMaxLength());
                Assert.Equal(property.GetCollation(), current.GetCollation());
                Assert.Equal(property.IsNullable, current.IsNullable);
                Assert.Equal(property.IsConcurrencyToken, current.IsConcurrencyToken);
                Assert.Equal(property.ValueGenerated, current.ValueGenerated);
            }
        }
        // EF 逐表核对列、数据库默认值、键、约束、索引定义及过滤条件。
        Assert.False(context.Database.HasPendingModelChanges(), kind);
        var script = context.GetService<IMigrator>().GenerateScript();
        Assert.Contains(DatabaseMigrationProfile.For(new(DatabaseProvider.PostgreSql),
            Enum.Parse<DatabaseContextKind>(kind)).HistoryTable, script);
        Assert.All(assembly.Migrations.Keys, migration => Assert.Contains(migration, script));
    }

    [Theory]
    [MemberData(nameof(Contexts))]
    public void Postgre_sql_preserves_frozen_d6074aaa_entity_contract(string kind)
    {
        var frozen = FrozenEntities(kind);
        using var context = RuntimeContext(kind, DatabaseProvider.PostgreSql);
        var model = DesignModel(context);
        foreach (var (name, lines) in frozen)
            AssertOriginalEntity(lines, AssertEntity(model, name));
        var additions = model.GetEntityTypes().Where(e => !frozen.ContainsKey(e.Name)).Select(e => e.Name).ToArray();
        Assert.Equal(kind == "Core" ? new[] { "CP6.Core.Services.CrmIdentity.CrmIdentityTenantGeneration" } : [], additions);
    }

    private static void AssertOriginalEntity(string[] lines, IEntityType entity)
    {
        Assert.Equal(lines[0], entity.Name);
        Assert.Equal(lines[1], entity.GetSchema() ?? "");
        Assert.Equal(lines[2], entity.GetTableName());
        var keys = new List<string>();
        var relations = new List<string>();
        foreach (var line in lines.Skip(3))
        {
            var fields = line.Split(':', 2);
            var value = fields[1];
            switch (fields[0])
            {
                case "P":
                    AssertOriginalProperty(entity, value);
                    break;
                case "K":
                    keys.Add(entity.ClrType == typeof(ThreeWayMatch) && value == "False:MatchNo:AK_Pur_ThreeWayMatch_MatchNo"
                        ? "False:TenantId,MatchNo:AK_Pur_ThreeWayMatch_TenantId_MatchNo" : value);
                    break;
                case "FK":
                    relations.Add(entity.ClrType == typeof(ThreeWayMatchLine)
                        ? value.Replace("MatchNo->", "TenantId,MatchNo->").Replace(":MatchNo:", ":TenantId,MatchNo:")
                            .Replace("FK_Pur_ThreeWayMatchLine_Pur_ThreeWayMatch_MatchNo", "FK_Pur_ThreeWayMatchLine_TenantId_MatchNo")
                        : value);
                    break;
                case "IX":
                    AssertOriginalIndex(entity, value);
                    break;
                case "CK":
                    var check = value.Split(':', 2);
                    var current = Assert.Single(entity.GetCheckConstraints(), c => OriginalName(c) == check[0]);
                    Assert.Equal(check[1], current[PostgreSqlModelConfiguration.OriginalSqlAnnotation] as string);
                    foreach (var property in entity.GetProperties().Where(p => check[1].Contains($"[{ColumnName(p)}]")))
                        Assert.Contains($"\"{ColumnName(property)}\"", current.Sql);
                    break;
                default:
                    Assert.Fail($"未识别的冻结合同项：{fields[0]}");
                    break;
            }
        }
        Assert.Equal(keys.Order(), entity.GetKeys().Select(k => $"{KeyContract(k)}:{OriginalName(k)}").Order());
        Assert.Equal(relations.Order(), entity.GetForeignKeys().Select(k => $"{ForeignKeyContract(k)}:{OriginalName(k)}").Order());
        if (entity.ClrType == typeof(Wf_FlowFormTo))
        {
            var added = AssertProperty(entity, nameof(Wf_FlowFormTo.NativeTaskId));
            Assert.Equal(typeof(Guid?), added.ClrType);
            Assert.True(added.IsNullable);
            Assert.Equal("uuid", added.GetColumnType());
        }
    }

    private static string? OriginalName(IReadOnlyAnnotatable item) =>
        item.FindAnnotation(PostgreSqlModelConfiguration.OriginalNameAnnotation)?.Value as string;

    private static void AssertOriginalProperty(IEntityType entity, string value)
    {
        // 默认值可能带时间中的冒号，先按竖线切开，再解析最后的列及存储元数据。
        var fields = value.Split('|');
        Assert.Equal(8, fields.Length);
        var storage = fields[7].Split(':');
        Assert.Equal(5, storage.Length);
        fields[7] = storage[0];
        var current = AssertProperty(entity, fields[0]);
        if (storage[1] == "rowversion")
        {
            Assert.Equal("True", storage[2]);
            Assert.Equal("OnAddOrUpdate", storage[3]);
            fields[2] = "False";
            Assert.Equal("bytea", current.GetColumnType());
        }
        if (current.Name == nameof(InboundReceipt.OperatorCd) &&
            (entity.ClrType == typeof(InboundReceipt) || entity.ClrType == typeof(StockTransaction)))
        {
            Assert.Equal("20", fields[3]);
            fields[3] = "100";
        }
        Assert.Equal(string.Join("|", fields), PropertyFacets(current));
        Assert.Equal(bool.Parse(storage[2]), current.IsConcurrencyToken);
        Assert.Equal(storage[3], current.ValueGenerated.ToString());
        if (storage[1].StartsWith("decimal(", StringComparison.Ordinal))
            Assert.Equal(storage[1].Replace("decimal", "numeric").Replace(" ", ""), current.GetColumnType()!.Replace(" ", ""));
        if (storage[4] != "")
        {
            Assert.Equal("Latin1_General_100_BIN2", storage[4]);
            Assert.Equal("C", current.GetCollation());
        }
    }

    private static void AssertOriginalIndex(IEntityType entity, string value)
    {
        var parts = value.Split(':');
        Assert.Equal(4, parts.Length);
        if (parts[0] == "MatchNo" && (entity.ClrType == typeof(ThreeWayMatch) || entity.ClrType == typeof(ThreeWayMatchLine)))
        {
            Assert.Equal(entity.ClrType == typeof(ThreeWayMatch), bool.Parse(parts[1]));
            Assert.DoesNotContain(entity.GetIndexes(), i => PropertyNames(i.Properties) == "MatchNo");
            return;
        }
        var index = Assert.Single(entity.GetIndexes(), i => OriginalName(i) == parts[3]);
        Assert.Equal(parts[0], PropertyNames(index.Properties));
        Assert.Equal(bool.Parse(parts[1]), index.IsUnique);
        // LocationDraftV1:13 将冻结的库位唯一索引限定在非隔离行。
        var filter = parts[2];
        if (entity.ClrType == typeof(Location) && parts[3] == "IX_T_Location_LocationCd")
        {
            Assert.Empty(filter);
            filter = "NOT \"IsInitializationQuarantined\"";
            Assert.Equal(filter, index.GetFilter());
        }
        Assert.Equal(filter, index[PostgreSqlModelConfiguration.OriginalSqlAnnotation] as string ?? "");
        if (filter != "") Assert.False(string.IsNullOrWhiteSpace(index.GetFilter()));
    }

    private static void AssertTenantFilter(string kind, IEntityType entity)
    {
        var type = entity.ClrType;
        const string tenant = "(TenantId == CurrentTenantId)";
        const string shared = "((Scope == System) || (OwnerTenantId == CurrentTenantId))";
        var expected = kind switch
        {
            "Core" when type == typeof(Location) => $"({tenant} && !IsInitializationQuarantined)",
            "Core" when typeof(BaseTenantEntity).IsAssignableFrom(type) || type == typeof(Sys_Role) ||
                type == typeof(Sys_RoleMenu) || type == typeof(Sys_OperLog) => tenant,
            "Space" when type == typeof(SpaceAsset) || type == typeof(SpaceRackGenerationProfile) => $"(!IsDeleted && {shared})",
            "Space" when type == typeof(SpaceAssetVersion) || type == typeof(SpaceRackGenerationProfileVersion) => shared,
            "Space" when type == typeof(SpaceTenantAiWorkSlot) => tenant,
            "Space" when type == typeof(SpaceAiUsageRecord) => $"(({tenant} && !IsDeleted) && !ArchivedAtUtc.HasValue)",
            "Space" => $"({tenant} && !IsDeleted)",
            _ => null
        };
        var filter = entity.GetDeclaredQueryFilters().SingleOrDefault()?.Expression;
        var actual = filter is null ? null : Shape(filter.Body, filter.Parameters.Single());
        Assert.True(expected == actual, $"{entity.Name} 租户过滤不一致，期望 {expected}，实际 {actual}");

        static string Shape(Expression node, ParameterExpression row) => node switch
        {
            BinaryExpression { NodeType: ExpressionType.Equal } e => $"({Shape(e.Left, row)} == {Shape(e.Right, row)})",
            BinaryExpression { NodeType: ExpressionType.AndAlso } e => $"({Shape(e.Left, row)} && {Shape(e.Right, row)})",
            BinaryExpression { NodeType: ExpressionType.OrElse } e => $"({Shape(e.Left, row)} || {Shape(e.Right, row)})",
            UnaryExpression { NodeType: ExpressionType.Not } e => "!" + Shape(e.Operand, row),
            UnaryExpression { NodeType: ExpressionType.Convert, Operand.Type.IsEnum: true } e => Shape(e.Operand, row),
            MemberExpression e when e.Expression == row => e.Member.Name,
            MemberExpression { Member.Name: "HasValue", Expression: MemberExpression member } => Shape(member, row) + ".HasValue",
            MemberExpression { Member.Name: "CurrentTenantId", Expression: ConstantExpression { Value: CP6Context or SpaceContext } } => "CurrentTenantId",
            ConstantExpression { Value: 0 or SpaceAssetScope.System or SpaceRackGenerationProfileScope.System } => "System",
            _ => throw new InvalidOperationException($"未登记的租户过滤表达式：{node}")
        };
    }

    [Theory]
    [InlineData("K:True:", "K:False:")]
    [InlineData("FK:MatchNo->", "FK:WrongNo->")]
    [InlineData("IX:TenantId,MatchNo,LineNo:True:", "IX:MatchNo,TenantId,LineNo:True:")]
    [InlineData("IX:TenantId,MatchNo,LineNo:True:", "IX:TenantId,MatchNo,LineNo:False:")]
    [InlineData("P:Id|System.Guid|", "P:Id|System.String|")]
    [InlineData("P:Id|System.Guid|False|", "P:Id|System.Guid|True|")]
    [InlineData("|00000000-0000-0000-0000-000000000000|Id:", "|invalid|Id:")]
    public void Frozen_contract_rejects_one_changed_key_relation_index_type_nullability_or_default(string from, string to)
    {
        RejectChange(typeof(ThreeWayMatchLine), from, to);
    }

    [Fact]
    public void Frozen_contract_rejects_precision_version_collation_and_filter_drift()
    {
        RejectChange(typeof(ThreeWayMatch), "|9,6|0|MaxQtyVarPct:", "|9,5|0|MaxQtyVarPct:");
        RejectChange(typeof(ThreeWayMatch), ":rowversion:True:OnAddOrUpdate:", ":rowversion:False:OnAddOrUpdate:");
        RejectChange(typeof(CrmIdentitySnapshot), "Latin1_General_100_BIN2", "unregistered");
        RejectChange(typeof(Location), ":True::IX_T_Location_LocationCd", ":True:wrong:IX_T_Location_LocationCd");
    }

    private static void RejectChange(Type type, string from, string to)
    {
        using var context = RuntimeContext("Core", DatabaseProvider.PostgreSql);
        var entity = AssertEntity(DesignModel(context), type.FullName!);
        var lines = FrozenEntities("Core")[entity.Name];
        AssertOriginalEntity(lines, entity);
        var selected = Assert.Single(lines, l => l.Contains(from, StringComparison.Ordinal));
        lines[Array.IndexOf(lines, selected)] = selected.Replace(from, to, StringComparison.Ordinal);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertOriginalEntity(lines, entity));
    }
}
