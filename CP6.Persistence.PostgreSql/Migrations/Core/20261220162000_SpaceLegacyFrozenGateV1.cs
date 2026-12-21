using CP6.Core.EFDbContext;
using CP6.Persistence.PostgreSql.Migrations.Space;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220162000_SpaceLegacyFrozenGateV1")]
public sealed class SpaceLegacyFrozenGateV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Space 先安装时，由后到的 Core 补齐旧表保护及原件权限。
        migrationBuilder.Sql(SpaceFrozenWriteGateV1.Legacy);
        migrationBuilder.Sql(SpaceFrozenWriteGateV1.Grants);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("旧设计写门只能前滚。");
}
