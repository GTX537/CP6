using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

// 原主键按事件号查重。自动续办按租户和收货单查找触发事件，不扫描历史应用事件。
[DbContext(typeof(CP6Context)), Migration("20270110100000_GoodsReceiptResumeIndexV1")]
public sealed class GoodsReceiptResumeIndexV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE INDEX gr_resume_receipt_events ON cp6_pur_gr_v1.acceptance_outbox(tenant_id,receipt_id,kind,event_id)
            WHERE kind IN ('QUALITY_RECEIVED','SCOPE_CHANGED');
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("收货续办索引只允许前滚修订。");
}
