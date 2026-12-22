using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220160000_ReservationDispositionsV1")]
public sealed class ReservationDispositionsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        -- 使用、终态、围栏和停止事项沿用原件表的权限及不可变约束。旧行与旧索引保持原样。
        ALTER TABLE cp6_reservation_v1.entries
          DROP CONSTRAINT reservation_step,
          ADD CONSTRAINT reservation_step CHECK (step IN
            ('register','draft','plan','prepare','commit','reject','successor','use','outcome','drain','expire','cancel')),
          ADD CONSTRAINT disposition_shape CHECK (
            (step NOT IN ('use','outcome','drain','expire','cancel') OR
             (reservation_id IS NOT NULL AND claim_id IS NOT NULL AND action_id IS NOT NULL AND
              revision IS NOT NULL AND revision>0 AND stock_id IS NULL)) AND
            (NOT (step IN ('use','cancel') OR (step='draft' AND kind='RELEASE_CLAIM')) OR
             (producer IS NOT NULL AND source_id IS NOT NULL)));
        CREATE UNIQUE INDEX source_disposition ON cp6_reservation_v1.entries(tenant_id,step,producer,source_id)
          WHERE step IN ('use','cancel') OR (step='draft' AND kind='RELEASE_CLAIM');
        CREATE UNIQUE INDEX use_terminal ON cp6_reservation_v1.entries(tenant_id,action_id) WHERE step='outcome';
        CREATE UNIQUE INDEX disposition_sequence ON cp6_reservation_v1.entries(tenant_id,request_id,revision)
          WHERE step IN ('drain','cancel','expire');
        CREATE UNIQUE INDEX expiry_item ON cp6_reservation_v1.entries(tenant_id,request_id) WHERE step='expire';
        CREATE INDEX registered_claim ON cp6_reservation_v1.entries(tenant_id,claim_id,step,reservation_id);
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("预留使用与处置原件只可前滚。");
}
