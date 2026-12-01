using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261129232500_EngineeringReleaseIntents")]
public sealed class EngineeringReleaseIntents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_engineering_baseline_v1.release_intents (
          environment_id uuid NOT NULL, tenant_id uuid NOT NULL, operation_id uuid NOT NULL, baseline_id uuid NOT NULL,
          journal text NOT NULL DEFAULT 'Main.Plm.EngineeringBaseline.release.v1' CHECK (journal='Main.Plm.EngineeringBaseline.release.v1'),
          payload bytea NOT NULL CHECK (octet_length(payload) BETWEEN 2 AND 65536),
          digest text NOT NULL CHECK (digest=encode(sha256(payload),'hex')),
          PRIMARY KEY (environment_id,tenant_id,operation_id),
          FOREIGN KEY (environment_id,tenant_id,baseline_id) REFERENCES cp6_engineering_baseline_v1.baselines,
          FOREIGN KEY (tenant_id,journal,operation_id) REFERENCES cp6_main_owner_v1.operations(tenant_id,owner,operation_id)
            DEFERRABLE INITIALLY DEFERRED);
        CREATE INDEX release_intents_by_baseline ON cp6_engineering_baseline_v1.release_intents(environment_id,tenant_id,baseline_id,operation_id);
        CREATE TABLE cp6_engineering_baseline_v1.release_links (
          environment_id uuid NOT NULL, tenant_id uuid NOT NULL, operation_id uuid NOT NULL,
          payload bytea NOT NULL CHECK (octet_length(payload) BETWEEN 2 AND 65536),
          digest text NOT NULL CHECK (digest=encode(sha256(payload),'hex')),
          PRIMARY KEY (environment_id,tenant_id,operation_id),
          FOREIGN KEY (environment_id,tenant_id,operation_id) REFERENCES cp6_engineering_baseline_v1.release_intents);
        CREATE FUNCTION cp6_engineering_baseline_v1.hold_scope() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
        BEGIN
          PERFORM pg_advisory_xact_lock(hashtextextended('cp6_engineering_baseline_v1/'||NEW.environment_id::text||'/'||NEW.tenant_id::text,0));
          RETURN NEW;
        END $$;
        REVOKE ALL ON FUNCTION cp6_engineering_baseline_v1.hold_scope() FROM PUBLIC;
        DO $$ DECLARE tbl text; BEGIN
          FOREACH tbl IN ARRAY ARRAY['baselines','members','intents','successors','release_intents','release_links'] LOOP
            EXECUTE format('CREATE TRIGGER engineering_baseline_hold_scope BEFORE INSERT ON cp6_engineering_baseline_v1.%I FOR EACH ROW EXECUTE FUNCTION cp6_engineering_baseline_v1.hold_scope()',tbl);
          END LOOP;
        END $$;
        CREATE TRIGGER release_intent_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_engineering_baseline_v1.release_intents
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER release_link_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_engineering_baseline_v1.release_links
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE OR REPLACE FUNCTION cp6_engineering_baseline_v1.ready() RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
          SELECT NOT EXISTS(SELECT FROM (VALUES('baselines'),('members'),('intents'),('successors')) a(tbl)
            CROSS JOIN(VALUES('engineering_baseline_root','cp6_authentication_v1.before_change()',6),('engineering_baseline_immutable','cp6_scope_authorization_v1.immutable()',58),
              ('engineering_baseline_complete','cp6_engineering_baseline_v1.complete()',5)) b(name,fn,typ)
            WHERE NOT EXISTS(SELECT FROM pg_trigger t WHERE t.tgrelid=to_regclass('cp6_engineering_baseline_v1.'||a.tbl) AND t.tgname=b.name AND t.tgfoid=to_regprocedure(b.fn)
              AND t.tgtype=b.typ AND t.tgenabled IN('O','A') AND t.tgqual IS NULL AND (b.name<>'engineering_baseline_complete' OR t.tgdeferrable AND t.tginitdeferred)))
          AND EXISTS(SELECT FROM pg_trigger t WHERE t.tgrelid='cp6_engineering_revision_v1.working_versions'::regclass AND t.tgname='engineering_baseline_successor_required'
            AND t.tgfoid='cp6_engineering_baseline_v1.successor_required()'::regprocedure AND t.tgtype=5 AND t.tgenabled IN('O','A') AND t.tgqual IS NULL AND t.tgdeferrable AND t.tginitdeferred)
          AND NOT EXISTS (SELECT FROM unnest(ARRAY['baselines','members','intents','successors','release_intents','release_links']) tbl
            WHERE NOT EXISTS (SELECT FROM pg_trigger WHERE tgrelid=to_regclass('cp6_engineering_baseline_v1.'||tbl)
              AND tgname='engineering_baseline_hold_scope' AND tgfoid=to_regprocedure('cp6_engineering_baseline_v1.hold_scope()')
              AND tgtype=7 AND tgenabled IN ('O','A') AND tgqual IS NULL))
          AND NOT EXISTS (SELECT FROM (VALUES ('release_intents','release_intent_immutable'),('release_links','release_link_immutable')) v(tbl,name)
            WHERE NOT EXISTS (SELECT FROM pg_trigger WHERE tgrelid=to_regclass('cp6_engineering_baseline_v1.'||tbl)
              AND tgname=name AND tgfoid=to_regprocedure('cp6_scope_authorization_v1.immutable()')
              AND tgtype=58 AND tgenabled IN ('O','A') AND tgqual IS NULL));
        $$;
        REVOKE ALL ON cp6_engineering_baseline_v1.release_intents,cp6_engineering_baseline_v1.release_links FROM PUBLIC;
        -- 逐对象沿用原生基线结果意图的读者与写者，分别复制 SELECT 和 INSERT。
        DO $grant$ DECLARE recipient record; BEGIN
          FOR recipient IN SELECT DISTINCT r.rolname,a.privilege_type FROM pg_catalog.pg_class c
            CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE c.oid='cp6_engineering_baseline_v1.intents'::regclass AND a.grantee<>c.relowner
              AND a.privilege_type IN ('SELECT','INSERT')
          LOOP
            EXECUTE format('GRANT %s ON cp6_engineering_baseline_v1.release_intents,cp6_engineering_baseline_v1.release_links TO %I',
              recipient.privilege_type,recipient.rolname);
          END LOOP;
        END $grant$;
        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
          SELECT gen_random_uuid(),m."MenuId",'release-request','委托用途发布',4,t."Id",LOCALTIMESTAMP
          FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t WHERE m."MenuKey"='plm-engineering-baseline'
          AND NOT EXISTS(SELECT FROM public."Sys_MenuAction" a WHERE a."MenuId"=m."MenuId"
            AND a."TenantId"=t."Id" AND a."ActionCode"='release-request');
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("发布委托与原回执只追加，通过前向迁移修复。");
}
