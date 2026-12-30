using System.Text.RegularExpressions;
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
        var statements = OrderModelIndexRepairSql.CreateStatements();
        Assert.Equal(21, statements.Count);
        Assert.All(statements, sql =>
        {
            foreach (var required in new[] { "i.type = 2", "i.is_unique = 0", "i.has_filter = 0", "i.filter_definition IS NULL",
                "i.is_disabled = 0", "i.is_hypothetical = 0", "i.ignore_dup_key = 0", "ic.key_ordinal > 0",
                "ic.is_included_column = 1", "ic.is_descending_key <> 0", "expected.key_ordinal", "c.name COLLATE Latin1_General_100_BIN2", "THROW 51039" })
                Assert.Contains(required, sql, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\b(?:DROP|REBUILD|DISABLE|DELETE|UPDATE)\b", sql);
        });
        Assert.DoesNotContain(statements, sql => sql.Contains("IX_T_Order_WebOrderNo", StringComparison.Ordinal));
        Assert.DoesNotContain(statements, sql => sql.Contains("UX_OrderDetail_OrderProduct", StringComparison.Ordinal));
    }
}
