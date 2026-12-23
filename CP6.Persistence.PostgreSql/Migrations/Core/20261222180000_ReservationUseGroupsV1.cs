using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261222180000_ReservationUseGroupsV1")]
public sealed class ReservationUseGroupsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        -- 原件、命令、审计和直接授权不变。缺席与登记共享执行子槽，不能各成功一次。
        ALTER TABLE cp6_reservation_v1.entries DROP CONSTRAINT reservation_step,
          ADD CONSTRAINT reservation_step CHECK (step IN
            ('register','draft','plan','prepare','commit','reject','successor','use','outcome','drain','expire','cancel',
             'useGroup','useSlot','unknown','absent')),
          ADD CONSTRAINT use_group_shape CHECK (step NOT IN ('useGroup','useSlot','unknown','absent') OR
            (reservation_id IS NOT NULL AND claim_id IS NOT NULL AND action_id IS NOT NULL AND stock_id IS NULL
             AND revision IS NOT NULL AND ((step='unknown' AND revision=2) OR
              (step<>'unknown' AND revision=1 AND producer IS NOT NULL AND source_id IS NOT NULL))));
        DROP INDEX cp6_reservation_v1.source_disposition;
        CREATE UNIQUE INDEX source_disposition ON cp6_reservation_v1.entries(tenant_id,step,producer,source_id)
          WHERE step='cancel' OR (step='draft' AND kind='RELEASE_CLAIM');
        CREATE UNIQUE INDEX use_decision ON cp6_reservation_v1.entries(tenant_id,producer,source_id,claim_id)
          WHERE step IN ('use','absent');
        CREATE UNIQUE INDEX use_registration ON cp6_reservation_v1.entries(tenant_id,step,producer,source_id)
          WHERE step IN ('useGroup','useSlot');
        CREATE UNIQUE INDEX use_protection ON cp6_reservation_v1.entries(tenant_id,action_id) WHERE step='unknown';
        CREATE UNIQUE INDEX use_revision ON cp6_reservation_v1.entries(tenant_id,action_id,revision)
          WHERE step IN ('use','unknown','outcome');

        -- 历史单笔只补原键索引，不重发事件，不伪造发送状态。异常旧键使迁移整笔失败。
        INSERT INTO cp6_reservation_v1.entries
          (tenant_id,id,request_id,action_id,environment_id,actor_id,mode,step,reservation_id,claim_id,
           producer,source_id,revision,body)
        SELECT tenant_id,gen_random_uuid(),request_id,id,environment_id,actor_id,mode,'useSlot',reservation_id,
          claim_id,producer,convert_from(body,'UTF8')::jsonb->'input'->>'useRequestKey',1,body
        FROM cp6_reservation_v1.entries WHERE step='use';
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("预留使用组及永久关闭记录只可前滚。");
}
