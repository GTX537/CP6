using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220231000_KitPlanningV1")]
public sealed class KitPlanningV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_kit_plan_v1;
        CREATE TABLE cp6_kit_plan_v1.versions (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, object_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision>0), operation_id uuid NOT NULL, creator_id uuid NOT NULL,
            kind text NOT NULL CHECK (kind IN ('DEFINITION','ORDER')), sku text NOT NULL,
            state text NOT NULL CHECK (state IN ('DRAFT','ACTIVE','RETIRED','PREPARED','APPROVED','CANCELLED')),
            body bytea NOT NULL, digest text NOT NULL CHECK (digest=encode(sha256(body),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id() CHECK (writer_xid=pg_current_xact_id()),
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,environment_id,object_id,revision), UNIQUE(tenant_id,operation_id)
        );
        CREATE UNIQUE INDEX kit_definition_sku ON cp6_kit_plan_v1.versions(tenant_id,environment_id,sku)
          WHERE kind='DEFINITION' AND revision=1;
        -- 仅追加。清掉包括默认 ACL 在内的额外授权，按业务原件的直接持有人取交集。
        REVOKE ALL ON SCHEMA cp6_kit_plan_v1 FROM PUBLIC;
        REVOKE ALL ON cp6_kit_plan_v1.versions FROM PUBLIC;
        DO $kit$
        DECLARE r record;
        BEGIN
          FOR r IN SELECT DISTINCT p.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
              JOIN pg_roles p ON p.oid=a.grantee WHERE n.nspname='cp6_kit_plan_v1' AND a.grantee<>n.nspowner
          LOOP EXECUTE format('REVOKE ALL ON SCHEMA cp6_kit_plan_v1 FROM %I',r.rolname); END LOOP;
          FOR r IN SELECT DISTINCT p.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles p ON p.oid=a.grantee WHERE c.oid='cp6_kit_plan_v1.versions'::regclass AND a.grantee<>c.relowner
          LOOP EXECUTE format('REVOKE ALL ON cp6_kit_plan_v1.versions FROM %I',r.rolname); END LOOP;
          FOR r IN SELECT p.rolname,bool_or(c.oid='cp6_main_owner_v1.operations'::regclass AND a.privilege_type='INSERT') AS writer
            FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles p ON p.oid=a.grantee
            WHERE c.oid IN ('public."T_KitMaster"'::regclass,'public."T_KitOrder"'::regclass,
                'cp6_stock_posting_v1.source_cuts'::regclass,'cp6_main_owner_v1.operations'::regclass)
              AND (SELECT count(DISTINCT n.oid) FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) g
                   WHERE n.nspname IN ('cp6_main_owner_v1','cp6_stock_posting_v1')
                     AND g.grantee=a.grantee AND g.privilege_type='USAGE')=2
            GROUP BY p.rolname HAVING count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='SELECT')=4
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_kit_plan_v1 TO %I',r.rolname);
            EXECUTE format('GRANT SELECT ON cp6_kit_plan_v1.versions TO %I',r.rolname);
            IF r.writer THEN EXECUTE format('GRANT INSERT ON cp6_kit_plan_v1.versions TO %I',r.rolname); END IF;
          END LOOP;
        END $kit$;
        INSERT INTO public."Sys_MenuAction" ("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",v.code,v.name,0,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('prepare','冻结套件计划'),('approve','批准套件计划')) AS v(code,name)
        WHERE m."MenuKey"='wms-kitting' AND NOT EXISTS
          (SELECT FROM public."Sys_MenuAction" a WHERE a."TenantId"=t."Id" AND a."MenuId"=m."MenuId" AND a."ActionCode"=v.code);
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("套件计划原件只允许前滚修复。");
}
