using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261224010000_StockCapacityGroupRangesV1")]
public sealed class StockCapacityGroupRangesV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE cp6_capacity_v1.used_ranges
          DROP CONSTRAINT used_ranges_pkey,
          ADD CONSTRAINT used_ranges_pkey PRIMARY KEY
            (environment_id,sandbox_id,tenant_id,domain_key,share_key,operation_key,range_from);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("同一操作可使用多个不相交区间，只允许前滚修复。");
}
