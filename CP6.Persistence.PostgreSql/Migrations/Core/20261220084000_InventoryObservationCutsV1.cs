using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220084000_InventoryObservationCutsV1")]
public sealed class InventoryObservationCutsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        -- 同一专业版本可在后继切点首次满足权属条件。保留原头摘要唯一约束及头、效果的复合外键。
        ALTER TABLE cp6_fin_inv_v1.observations
          DROP CONSTRAINT observations_pkey,
          ADD PRIMARY KEY(tenant_id,ledger_id,part_id,revision,observed_at);
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("库存权属观察只允许前滚。");
}
