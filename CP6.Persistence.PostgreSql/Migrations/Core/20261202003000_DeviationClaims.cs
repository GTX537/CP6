using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261202003000_DeviationClaims")]
public sealed class DeviationClaims : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_main_owner_v1.deviation_claim_originals (
          environment_id uuid NOT NULL, tenant_id uuid NOT NULL, execution_key text COLLATE "C" NOT NULL,
          reserved_root uuid NOT NULL, actor_id uuid NOT NULL, execution_digest text NOT NULL CHECK (execution_digest ~ '^[0-9a-f]{64}$'),
          owner text GENERATED ALWAYS AS ('Main.Plm.DeviationClaim.v1'::text) STORED,
          PRIMARY KEY (environment_id,tenant_id,execution_key), UNIQUE (environment_id,tenant_id,reserved_root),
          FOREIGN KEY (tenant_id,owner,reserved_root) REFERENCES cp6_main_owner_v1.operations);
        CREATE TABLE cp6_main_owner_v1.deviation_claim_shares (
          environment_id uuid NOT NULL, tenant_id uuid NOT NULL, reserved_root uuid NOT NULL,
          scope_id uuid NOT NULL, claim_id uuid NOT NULL, basis_digest text NOT NULL,
          exposure numeric NOT NULL CHECK (exposure > 0 AND exposure < 'Infinity'::numeric),
          range_from numeric NOT NULL CHECK (range_from >= 0),
          range_to numeric NOT NULL CHECK (range_to > range_from AND range_to < 'Infinity'::numeric),
          range_basis text NOT NULL CHECK (range_basis ~ '^[0-9a-f]{64}$'),
          PRIMARY KEY (environment_id,tenant_id,reserved_root,scope_id),
          UNIQUE (environment_id,tenant_id,claim_id),
          FOREIGN KEY (environment_id,tenant_id,reserved_root,basis_digest)
            REFERENCES cp6_main_owner_v1.release_reservation_shares,
          FOREIGN KEY (tenant_id,scope_id) REFERENCES cp6_main_owner_v1.deviation_scopes,
          FOREIGN KEY (environment_id,tenant_id,reserved_root)
            REFERENCES cp6_main_owner_v1.deviation_claim_originals(environment_id,tenant_id,reserved_root));
        CREATE INDEX deviation_claim_exposure ON cp6_main_owner_v1.deviation_claim_shares(environment_id,tenant_id,scope_id,range_from,range_to);
        CREATE TRIGGER deviation_claim_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
          ON cp6_main_owner_v1.deviation_claim_shares
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER deviation_claim_original_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
          ON cp6_main_owner_v1.deviation_claim_originals
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        REVOKE ALL ON cp6_main_owner_v1.deviation_claim_shares, cp6_main_owner_v1.deviation_claim_originals FROM PUBLIC;
        DO $grant$ DECLARE principal record; BEGIN
          FOR principal IN SELECT oid,rolname FROM pg_catalog.pg_roles r
            WHERE NOT r.rolsuper AND r.rolname !~ '^pg_'
              AND pg_catalog.has_table_privilege(r.oid,'cp6_main_owner_v1.operations','SELECT')
              AND NOT EXISTS (SELECT FROM pg_catalog.unnest(ARRAY['tenant_id','scope_id','creator_id','source_id','position_key']) col
                WHERE NOT pg_catalog.has_column_privilege(r.oid,'cp6_main_owner_v1.deviation_scopes',col,'SELECT'))
              AND NOT EXISTS (SELECT FROM pg_catalog.unnest(ARRAY['tenant_id','scope_id','version','snapshot']) col
                WHERE NOT pg_catalog.has_column_privilege(r.oid,'cp6_main_owner_v1.deviation_versions',col,'SELECT'))
          LOOP
            -- 既有 DEV 可读角色只需在原谱系计算当前 H，无须读取 REL 或获取新增动作。
            EXECUTE pg_catalog.format('GRANT SELECT(environment_id,tenant_id,scope_id,exposure) ON cp6_main_owner_v1.deviation_claim_shares TO %I',principal.rolname);
            IF EXISTS (SELECT FROM pg_catalog.unnest(ARRAY['environment_id','tenant_id','reserved_root','authorization_id','basis_digest','granted']) col
                WHERE NOT pg_catalog.has_column_privilege(principal.oid,'cp6_main_owner_v1.release_reservation_shares',col,'SELECT')) THEN
              CONTINUE;
            END IF;
            EXECUTE pg_catalog.format('GRANT SELECT ON cp6_main_owner_v1.deviation_claim_shares,cp6_main_owner_v1.deviation_claim_originals TO %I',principal.rolname);
            IF pg_catalog.has_table_privilege(principal.oid,'cp6_main_owner_v1.operations','INSERT')
              AND pg_catalog.has_function_privilege(principal.oid,'cp6_mes_execution_v1.hold(uuid,uuid,text)','EXECUTE') THEN
              EXECUTE pg_catalog.format('GRANT INSERT ON cp6_main_owner_v1.deviation_claim_shares,cp6_main_owner_v1.deviation_claim_originals TO %I',principal.rolname);
            END IF;
          END LOOP;
        END $grant$;
        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
          SELECT gen_random_uuid(),m."MenuId",'claim','登记偏离最大暴露',8,t."Id",LOCALTIMESTAMP
          FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
          WHERE m."MenuKey"='plm-engineering-deviation' AND NOT EXISTS (
            SELECT FROM public."Sys_MenuAction" a WHERE a."TenantId"=t."Id" AND a."MenuId"=m."MenuId" AND a."ActionCode"='claim');
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("偏离占额和原决定须保留，请使用前向迁移。");
}
