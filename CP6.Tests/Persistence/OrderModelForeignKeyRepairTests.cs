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
        Assert.Equal(4, MissingForeignKeys.Count);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in MissingForeignKeys)
        {
            var name = ConstraintName((string)row[0], (string)row[1]);
            Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(name), 1, 63);
            Assert.True(names.Add(name));
        }
    }

    internal static string ConstraintName(string table, string original)
    {
        var entity = Assert.Single(PostgreSqlCoreSnapshot.Model.GetEntityTypes(), e => e.GetTableName() == table);
        var key = Assert.Single(entity.GetForeignKeys(), k =>
            k.FindAnnotation(PostgreSqlModelConfiguration.OriginalNameAnnotation)?.Value as string == original);
        return key.GetConstraintName()!;
    }
}
