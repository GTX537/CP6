using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261208165000_MesWorkOrderIntakeV1")]
public sealed class MesWorkOrderIntakeV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_mes_work_order_intake_v1;
        REVOKE ALL ON SCHEMA cp6_mes_work_order_intake_v1 FROM PUBLIC;

        -- 以触发器原行的租户和根为边界。旧写者无需获得新日志读取权限。
        CREATE FUNCTION cp6_mes_work_order_intake_v1.guard_legacy_write()
        RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp
        AS $guard$
        DECLARE frozen public."T_WorkOrder"%ROWTYPE;
        BEGIN
          IF TG_RELID <> 'public."T_WorkOrder"'::regclass OR TG_LEVEL <> 'ROW' THEN
            RAISE EXCEPTION 'WORK_ORDER_INTAKE_TRIGGER_SCOPE' USING ERRCODE = '42501';
          END IF;

          IF TG_OP = 'UPDATE'
              AND pg_catalog.current_setting('cp6.mes_legacy_graph_edit_v1', true) IS DISTINCT FROM OLD."Id"::text THEN
            -- 按原类型比较冻结投影。工单的生命周期、实际量、实际时间与写入审计继续走旧 Owner。
            frozen := NEW;
            frozen."Status" := OLD."Status";
            frozen."CompletedQty" := OLD."CompletedQty";
            frozen."DefectQty" := OLD."DefectQty";
            frozen."ActualStartDate" := OLD."ActualStartDate";
            frozen."ActualEndDate" := OLD."ActualEndDate";
            frozen."Modifier" := OLD."Modifier";
            frozen."ModifyDate" := OLD."ModifyDate";
            frozen."RowVersion" := OLD."RowVersion";
            -- 旧取消会向备注追加取消原因。
            IF NEW."Status" = 9 AND OLD."Status" <> 9 THEN
              frozen."Remarks" := OLD."Remarks";
            END IF;
            IF frozen IS NOT DISTINCT FROM OLD THEN
              RETURN NEW;
            END IF;
          END IF;

          IF EXISTS (
              SELECT FROM cp6_main_owner_v1.operations o
              WHERE o.tenant_id = OLD."TenantId" AND o.owner = 'Main.Mes.WorkOrderIntake.v1'
                AND o.operation_id = OLD."Id" AND o.state = 'COMMITTED'
          ) THEN
            RAISE EXCEPTION 'WORK_ORDER_INTAKE_LEGACY_WRITE_FORBIDDEN'
              USING ERRCODE = '23514', CONSTRAINT = 'mes_work_order_intake_legacy_write';
          END IF;
          IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
          RETURN NEW;
        END
        $guard$;

        REVOKE ALL ON FUNCTION cp6_mes_work_order_intake_v1.guard_legacy_write() FROM PUBLIC;
        DO $acl$
        DECLARE role_name name;
        BEGIN
          FOR role_name IN
            SELECT roles.rolname FROM pg_catalog.pg_proc proc
              CROSS JOIN LATERAL pg_catalog.aclexplode(proc.proacl) acl
              JOIN pg_catalog.pg_roles roles ON roles.oid = acl.grantee
            WHERE proc.oid = 'cp6_mes_work_order_intake_v1.guard_legacy_write()'::regprocedure
              AND acl.grantee <> proc.proowner
          LOOP
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_mes_work_order_intake_v1.guard_legacy_write() FROM %I', role_name);
          END LOOP;
        END
        $acl$;

        CREATE TRIGGER mes_work_order_intake_legacy_write
          BEFORE UPDATE OR DELETE ON public."T_WorkOrder"
          FOR EACH ROW EXECUTE FUNCTION cp6_mes_work_order_intake_v1.guard_legacy_write();
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("真实工单与冻结快照只允许前向迁移。");
}
