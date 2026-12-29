using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270105110000_PurchaseInspectionSuccessorCycleV1")]
public sealed class PurchaseInspectionSuccessorCycleV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 首轮原件不改写。新周期沿用任务的追加保护和直接授权，前驱必须随任务原件写入。
        ALTER TABLE cp6_wms_iqc_v1.tasks ADD CONSTRAINT iqc_cycle_predecessor CHECK (
            cycle = 1 OR coalesce(
                (convert_from(body,'UTF8')::jsonb #>> '{cycle,number}')::bigint = cycle AND
                (convert_from(body,'UTF8')::jsonb #>> '{cycle,approval,taskId}')::uuid <> id AND
                (convert_from(body,'UTF8')::jsonb #>> '{cycle,approval,state}') = 'APPROVED' AND
                (convert_from(body,'UTF8')::jsonb #>> '{cycle,range,part}')::uuid = part_id AND
                (convert_from(body,'UTF8')::jsonb #>> '{cycle,range,receipt}')::uuid = receipt_id, false));
        -- 决定按租户、环境和决定号查回，跨周期也不得重号。
        CREATE UNIQUE INDEX iqc_decision_identity ON cp6_wms_iqc_v1.dispositions(tenant_id,environment_id,decision_id)
            WHERE decision_id IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("检验后继周期只允许前滚。");
}
