using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261201060000_ReleaseUseAuthorization")]
public sealed class ReleaseUseAuthorization : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_main_owner_v1.release_use_versions (
          environment_id uuid NOT NULL, tenant_id uuid NOT NULL, dispatch_id uuid NOT NULL,
          version integer NOT NULL CHECK (version > 0), operation_id uuid NOT NULL, authorization_id uuid,
          owner text NOT NULL DEFAULT 'Main.Plm.ReleaseUse.v1' CHECK (owner='Main.Plm.ReleaseUse.v1'),
          previous_version integer GENERATED ALWAYS AS (NULLIF(version - 1,0)) STORED,
          snapshot bytea NOT NULL CHECK (octet_length(snapshot) BETWEEN 2 AND 262144),
          PRIMARY KEY(environment_id,tenant_id,dispatch_id,version),
          UNIQUE(tenant_id,operation_id),
          FOREIGN KEY(environment_id,tenant_id,dispatch_id) REFERENCES cp6_engineering_baseline_v1.release_intents,
          FOREIGN KEY(environment_id,tenant_id,dispatch_id,previous_version) REFERENCES cp6_main_owner_v1.release_use_versions,
          FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations(tenant_id,owner,operation_id));
        CREATE UNIQUE INDEX release_use_authorization_version ON cp6_main_owner_v1.release_use_versions(environment_id,tenant_id,authorization_id,version)
          WHERE authorization_id IS NOT NULL;
        CREATE FUNCTION cp6_main_owner_v1.release_use_original() RETURNS trigger LANGUAGE plpgsql
          SET search_path=pg_catalog,pg_temp AS $f$
        DECLARE s jsonb := convert_from(NEW.snapshot,'UTF8')::jsonb; prior jsonb;
        BEGIN
          IF NOT EXISTS (SELECT FROM cp6_main_owner_v1.operations o WHERE
            (o.tenant_id,o.owner,o.operation_id)=(NEW.tenant_id,NEW.owner,NEW.operation_id)
            AND o.state='COMMITTED' AND o.contract=NEW.owner AND o.object_ids=ARRAY[NEW.dispatch_id]
            AND o.actor_id::text=s->>'Actor' AND s->>'DispatchId'=NEW.dispatch_id::text
            AND (s->>'AuthorizationId')::uuid IS NOT DISTINCT FROM NEW.authorization_id
            AND (NEW.version<>1 OR (s->>'State'='APPLIED' AND s->>'Applicant'=o.actor_id::text
              AND convert_from(o.input_bytes,'UTF8')::jsonb->'Application'=s->'Scope'))
            AND s->>'Version'=NEW.version::text AND s->>'OperationId'=NEW.operation_id::text
            AND convert_from(o.input_bytes,'UTF8')::jsonb->>'ExpectedVersion'=(NEW.version-1)::text
            AND convert_from(o.result_bytes,'UTF8')::jsonb=jsonb_build_object('OperationId',NEW.operation_id,
              'DispatchId',NEW.dispatch_id,'Version',NEW.version,'State',s->>'State','AuthorizationId',s->'AuthorizationId'))
          THEN RAISE EXCEPTION 'REL_ORIGINAL_REQUIRED' USING ERRCODE='23514'; END IF;
          IF NEW.version>1 THEN
            SELECT convert_from(v.snapshot,'UTF8')::jsonb INTO STRICT prior FROM cp6_main_owner_v1.release_use_versions v
              WHERE (v.environment_id,v.tenant_id,v.dispatch_id,v.version)=(NEW.environment_id,NEW.tenant_id,NEW.dispatch_id,NEW.version-1);
            IF (s->'Scope',s->'Configuration',s->'Technical',s->'Applicant',s->'EngineeringRequester',s->'ReviewDigest') IS DISTINCT FROM
               (prior->'Scope',prior->'Configuration',prior->'Technical',prior->'Applicant',prior->'EngineeringRequester',prior->'ReviewDigest')
              OR (prior->>'AuthorizationId' IS NOT NULL AND
                (s->'AuthorizationId',s->'Signer',s->'Basis') IS DISTINCT FROM (prior->'AuthorizationId',prior->'Signer',prior->'Basis'))
              OR (prior->>'PolicyOperation' IS NOT NULL AND
                (s->'PolicyOperation',s->'PolicyActor',s->'Policy') IS DISTINCT FROM (prior->'PolicyOperation',prior->'PolicyActor',prior->'Policy'))
            THEN RAISE EXCEPTION 'REL_ORIGINAL_SCOPE_CHANGED' USING ERRCODE='23514'; END IF;
          END IF;
          RETURN NEW;
        END $f$;
        CREATE TRIGGER release_use_original BEFORE INSERT ON cp6_main_owner_v1.release_use_versions
          FOR EACH ROW EXECUTE FUNCTION cp6_main_owner_v1.release_use_original();
        CREATE TRIGGER release_use_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_main_owner_v1.release_use_versions
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        REVOKE ALL ON cp6_main_owner_v1.release_use_versions FROM PUBLIC;
        REVOKE ALL ON FUNCTION cp6_main_owner_v1.release_use_original() FROM PUBLIC;
        DO $grant$ DECLARE acl record; BEGIN
          FOR acl IN SELECT r.rolname,a.privilege_type FROM pg_catalog.pg_class c
            CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE c.oid='cp6_main_owner_v1.operations'::regclass AND a.grantee<>c.relowner
              AND a.privilege_type IN ('SELECT','INSERT')
          LOOP
            EXECUTE format('GRANT %s ON cp6_main_owner_v1.release_use_versions TO %I',acl.privilege_type,acl.rolname);
            IF acl.privilege_type='INSERT' THEN
              EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_main_owner_v1.release_use_original() TO %I',acl.rolname);
            END IF;
          END LOOP;
        END $grant$;
        LOCK TABLE public."Sys_Menus" IN SHARE ROW EXCLUSIVE MODE;
        INSERT INTO public."Sys_Menus"("MenuId","MenuKey","MenuName","RoutePath","Icon","ParentId","OrderNo","Enable","CreateDate")
          SELECT n,'plm-release-use','用途许可','/plm/engineering-baselines?panel=release','Document',NULL,163,true,LOCALTIMESTAMP
          FROM (SELECT 24100 AS n UNION ALL SELECT "MenuId"+1 FROM public."Sys_Menus" WHERE "MenuId" BETWEEN 24100 AND 2147483645) ids
          WHERE NOT EXISTS(SELECT FROM public."Sys_Menus" WHERE "MenuId"=n OR "MenuKey"='plm-release-use') ORDER BY n LIMIT 1;
        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
          SELECT gen_random_uuid(),m."MenuId",a.code,a.name,a.seq,t."Id",LOCALTIMESTAMP FROM public."Sys_Menus" m
          CROSS JOIN public."Sys_Tenants" t CROSS JOIN (VALUES ('query','读取用途许可',0),('apply','申请用途',1),
            ('policy','确认用途政策',2),('meter','签认现场计量能力',5),('decide','签署或拒绝',3),('control','暂停撤销或登记到期',4)) a(code,name,seq)
          WHERE m."MenuKey"='plm-release-use' AND NOT EXISTS (SELECT FROM public."Sys_MenuAction" x
            WHERE x."MenuId"=m."MenuId" AND x."TenantId"=t."Id" AND x."ActionCode"=a.code);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("用途许可与历史签署须保留，请使用前向迁移。");
}
