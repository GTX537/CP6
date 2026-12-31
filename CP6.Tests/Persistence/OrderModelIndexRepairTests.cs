using CP6.Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CP6.Tests.Persistence;

public sealed class OrderModelIndexRepairTests
{
    public static TheoryData<string, string, string[]> MissingIndexes => new()
    {
        { "T_Order", "IX_T_Order_OrderType_IsDeleted", ["OrderType", "IsDeleted"] },
        { "T_Order", "IX_T_Order_Status_IsDeleted", ["Status", "IsDeleted"] },
        { "T_OrderDetail", "IX_T_OrderDetail_ApprovalStatus_IsDeleted", ["ApprovalStatus", "IsDeleted"] },
        { "T_OrderDetail", "IX_T_OrderDetail_CustomerDeliveryDate_IsDeleted", ["CustomerDeliveryDate", "IsDeleted"] },
        { "T_OrderDetail", "IX_T_OrderDetail_HaibaiNo2_HaibaiNo3", ["HaibaiNo2", "HaibaiNo3"] },
        { "T_OrderDetail", "IX_T_OrderDetail_ItemCd", ["ItemCd"] },
        { "T_OrderDetail", "IX_T_OrderDetail_McTransferFlg_IsDeleted", ["McTransferFlg", "IsDeleted"] },
        { "T_OrderDetail", "IX_T_OrderDetail_ProductCatBig_ProductCatMid_ProductCatSml", ["ProductCatBig", "ProductCatMid", "ProductCatSml"] },
        { "T_OrderMaterial", "IX_T_OrderMaterial_WebOrderNo_WebOrderDetailNo_SortOrder", ["WebOrderNo", "WebOrderDetailNo", "SortOrder"] },
        { "T_OrderProcess", "IX_T_OrderProcess_ProcessCd", ["ProcessCd"] },
        { "T_OrderProcess", "IX_T_OrderProcess_WebOrderNo_WebOrderDetailNo_SortOrder", ["WebOrderNo", "WebOrderDetailNo", "SortOrder"] },
        { "T_PlateMold", "IX_T_PlateMold_BaseCd_IsDeleted", ["BaseCd", "IsDeleted"] },
        { "T_PlateMold", "IX_T_PlateMold_PlaceCd", ["PlaceCd"] },
        { "T_PlateMold", "IX_T_PlateMold_ProcessCd", ["ProcessCd"] },
        { "T_PlateMold", "IX_T_PlateMold_RepresentativeProductCd", ["RepresentativeProductCd"] },
        { "T_PlateMold", "IX_T_PlateMold_StDate_EndDate", ["StDate", "EndDate"] },
        { "T_PlateMold", "IX_T_PlateMold_TypeClass", ["TypeClass"] },
        { "T_SheetUnitPrice", "IX_T_SheetUnitPrice_BaseCd_CustomerCd_IsDeleted", ["BaseCd", "CustomerCd", "IsDeleted"] },
        { "T_SheetUnitPrice", "IX_T_SheetUnitPrice_RevisionDate", ["RevisionDate"] },
        { "T_SheetUnitPriceEstimate", "IX_T_SheetUnitPriceEstimate_BaseCd_CustomerCd_IsDeleted", ["BaseCd", "CustomerCd", "IsDeleted"] },
        { "T_SheetUnitPriceEstimate", "IX_T_SheetUnitPriceEstimate_RevisionDate", ["RevisionDate"] }
    };

    [Theory]
    [MemberData(nameof(MissingIndexes))]
    public void Postgre_sql_snapshot_retains_each_nonunique_query_index(string table, string name, string[] columns)
    {
        var entity = Assert.Single(PostgreSqlCoreSnapshot.Model.GetEntityTypes(), entity => entity.GetTableName() == table);
        var index = Assert.Single(entity.GetIndexes(), index =>
            index.FindAnnotation(PostgreSqlModelConfiguration.OriginalNameAnnotation)?.Value as string == name);
        Assert.False(index.IsUnique);
        Assert.Null(index.GetFilter());
        Assert.True(index.IsDescending is null || index.IsDescending.All(descending => !descending));
        var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
        Assert.Equal(columns, index.Properties.Select(property => property.GetColumnName(store)));
    }

    [Fact]
    public void Same_name_guard_checks_the_complete_definition_without_destructive_ddl()
    {
        Assert.Equal(21, MissingIndexes.Count);
        var names = MissingIndexes.Select(row => (string)row[1]).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("IX_T_Order_WebOrderNo", names);
        Assert.DoesNotContain("UX_OrderDetail_OrderProduct", names);
        foreach (var row in MissingIndexes)
        {
            var entity = Assert.Single(PostgreSqlCoreSnapshot.Model.GetEntityTypes(), e => e.GetTableName() == (string)row[0]);
            var index = Assert.Single(entity.GetIndexes(), i => i.GetDatabaseName() == (string)row[1]);
            Assert.Null(index.FindAnnotation("Npgsql:IndexInclude"));
            Assert.Null(index.FindAnnotation("Npgsql:IndexMethod"));
        }
    }
}
