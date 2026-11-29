using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261128223000_EngineeringBomMaterialsV1")]
public sealed class EngineeringBomMaterialsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE cp6_engineering_bom_v1.material_approvals (
          tenant_id uuid NOT NULL, bom_id uuid NOT NULL, revision bigint NOT NULL, operation_id uuid NOT NULL,
          body_bytes bytea NOT NULL, digest text NOT NULL CHECK (digest=encode(sha256(body_bytes),'hex')),
          PRIMARY KEY (tenant_id,bom_id,revision), UNIQUE (tenant_id,operation_id),
          FOREIGN KEY (tenant_id,bom_id,revision) REFERENCES cp6_engineering_bom_v1.versions);
        CREATE TABLE cp6_engineering_bom_v1.work_order_material_refs (
          tenant_id uuid NOT NULL, work_order_id uuid NOT NULL REFERENCES public."T_WorkOrder"("Id"),
          bom_id uuid NOT NULL, revision bigint NOT NULL, operation_id uuid NOT NULL, fixed_at timestamptz NOT NULL,
          work_order_no text NOT NULL, options_bytes bytea NOT NULL,
          PRIMARY KEY (tenant_id,work_order_id), UNIQUE (tenant_id,operation_id),
          FOREIGN KEY (tenant_id,bom_id,revision) REFERENCES cp6_engineering_bom_v1.material_approvals);
        CREATE FUNCTION cp6_engineering_bom_v1.check_material_work_order() RETURNS trigger
        LANGUAGE plpgsql AS $body$
        BEGIN
          PERFORM 1 FROM public."T_WorkOrder" w WHERE w."Id"=NEW.work_order_id AND w."TenantId"=NEW.tenant_id
            AND w."WorkOrderNo"=NEW.work_order_no FOR SHARE;
          IF NOT FOUND THEN RAISE EXCEPTION 'BOM_WORK_ORDER_IDENTITY_INVALID' USING ERRCODE='23503'; END IF;
          RETURN NEW;
        END $body$;
        CREATE TRIGGER material_ref_owner BEFORE INSERT ON cp6_engineering_bom_v1.work_order_material_refs
          FOR EACH ROW EXECUTE FUNCTION cp6_engineering_bom_v1.check_material_work_order();
        CREATE TRIGGER material_approval_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_engineering_bom_v1.material_approvals
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER material_ref_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_engineering_bom_v1.work_order_material_refs
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        REVOKE EXECUTE ON FUNCTION cp6_engineering_bom_v1.check_material_work_order() FROM PUBLIC;
        REVOKE ALL ON cp6_engineering_bom_v1.material_approvals,cp6_engineering_bom_v1.work_order_material_refs FROM PUBLIC;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("已固定的生产材料引用须前滚恢复。");
}
