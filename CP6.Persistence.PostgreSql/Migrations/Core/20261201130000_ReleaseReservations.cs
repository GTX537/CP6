using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261201130000_ReleaseReservations")]
public sealed class ReleaseReservations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_main_owner_v1.release_reservation_shares (
          environment_id uuid NOT NULL, tenant_id uuid NOT NULL, reserved_root uuid NOT NULL,
          authorization_id uuid NOT NULL, basis_digest text NOT NULL CHECK (basis_digest ~ '^[0-9a-f]{64}$'),
          granted numeric NOT NULL CHECK (granted > 0 AND granted < 'Infinity'::numeric),
          owner text GENERATED ALWAYS AS ('Main.Plm.ReleaseReservation.v1'::text) STORED,
          PRIMARY KEY (environment_id,tenant_id,reserved_root,basis_digest),
          FOREIGN KEY (tenant_id,owner,reserved_root)
            REFERENCES cp6_main_owner_v1.operations(tenant_id,owner,operation_id));
        CREATE INDEX release_reservation_lineage ON cp6_main_owner_v1.release_reservation_shares
          (environment_id,tenant_id,authorization_id,basis_digest);
        CREATE TRIGGER release_reservation_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
          ON cp6_main_owner_v1.release_reservation_shares
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        REVOKE ALL ON cp6_main_owner_v1.release_reservation_shares FROM PUBLIC;
        DO $grant$ DECLARE principal record; BEGIN
          FOR principal IN SELECT r.oid,r.rolname FROM pg_catalog.pg_roles r
            WHERE NOT r.rolsuper AND r.rolname !~ '^pg_'
              AND pg_catalog.has_table_privilege(r.oid,'cp6_main_owner_v1.operations','SELECT')
              AND NOT EXISTS (SELECT FROM pg_catalog.unnest(ARRAY['environment_id','tenant_id','dispatch_id','version','snapshot']) AS v(col)
                WHERE NOT pg_catalog.has_column_privilege(r.oid,'cp6_main_owner_v1.release_use_versions',v.col,'SELECT'))
              AND NOT EXISTS (SELECT FROM pg_catalog.unnest(ARRAY['environment_id','tenant_id','initiating_owner','execution_key',
                'actor_id','reserved_root','evidence_mode','input','digest','registered_at']) AS i(col)
                WHERE NOT pg_catalog.has_column_privilege(r.oid,'cp6_mes_execution_v1.intents',i.col,'SELECT'))
              AND pg_catalog.has_column_privilege(r.oid,'cp6_mes_execution_v1.closures','reserved_root','SELECT')
              AND pg_catalog.has_column_privilege(r.oid,'cp6_mes_execution_v1.closures','closed_at','SELECT')
          LOOP
            EXECUTE pg_catalog.format('GRANT SELECT ON cp6_main_owner_v1.release_reservation_shares TO %I',principal.rolname);
            IF pg_catalog.has_table_privilege(principal.oid,'cp6_main_owner_v1.operations','INSERT')
              AND pg_catalog.has_function_privilege(principal.oid,'cp6_mes_execution_v1.hold(uuid,uuid,text)','EXECUTE') THEN
              EXECUTE pg_catalog.format('GRANT INSERT ON cp6_main_owner_v1.release_reservation_shares TO %I',principal.rolname);
            END IF;
          END LOOP;
        END $grant$;
        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
          SELECT gen_random_uuid(),m."MenuId",'reserve','登记或封闭执行预约',6,t."Id",LOCALTIMESTAMP
          FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
          WHERE m."MenuKey"='plm-release-use' AND NOT EXISTS (
            SELECT FROM public."Sys_MenuAction" a WHERE a."TenantId"=t."Id" AND a."MenuId"=m."MenuId" AND a."ActionCode"='reserve');
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("预约原件和未结份额须保留，请使用前向迁移。");
}
