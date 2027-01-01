using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270126100000_TransferReservedNumbersV1")]
public sealed class TransferReservedNumbersV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 通用计划可能只用公共列过滤整个签发史。单独按原号定位，再由原查询核租户、所有方和合同。
        CREATE INDEX tf_prepare_number ON cp6_main_owner_v1.operations USING btree
            ((audit_json->'Move'->>'PrepareOperationId'))
            WHERE audit_json->>'permission'='managed-issue';
        CREATE INDEX tf_execute_number ON cp6_main_owner_v1.operations USING btree
            ((audit_json->'Move'->>'ExecuteOperationId'))
            WHERE audit_json->>'permission'='managed-issue';
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("调拨占号索引只允许前滚。");
}
