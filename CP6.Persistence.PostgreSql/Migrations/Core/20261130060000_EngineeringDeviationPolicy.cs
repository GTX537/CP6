using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261130060000_EngineeringDeviationPolicy")]
public sealed class EngineeringDeviationPolicy : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_main_owner_v1.deviation_scopes(
            tenant_id uuid NOT NULL, scope_id uuid NOT NULL, creator_id uuid NOT NULL,
            first_version integer NOT NULL DEFAULT 1 CHECK(first_version=1),
            source_id uuid NOT NULL, position_key text COLLATE "C" NOT NULL,
            PRIMARY KEY(tenant_id,scope_id), UNIQUE(tenant_id,source_id,position_key)
        );
        CREATE TABLE cp6_main_owner_v1.deviation_versions(
            tenant_id uuid NOT NULL, scope_id uuid NOT NULL, version integer NOT NULL CHECK(version>0),
            parent_version integer GENERATED ALWAYS AS (NULLIF(version-1,0)) STORED,
            operation_id uuid NOT NULL, owner text NOT NULL DEFAULT 'Main.Plm.Deviation.v1' CHECK(owner='Main.Plm.Deviation.v1'),
            snapshot bytea NOT NULL CHECK(octet_length(snapshot)>0),
            PRIMARY KEY(tenant_id,scope_id,version), UNIQUE(tenant_id,operation_id),
            FOREIGN KEY(tenant_id,scope_id) REFERENCES cp6_main_owner_v1.deviation_scopes,
            FOREIGN KEY(tenant_id,scope_id,parent_version) REFERENCES cp6_main_owner_v1.deviation_versions,
            FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations
        );
        ALTER TABLE cp6_main_owner_v1.deviation_scopes ADD CONSTRAINT deviation_first_version
            FOREIGN KEY(tenant_id,scope_id,first_version) REFERENCES cp6_main_owner_v1.deviation_versions DEFERRABLE INITIALLY DEFERRED;
        CREATE FUNCTION cp6_main_owner_v1.deviation_original() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
        DECLARE body jsonb := convert_from(NEW.snapshot,'UTF8')::jsonb;
        BEGIN
          IF NOT EXISTS(SELECT FROM cp6_main_owner_v1.operations o
            WHERE (o.tenant_id,o.owner,o.operation_id)=(NEW.tenant_id,NEW.owner,NEW.operation_id)
              AND o.state='COMMITTED' AND o.contract='Main.Plm.Deviation.commands.v1'
              AND o.actor_id::text=body->>'LastActor' AND o.object_ids=ARRAY[NEW.scope_id]
              AND body->>'ScopeId'=NEW.scope_id::text AND body->>'Version'=NEW.version::text
              AND convert_from(o.input_bytes,'UTF8')::jsonb->>'ExpectedVersion'=(NEW.version-1)::text
              AND convert_from(o.result_bytes,'UTF8')::jsonb=jsonb_build_object('OperationId',NEW.operation_id,
                'ScopeId',NEW.scope_id,'Version',NEW.version,'Event',body->>'LastEvent')) THEN
            RAISE EXCEPTION 'DEV_ORIGINAL_REQUIRED' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $$;
        REVOKE ALL ON FUNCTION cp6_main_owner_v1.deviation_original() FROM PUBLIC;
        CREATE TRIGGER deviation_version_original BEFORE INSERT ON cp6_main_owner_v1.deviation_versions
            FOR EACH ROW EXECUTE FUNCTION cp6_main_owner_v1.deviation_original();
        CREATE TRIGGER deviation_scope_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_main_owner_v1.deviation_scopes
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER deviation_version_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_main_owner_v1.deviation_versions
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        REVOKE ALL ON cp6_main_owner_v1.deviation_scopes, cp6_main_owner_v1.deviation_versions FROM PUBLIC;
        -- 沿用同 schema 原命令表的读、追加身份，各角色只继承其已有的操作。
        DO $grant_deviation$
        DECLARE acl record;
        BEGIN
          FOR acl IN SELECT r.rolname, a.privilege_type FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            JOIN pg_roles r ON r.oid=a.grantee WHERE c.oid='cp6_main_owner_v1.operations'::regclass
              AND a.grantee<>c.relowner AND a.privilege_type IN ('SELECT','INSERT')
          LOOP
            EXECUTE format('GRANT %s ON cp6_main_owner_v1.deviation_scopes, cp6_main_owner_v1.deviation_versions TO %I',
              acl.privilege_type,acl.rolname);
            IF acl.privilege_type='INSERT' THEN
              EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_main_owner_v1.deviation_original() TO %I',acl.rolname);
            END IF;
          END LOOP;
        END $grant_deviation$;
        LOCK TABLE public."Sys_Menus" IN SHARE ROW EXCLUSIVE MODE;
        INSERT INTO public."Sys_Menus"("MenuId","MenuKey","MenuName","RoutePath","Icon","ParentId","OrderNo","Enable","CreateDate")
        SELECT n, 'plm-engineering-deviation','临时工程偏离','/plm/engineering-deviation','Document',NULL,162,true,LOCALTIMESTAMP
          FROM (SELECT 24000 AS n UNION ALL SELECT "MenuId"+1 FROM public."Sys_Menus" WHERE "MenuId" BETWEEN 24000 AND 2147483645) candidates
          WHERE NOT EXISTS(SELECT FROM public."Sys_Menus" WHERE "MenuId"=n)
            AND NOT EXISTS(SELECT FROM public."Sys_Menus" WHERE "MenuKey"='plm-engineering-deviation') ORDER BY n LIMIT 1;
        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",a.code,a.name,a.sort,t."Id",LOCALTIMESTAMP
          FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t CROSS JOIN
          (VALUES ('query','读取偏离',0),('propose','申请或续订偏离',1),('engineering','工程评价',2),
            ('quality','质量评价',3),('customer','登记客户确认',4),('meter','签认计量起点',5),
            ('decide','接受或拒绝',6),('stop','停止新用',7)) a(code,name,sort)
          WHERE m."MenuKey"='plm-engineering-deviation' AND NOT EXISTS(SELECT FROM public."Sys_MenuAction" x
            WHERE x."TenantId"=t."Id" AND x."MenuId"=m."MenuId" AND x."ActionCode"=a.code);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("历史偏离决定和限额依据必须保留，请使用前向迁移。");
}
