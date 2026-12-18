using CP6.Persistence.PostgreSql.Migrations.Core;
using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Space;

[DbContext(typeof(SpaceContext)), Migration("20261216030100_SpaceWarehouseFencesV1")]
public sealed class SpaceWarehouseFencesV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql(WarehouseSpaceFencesV1.InstallSql);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("Space 用仓保护仅支持前滚修复。");
}
