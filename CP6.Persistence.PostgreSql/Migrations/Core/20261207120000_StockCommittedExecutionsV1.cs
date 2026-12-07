using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261207120000_StockCommittedExecutionsV1")]
public sealed class StockCommittedExecutionsV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 原执行在 ALTER 的关系锁取得后均已提交，旧记录以这次迁移的事务作为起始可读水位。
        -- 新记录使用顶层事务 ID，即使由保存点内的参加者写入，也以外层提交为准。
        ALTER TABLE cp6_stock_posting_v1.executions
          ADD COLUMN writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id();
        ALTER TABLE cp6_stock_posting_v1.claim_spends
          ADD COLUMN reverses_issue uuid NULL,
          ADD CONSTRAINT stock_claim_restore_original CHECK (
            reverses_issue IS NULL OR (state='RESERVED' AND reverses_issue<>terminal_id)),
          ADD CONSTRAINT stock_claim_restore_execution FOREIGN KEY(tenant_id,terminal_owner,reverses_issue)
            REFERENCES cp6_stock_posting_v1.executions(tenant_id,terminal_owner,terminal_id);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("库存提交水位迁移只支持前滚。");
}
