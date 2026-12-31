using System.ComponentModel.DataAnnotations;
using System.Reflection;
using CP6.Core.Persistence;
using CP6.Entity.DomainModels.Erp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CP6.Tests.Persistence;

public sealed class QuotationAuditColumnCapacityRepairTests
{
    public static TheoryData<string, string> AuditColumns => new()
    {
        { "T_Quotation", "Creator" }, { "T_Quotation", "Modifier" },
        { "T_QuotationCalc", "Creator" }, { "T_QuotationCalc", "Modifier" },
        { "T_QuotationDetail", "Creator" }, { "T_QuotationDetail", "Modifier" }
    };

    [Theory]
    [MemberData(nameof(AuditColumns))]
    public void Frozen_model_and_inherited_attribute_require_nullable_unicode_100(string table, string column)
    {
        var entity = Assert.Single(PostgreSqlCoreSnapshot.Model.GetEntityTypes(), entity => entity.GetTableName() == table);
        var property = entity.FindProperty(column)!;
        Assert.Equal("public", entity.GetSchema() ?? "public");
        Assert.Equal(typeof(string), property.ClrType);
        Assert.True(property.IsNullable);
        Assert.Equal(100, property.GetMaxLength());
        Assert.Equal("bpchar", property.GetColumnType());
        Assert.Equal(column, property.GetColumnName(StoreObjectIdentifier.Table(table, entity.GetSchema())));
        Assert.False(property.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.Never, property.ValueGenerated);
        // 快照使用按名称映射的属性包，另从实际领域类型核对继承的长度约束。
        var clrType = table switch
        {
            "T_Quotation" => typeof(Quotation),
            "T_QuotationCalc" => typeof(QuotationCalc),
            "T_QuotationDetail" => typeof(QuotationDetail),
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };
        var member = clrType.GetProperty(column);
        Assert.NotNull(member);
        var annotation = member.GetCustomAttribute<MaxLengthAttribute>();
        Assert.NotNull(annotation);
        Assert.Equal(100, annotation.Length);
    }

    [Fact]
    public void Frozen_columns_have_six_independent_capacity_constraints()
    {
        Assert.Equal(6, AuditColumns.Count);
        Assert.Equal(6, AuditColumns.Select(row => (row[0], row[1])).Distinct().Count());
        foreach (var row in AuditColumns)
        {
            var table = (string)row[0];
            var column = (string)row[1];
            var entity = Assert.Single(PostgreSqlCoreSnapshot.Model.GetEntityTypes(), e => e.GetTableName() == table);
            var check = Assert.Single(entity.GetCheckConstraints(), c => c.Name == $"CK_{table}_{column}_Utf16Capacity");
            Assert.Contains($"bpcharsend(\"{column}\")", check.Sql);
            Assert.Contains("regexp_replace", check.Sql);
            Assert.EndsWith("<= 100", check.Sql);
        }
    }

    [Fact]
    public void Guards_check_native_metadata_raw_byte_capacity_and_preserve_collation_without_data_rewrites()
    {
        foreach (var row in AuditColumns)
        {
            var entity = Assert.Single(PostgreSqlCoreSnapshot.Model.GetEntityTypes(), e => e.GetTableName() == (string)row[0]);
            var column = entity.FindProperty((string)row[1])!;
            Assert.Equal("cp6_ci_as_provider_v1", column.GetCollation());
            Assert.Null(column.GetComputedColumnSql());
            Assert.Null(column.GetDefaultValueSql());
        }
    }
}
