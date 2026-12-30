using System.Text.RegularExpressions;
using CP6.Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CP6.Tests.Persistence;

public sealed class OrderModelForeignKeyRepairTests
{
    public static TheoryData<string, string, string, string[]> MissingForeignKeys => new()
    {
        { "T_OrderDetail", "FK_T_OrderDetail_T_Order_WebOrderNo", "T_Order", ["WebOrderNo"] },
        { "T_OrderMaterial", "FK_T_OrderMaterial_T_OrderDetail_WebOrderNo_WebOrderDetailNo_ProductCd", "T_OrderDetail", ["WebOrderNo", "WebOrderDetailNo", "ProductCd"] },
        { "T_OrderProcess", "FK_T_OrderProcess_T_OrderDetail_WebOrderNo_WebOrderDetailNo_ProductCd", "T_OrderDetail", ["WebOrderNo", "WebOrderDetailNo", "ProductCd"] },
        { "T_OrderProcessNote", "FK_T_OrderProcessNote_T_OrderDetail_WebOrderNo_WebOrderDetailNo_ProductCd", "T_OrderDetail", ["WebOrderNo", "WebOrderDetailNo", "ProductCd"] }
    };

    [Theory]
    [MemberData(nameof(MissingForeignKeys))]
    public void Frozen_snapshot_has_each_required_global_business_key_cascade(string table, string name, string principal, string[] columns)
    {
        var entity = Assert.Single(PostgreSqlCoreSnapshot.Model.GetEntityTypes(), entity => entity.GetTableName() == table);
        var foreignKey = Assert.Single(entity.GetForeignKeys(), key =>
            key.FindAnnotation(PostgreSqlModelConfiguration.OriginalNameAnnotation)?.Value as string == name);
        Assert.Equal("public", entity.GetSchema() ?? "public");
        Assert.Equal(principal, foreignKey.PrincipalEntityType.GetTableName());
        Assert.Equal("public", foreignKey.PrincipalEntityType.GetSchema() ?? "public");
        Assert.True(foreignKey.IsRequired);
        Assert.False(foreignKey.IsUnique);
        Assert.Equal(DeleteBehavior.Cascade, foreignKey.DeleteBehavior);
        Assert.False(foreignKey.PrincipalKey.IsPrimaryKey());
        var childStore = StoreObjectIdentifier.Table(table, entity.GetSchema());
        var principalStore = StoreObjectIdentifier.Table(principal, foreignKey.PrincipalEntityType.GetSchema());
        Assert.Equal(columns, foreignKey.Properties.Select(property => property.GetColumnName(childStore)));
        Assert.Equal(columns, foreignKey.PrincipalKey.Properties.Select(property => property.GetColumnName(principalStore)));
        Assert.DoesNotContain(foreignKey.Properties, property => property.Name == "TenantId");
    }

    [Fact]
    public void Existing_object_guard_validates_each_fk_without_rewriting_data_or_constraints()
    {
        var statements = OrderModelForeignKeyRepairSql.CreateStatements();
        Assert.Equal(4, statements.Count);
        Assert.All(statements, sql =>
        {
            foreach (var required in new[] { "FROM sys.objects", "schema_id = SCHEMA_ID(N'dbo')", "fk.parent_object_id = @cp6_child_object_id",
                "fk.referenced_object_id = @cp6_principal_object_id", "fk.delete_referential_action = 1", "fk.update_referential_action = 0",
                "fk.is_disabled = 0", "fk.is_not_trusted = 0", "fk.is_not_for_replication = 0", "fkc.constraint_object_id = fk.object_id",
                "fkc.constraint_column_id = expected.ordinal", "child.column_id IS NULL OR principal.column_id IS NULL", "COLLATE Latin1_General_100_BIN2", "THROW 51041" })
                Assert.Contains(required, sql, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\b(?:DROP|NOCHECK|REBUILD|DISABLE|CREATE\s+UNIQUE|DELETE\s+FROM|INSERT\s+INTO)\b", sql);
            Assert.DoesNotContain("TenantId", sql, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(sql, @"\bALTER\s+TABLE\b"));
            Assert.DoesNotContain("ALTER TABLE", sql[(sql.IndexOf("ELSE IF NOT EXISTS", StringComparison.Ordinal))..], StringComparison.Ordinal);
        });
    }
}
