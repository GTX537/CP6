using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220024500_ReservationCreateSuccessorsV1")]
public sealed class ReservationCreateSuccessorsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        -- 原 single_creation 仍约束每个请求只有一个建立意图。拒绝、后继均追加，旧准备和回执不回写。
        ALTER TABLE cp6_reservation_v1.entries
          ADD COLUMN successor_of uuid,
          DROP CONSTRAINT entries_step_check,
          ADD CONSTRAINT reservation_step CHECK (step IN ('register','draft','plan','prepare','commit','reject','successor')),
          ADD CONSTRAINT reservation_successor_shape CHECK (
              (step='successor')=(successor_of IS NOT NULL) AND
              (step NOT IN ('successor','reject') OR
               (kind IS NOT DISTINCT FROM 'CREATE_CLAIM' AND action_id IS NOT NULL AND claim_id IS NOT NULL AND stock_id IS NULL)) AND
              (step<>'successor' OR (id=action_id AND id<>successor_of))),
          ADD CONSTRAINT reservation_predecessor FOREIGN KEY (tenant_id,successor_of)
            REFERENCES cp6_reservation_v1.entries(tenant_id,id);
        CREATE UNIQUE INDEX reservation_single_successor ON cp6_reservation_v1.entries(tenant_id,successor_of)
          WHERE successor_of IS NOT NULL;
        CREATE UNIQUE INDEX reservation_action_terminal ON cp6_reservation_v1.entries(tenant_id,action_id)
          WHERE step IN ('reject','commit');
        CREATE UNIQUE INDEX reservation_one_grant ON cp6_reservation_v1.entries(tenant_id,request_id)
          WHERE step='commit' AND kind='CREATE_CLAIM';
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("预留动作的终态和后继只允许前滚。");
}
