using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261216035500_SupplyCutV1")]
public sealed class SupplyCutV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_plan_supply_v1;
        REVOKE ALL ON SCHEMA cp6_plan_supply_v1 FROM PUBLIC;

        CREATE TABLE cp6_plan_supply_v1.pages (
          tenant_id uuid NOT NULL, id uuid NOT NULL, scope_key text NOT NULL, item_cd text NOT NULL,
          body bytea NOT NULL, digest text NOT NULL, received_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          written_by xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,id), UNIQUE(tenant_id,scope_key,digest),
          CHECK (length(scope_key)=64 AND length(digest)=64 AND octet_length(body)>0));
        CREATE INDEX supply_pages_item ON cp6_plan_supply_v1.pages(tenant_id,item_cd);

        -- 原件按租户和原生版本唯一。窗口只决定哪些来源页参加查询。
        CREATE TABLE cp6_plan_supply_v1.native_facts (
          tenant_id uuid NOT NULL, owner text COLLATE "C" NOT NULL,
          object_id uuid NOT NULL, line_id uuid NOT NULL, version integer NOT NULL CHECK (version>0),
          body bytea NOT NULL CHECK (octet_length(body)>0), digest text NOT NULL CHECK (length(digest)=64),
          PRIMARY KEY(tenant_id,owner,object_id,line_id,version));

        -- 同版异体仍保留来源页和异体摘要，其他窗口只需查冲突是否存在。
        CREATE TABLE cp6_plan_supply_v1.page_facts (
          tenant_id uuid NOT NULL, page_id uuid NOT NULL, owner text COLLATE "C" NOT NULL,
          object_id uuid NOT NULL, line_id uuid NOT NULL, version integer NOT NULL,
          digest text NOT NULL CHECK (length(digest)=64), conflicting boolean NOT NULL,
          written_by xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,page_id,owner,object_id,line_id,version,digest),
          FOREIGN KEY(tenant_id,page_id) REFERENCES cp6_plan_supply_v1.pages(tenant_id,id));
        CREATE INDEX supply_native_conflicts ON cp6_plan_supply_v1.page_facts
          (tenant_id,owner,object_id,line_id,version) WHERE conflicting;

        CREATE TABLE cp6_plan_supply_v1.cuts (
          tenant_id uuid NOT NULL, id uuid NOT NULL, scope_key text NOT NULL, item_cd text NOT NULL,
          frontier text NOT NULL, digest text NOT NULL, body bytea NOT NULL,
          written_by xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,id), UNIQUE(tenant_id,scope_key,frontier),
          CHECK (length(scope_key)=64 AND length(digest)=64 AND length(frontier)=64 AND octet_length(body)>0));
        CREATE INDEX supply_cuts_item ON cp6_plan_supply_v1.cuts(tenant_id,item_cd);

        DO $acl$
        DECLARE target text; entry record;
        BEGIN
          FOR entry IN SELECT DISTINCT rolname FROM pg_catalog.pg_namespace n
            CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE n.oid='cp6_plan_supply_v1'::regnamespace AND a.grantee<>n.nspowner
          LOOP
            EXECUTE pg_catalog.format('REVOKE ALL ON SCHEMA cp6_plan_supply_v1 FROM %I',entry.rolname);
          END LOOP;
          FOREACH target IN ARRAY ARRAY['pages','native_facts','page_facts','cuts'] LOOP
            EXECUTE pg_catalog.format('REVOKE ALL ON cp6_plan_supply_v1.%I FROM PUBLIC',target);
            FOR entry IN SELECT DISTINCT rolname FROM pg_catalog.pg_class c
              CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
              WHERE c.relnamespace='cp6_plan_supply_v1'::regnamespace AND c.relname=target AND a.grantee<>c.relowner
            LOOP
              EXECUTE pg_catalog.format('REVOKE ALL ON cp6_plan_supply_v1.%I FROM %I',target,entry.rolname);
            END LOOP;
            FOR entry IN SELECT DISTINCT r.rolname,a.privilege_type FROM pg_catalog.pg_class c
              JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
              WHERE c.oid='public."Plan_MrpRun"'::regclass AND a.privilege_type IN ('SELECT','INSERT')
                AND EXISTS (SELECT FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) u
                  WHERE u.grantee IN (0,a.grantee) AND u.privilege_type='USAGE')
            LOOP
              EXECUTE pg_catalog.format('GRANT USAGE ON SCHEMA cp6_plan_supply_v1 TO %I',entry.rolname);
              EXECUTE pg_catalog.format('GRANT %s ON cp6_plan_supply_v1.%I TO %I',entry.privilege_type,target,entry.rolname);
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("已接收的来源页和供给切点只支持前滚。");
}
