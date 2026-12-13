using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261212024500_MesWorkOrderReleaseV1")]
public sealed class MesWorkOrderReleaseV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_mes_work_order_release_v1;
        CREATE TABLE cp6_mes_work_order_release_v1.handoffs (
            tenant_id uuid NOT NULL,
            root_id uuid NOT NULL,
            operation_id uuid NOT NULL,
            snapshot_id uuid NOT NULL,
            target text NOT NULL CHECK (target IN ('EXEC','MAT','SUP')),
            kind text NOT NULL CHECK (kind IN ('RELEASED','SUSPENDED')),
            state text NOT NULL DEFAULT 'PENDING' CHECK (state = 'PENDING'),
            PRIMARY KEY (tenant_id,root_id,operation_id,target)
        );
        CREATE TABLE cp6_mes_work_order_release_v1.copy_applications (
            tenant_id uuid NOT NULL,
            root_id uuid NOT NULL,
            copy_slot uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision > 0),
            operation_id uuid NOT NULL,
            package_owner text NOT NULL,
            package_id uuid NOT NULL,
            package_version text NOT NULL,
            PRIMARY KEY (tenant_id,root_id,copy_slot,revision),
            UNIQUE (tenant_id,operation_id),
            UNIQUE (tenant_id,root_id,copy_slot,package_owner,package_id,package_version)
        );
        REVOKE ALL ON SCHEMA cp6_mes_work_order_release_v1 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_mes_work_order_release_v1 FROM PUBLIC;

        CREATE FUNCTION cp6_mes_work_order_release_v1.mapped_tenant() RETURNS uuid
        LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $mapping$
        DECLARE mapped uuid;
        BEGIN
            IF pg_catalog.to_regprocedure('cp6_tenancy_v1.current_tenant_id()') IS NULL THEN RETURN NULL; END IF;
            EXECUTE 'SELECT cp6_tenancy_v1.current_tenant_id()' INTO mapped;
            RETURN mapped;
        END $mapping$;

        -- 只封止加入新下达协议的根。历史工单和 WP08-03 建单后的旧用法沿用原图写者。
        CREATE FUNCTION cp6_mes_work_order_release_v1.guard_legacy_status() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $guard$
        BEGIN
            IF TG_RELID <> 'public."T_WorkOrder"'::regclass OR TG_LEVEL <> 'ROW' THEN
                RAISE EXCEPTION 'WORK_ORDER_RELEASE_TRIGGER_SCOPE' USING ERRCODE = '42501';
            END IF;
            IF NEW."Status" IS DISTINCT FROM OLD."Status" AND EXISTS (
                SELECT FROM cp6_main_owner_v1.operations o
                WHERE o.tenant_id=OLD."TenantId" AND o.operation_id=OLD."Id"
                  AND o.owner='Main.Mes.WorkOrderRelease.Root.v1' AND o.state='COMMITTED'
            ) THEN
                IF NOT EXISTS (SELECT FROM pg_catalog.pg_roles WHERE rolname=session_user AND rolsuper)
                  AND cp6_mes_work_order_release_v1.mapped_tenant() IS DISTINCT FROM OLD."TenantId" THEN
                    RAISE EXCEPTION 'WORK_ORDER_RELEASE_TRIGGER_SCOPE' USING ERRCODE = '42501';
                END IF;
                RAISE EXCEPTION 'WORK_ORDER_CURRENT_ADMISSION_REQUIRED' USING ERRCODE = '23514',
                    CONSTRAINT = 'mes_work_order_current_admission';
            END IF;
            RETURN NEW;
        END $guard$;
        REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_mes_work_order_release_v1 FROM PUBLIC;

        DO $acl$
        DECLARE entry record; relation_name text;
        BEGIN
            FOR entry IN SELECT r.rolname FROM pg_catalog.pg_namespace n
                CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) a
                JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                WHERE n.oid='cp6_mes_work_order_release_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_mes_work_order_release_v1 FROM %I',entry.rolname);
            END LOOP;
            FOR entry IN SELECT r.rolname,p.oid::regprocedure AS signature FROM pg_catalog.pg_proc p
                CROSS JOIN LATERAL pg_catalog.aclexplode(p.proacl) a
                JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                WHERE p.pronamespace='cp6_mes_work_order_release_v1'::regnamespace AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION %s FROM %I',entry.signature,entry.rolname);
            END LOOP;
            FOREACH relation_name IN ARRAY ARRAY['handoffs','copy_applications'] LOOP
                FOR entry IN SELECT r.rolname FROM pg_catalog.pg_class c
                    CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
                    JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=to_regclass(format('cp6_mes_work_order_release_v1.%I',relation_name)) AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_mes_work_order_release_v1.%I FROM %I',relation_name,entry.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE cp6_mes_work_order_release_v1.%I ENABLE ROW LEVEL SECURITY',relation_name);
                EXECUTE format('ALTER TABLE cp6_mes_work_order_release_v1.%I FORCE ROW LEVEL SECURITY',relation_name);
                EXECUTE format('CREATE POLICY tenant_rows ON cp6_mes_work_order_release_v1.%I USING (tenant_id=cp6_mes_work_order_release_v1.mapped_tenant()) WITH CHECK (tenant_id=cp6_mes_work_order_release_v1.mapped_tenant())',relation_name);
                EXECUTE format('CREATE TRIGGER keep_original BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_mes_work_order_release_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',relation_name);
                FOR entry IN SELECT DISTINCT r.rolname,a.privilege_type FROM pg_catalog.pg_class j
                    JOIN pg_catalog.pg_namespace s ON s.oid=j.relnamespace
                    CROSS JOIN LATERAL pg_catalog.aclexplode(j.relacl) a
                    CROSS JOIN LATERAL pg_catalog.aclexplode(s.nspacl) u
                    JOIN pg_catalog.pg_roles r ON r.oid=a.grantee AND r.oid=u.grantee
                    WHERE j.oid='cp6_main_owner_v1.operations'::regclass AND u.privilege_type='USAGE'
                      AND a.privilege_type IN ('SELECT','INSERT')
                      AND EXISTS (SELECT FROM pg_catalog.pg_class w JOIN pg_catalog.pg_namespace p ON p.oid=w.relnamespace
                          CROSS JOIN LATERAL pg_catalog.aclexplode(w.relacl) wa
                          CROSS JOIN LATERAL pg_catalog.aclexplode(p.nspacl) wu
                          WHERE w.oid='public."T_WorkOrder"'::regclass AND wa.grantee=r.oid AND wu.grantee=r.oid
                            AND wa.privilege_type='SELECT' AND wu.privilege_type='USAGE'
                            -- 共用日志写者可能只读工单。只有直接持有工单更新权的角色才可写下达事实。
                            AND (a.privilege_type='SELECT' OR EXISTS (
                                SELECT FROM pg_catalog.aclexplode(w.relacl) writer
                                WHERE writer.grantee=r.oid AND writer.privilege_type='UPDATE')))
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA cp6_mes_work_order_release_v1 TO %I',entry.rolname);
                    EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_mes_work_order_release_v1.mapped_tenant() TO %I',entry.rolname);
                    EXECUTE format('GRANT %s ON cp6_mes_work_order_release_v1.%I TO %I',entry.privilege_type,relation_name,entry.rolname);
                END LOOP;
            END LOOP;
        END $acl$;

        CREATE TRIGGER mes_work_order_current_admission BEFORE UPDATE OF "Status" ON public."T_WorkOrder"
            FOR EACH ROW EXECUTE FUNCTION cp6_mes_work_order_release_v1.guard_legacy_status();

        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),menu."MenuId",action.code,action.label,action.sort,tenant."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" menu CROSS JOIN public."Sys_Tenants" tenant
        CROSS JOIN (VALUES ('release','受控下达',40),('release.suspend','暂停受控准入',41),
            ('technical-copy.apply','应用现场技术副本',42)) action(code,label,sort)
        WHERE menu."MenuKey"='mes-work-order' AND NOT EXISTS (
            SELECT FROM public."Sys_MenuAction" existing WHERE existing."MenuId"=menu."MenuId"
                AND existing."TenantId"=tenant."Id" AND existing."ActionCode"=action.code);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("工单下达、控制和现场应用原件只允许前向迁移。");
}
