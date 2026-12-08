using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261208195000_ResourceControlV1")]
public sealed class ResourceControlV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_resource_control_v1;
        REVOKE ALL ON SCHEMA cp6_resource_control_v1 FROM PUBLIC;

        CREATE TABLE cp6_resource_control_v1.effect_plans(
            tenant_id uuid NOT NULL,
            kind text NOT NULL CHECK (kind IN ('MACHINE','WORK_CENTER')),
            resource_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision > 0),
            operation_id uuid NOT NULL,
            prior_revision bigint,
            body_bytes bytea NOT NULL CHECK (octet_length(body_bytes) BETWEEN 2 AND 1048576),
            body_digest text NOT NULL CHECK (body_digest=encode(sha256(body_bytes),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id,kind,resource_id,revision),
            UNIQUE (tenant_id,operation_id),
            CHECK (CASE WHEN revision=1 THEN prior_revision IS NULL ELSE prior_revision IS NOT DISTINCT FROM revision-1 END),
            FOREIGN KEY (tenant_id,kind,resource_id,prior_revision)
                REFERENCES cp6_resource_control_v1.effect_plans(tenant_id,kind,resource_id,revision)
        );

        CREATE TABLE cp6_resource_control_v1.preflights(
            tenant_id uuid NOT NULL,
            id uuid NOT NULL,
            actor_id uuid NOT NULL,
            mode text NOT NULL CHECK (mode IN ('RESOURCE_CHANGE','NEW_ADOPTION')),
            candidate_digest text NOT NULL,
            subjects_digest text NOT NULL,
            expires_at timestamptz NOT NULL,
            PRIMARY KEY (tenant_id,id)
        );

        CREATE TABLE cp6_resource_control_v1.scope_declarations(
            tenant_id uuid NOT NULL,
            scope_id uuid NOT NULL,
            site_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision > 0),
            body_bytes bytea NOT NULL CHECK (octet_length(body_bytes) BETWEEN 2 AND 1048576),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id,scope_id,revision)
        );

        CREATE TABLE cp6_resource_control_v1.claims(
            tenant_id uuid NOT NULL,
            id uuid NOT NULL,
            owner_kind text NOT NULL CHECK (owner_kind IN ('SCHED','EXEC')),
            owner_intent_key text NOT NULL CHECK (length(owner_intent_key) BETWEEN 1 AND 128),
            relation_purpose text NOT NULL CHECK (length(relation_purpose) BETWEEN 1 AND 64),
            candidate_digest text NOT NULL,
            body_bytes bytea NOT NULL CHECK (octet_length(body_bytes) BETWEEN 2 AND 1048576),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id,id),
            UNIQUE (tenant_id,owner_kind,owner_intent_key,relation_purpose)
        );

        CREATE TABLE cp6_resource_control_v1.claim_subjects(
            tenant_id uuid NOT NULL,
            claim_id uuid NOT NULL,
            kind text NOT NULL CHECK (kind IN ('MACHINE','WORK_CENTER')),
            resource_id uuid NOT NULL,
            uses tstzrange NOT NULL CHECK (NOT isempty(uses) AND NOT lower_inf(uses) AND lower_inc(uses) AND NOT upper_inc(uses)),
            PRIMARY KEY (tenant_id,claim_id,kind,resource_id),
            FOREIGN KEY (tenant_id,claim_id) REFERENCES cp6_resource_control_v1.claims(tenant_id,id)
        );
        CREATE INDEX resource_claim_subject_root ON cp6_resource_control_v1.claim_subjects(tenant_id,kind,resource_id);

        CREATE TABLE cp6_resource_control_v1.claim_decisions(
            tenant_id uuid NOT NULL,
            claim_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision>1),
            proof_id uuid NOT NULL,
            state text NOT NULL CHECK (state IN ('OWNER_UNKNOWN','OWNER_COMMITTED','REJECTED_NO_EFFECT','RELEASED','OUTCOME_CONFLICT')),
            body_bytes bytea NOT NULL CHECK (octet_length(body_bytes) BETWEEN 2 AND 1048576),
            body_digest text NOT NULL CHECK (body_digest=encode(sha256(body_bytes),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id,claim_id,revision),
            UNIQUE (tenant_id,proof_id),
            FOREIGN KEY (tenant_id,claim_id) REFERENCES cp6_resource_control_v1.claims(tenant_id,id)
        );

        CREATE FUNCTION cp6_resource_control_v1.mapped_tenant() RETURNS uuid
        LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog, pg_temp AS $mapping$
        DECLARE mapped uuid;
        BEGIN
            -- Core 首装先建业务关系，再安装登录到租户的映射。映射缺失时禁止普通角色读写。
            IF pg_catalog.to_regprocedure('cp6_tenancy_v1.current_tenant_id()') IS NULL THEN RETURN NULL; END IF;
            EXECUTE 'SELECT cp6_tenancy_v1.current_tenant_id()' INTO mapped;
            RETURN mapped;
        END $mapping$;

        CREATE FUNCTION cp6_resource_control_v1.is_managed(expected_tenant uuid, resource_kind text, target uuid)
        RETURNS boolean LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path=pg_catalog, pg_temp AS $managed$
        DECLARE source_table regclass;
        BEGIN
            CASE resource_kind
                WHEN 'MACHINE' THEN source_table := 'public."M_Machine"'::regclass;
                WHEN 'WORK_CENTER' THEN source_table := 'public."T_WorkCenter"'::regclass;
                ELSE RAISE EXCEPTION '资源种类无效' USING ERRCODE='22023';
            END CASE;
            IF expected_tenant IS NULL OR cp6_resource_control_v1.mapped_tenant() IS DISTINCT FROM expected_tenant
               OR NOT pg_catalog.has_table_privilege(session_user,source_table,'SELECT')
               OR NOT pg_catalog.has_schema_privilege(session_user,'public','USAGE') THEN
                RAISE EXCEPTION '资源登记标记的租户或权限不匹配' USING ERRCODE='42501';
            END IF;
            RETURN EXISTS(SELECT 1 FROM cp6_resource_control_v1.effect_plans p
                WHERE p.tenant_id=expected_tenant AND p.kind=resource_kind AND p.resource_id=target);
        END $managed$;
        REVOKE ALL ON FUNCTION cp6_resource_control_v1.mapped_tenant() FROM PUBLIC;
        REVOKE ALL ON FUNCTION cp6_resource_control_v1.is_managed(uuid,text,uuid) FROM PUBLIC;

        DO $tables$
        DECLARE item record; source_grant record;
        BEGIN
            FOR source_grant IN
                SELECT role.rolname FROM pg_catalog.pg_namespace schema
                CROSS JOIN LATERAL pg_catalog.aclexplode(schema.nspacl) acl
                JOIN pg_catalog.pg_roles role ON role.oid=acl.grantee
                WHERE schema.oid='cp6_resource_control_v1'::regnamespace AND acl.grantee<>schema.nspowner
            LOOP
                EXECUTE pg_catalog.format('REVOKE ALL ON SCHEMA cp6_resource_control_v1 FROM %I',source_grant.rolname);
            END LOOP;

            FOR source_grant IN
                SELECT role.rolname, proc.oid::regprocedure AS signature FROM pg_catalog.pg_proc proc
                CROSS JOIN LATERAL pg_catalog.aclexplode(proc.proacl) acl
                JOIN pg_catalog.pg_roles role ON role.oid=acl.grantee
                WHERE proc.oid IN ('cp6_resource_control_v1.is_managed(uuid,text,uuid)'::regprocedure,
                    'cp6_resource_control_v1.mapped_tenant()'::regprocedure)
                    AND acl.grantee<>proc.proowner
            LOOP
                EXECUTE pg_catalog.format('REVOKE ALL ON FUNCTION %s FROM %I',source_grant.signature,source_grant.rolname);
            END LOOP;

            FOR source_grant IN
                SELECT DISTINCT role.rolname
                FROM pg_catalog.pg_class source
                JOIN pg_catalog.pg_namespace schema ON schema.oid=source.relnamespace
                CROSS JOIN LATERAL pg_catalog.aclexplode(source.relacl) table_acl
                CROSS JOIN LATERAL pg_catalog.aclexplode(schema.nspacl) schema_acl
                JOIN pg_catalog.pg_roles role ON role.oid=table_acl.grantee AND role.oid=schema_acl.grantee
                WHERE source.oid IN ('public."M_Machine"'::regclass,'public."T_WorkCenter"'::regclass)
                    AND table_acl.privilege_type='SELECT' AND schema_acl.privilege_type='USAGE'
                    AND EXISTS(SELECT 1 FROM pg_catalog.aclexplode(source.relacl) writer
                        WHERE writer.grantee=role.oid AND writer.privilege_type IN ('UPDATE','DELETE'))
            LOOP
                EXECUTE pg_catalog.format('GRANT USAGE ON SCHEMA cp6_resource_control_v1 TO %I',source_grant.rolname);
                EXECUTE pg_catalog.format('GRANT EXECUTE ON FUNCTION cp6_resource_control_v1.is_managed(uuid,text,uuid) TO %I',source_grant.rolname);
            END LOOP;

            FOR item IN SELECT * FROM (VALUES
                ('effect_plans','cp6_resource_source_v1.versions'::regclass,false),
                ('preflights','cp6_main_owner_v1.operations'::regclass,true),
                ('scope_declarations','cp6_main_owner_v1.operations'::regclass,true),
                ('claims','cp6_main_owner_v1.operations'::regclass,true),
                ('claim_subjects','cp6_main_owner_v1.operations'::regclass,true),
                ('claim_decisions','cp6_main_owner_v1.operations'::regclass,true)
            ) sources(table_name, source_oid, owner_only)
            LOOP
                EXECUTE format('REVOKE ALL ON TABLE cp6_resource_control_v1.%I FROM PUBLIC',item.table_name);
                EXECUTE format('ALTER TABLE cp6_resource_control_v1.%I ENABLE ROW LEVEL SECURITY',item.table_name);
                EXECUTE format('ALTER TABLE cp6_resource_control_v1.%I FORCE ROW LEVEL SECURITY',item.table_name);
                EXECUTE format('CREATE POLICY tenant_rows ON cp6_resource_control_v1.%I USING (tenant_id=cp6_resource_control_v1.mapped_tenant()) WITH CHECK (tenant_id=cp6_resource_control_v1.mapped_tenant())',item.table_name);
                EXECUTE format('CREATE TRIGGER resource_control_keep BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_resource_control_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',item.table_name);

                FOR source_grant IN
                    SELECT DISTINCT role.rolname FROM pg_catalog.pg_class target
                    CROSS JOIN LATERAL pg_catalog.aclexplode(target.relacl) acl
                    JOIN pg_catalog.pg_roles role ON role.oid=acl.grantee
                    WHERE target.oid=pg_catalog.to_regclass(pg_catalog.format('cp6_resource_control_v1.%I',item.table_name))
                        AND acl.grantee<>target.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON TABLE cp6_resource_control_v1.%I FROM %I',item.table_name,source_grant.rolname);
                END LOOP;

                FOR source_grant IN
                    SELECT DISTINCT role.rolname, table_acl.privilege_type
                    FROM pg_catalog.pg_class source
                    JOIN pg_catalog.pg_namespace source_schema ON source_schema.oid=source.relnamespace
                    CROSS JOIN LATERAL pg_catalog.aclexplode(source.relacl) table_acl
                    CROSS JOIN LATERAL pg_catalog.aclexplode(source_schema.nspacl) schema_acl
                    JOIN pg_catalog.pg_roles role ON role.oid=table_acl.grantee AND role.oid=schema_acl.grantee
                    WHERE source.oid=item.source_oid AND schema_acl.privilege_type='USAGE'
                        AND table_acl.privilege_type IN ('SELECT','INSERT')
                        AND (NOT item.owner_only OR EXISTS (
                            SELECT 1 FROM pg_catalog.pg_class target
                            JOIN pg_catalog.pg_namespace target_schema ON target_schema.oid=target.relnamespace
                            CROSS JOIN LATERAL pg_catalog.aclexplode(target.relacl) target_acl
                            CROSS JOIN LATERAL pg_catalog.aclexplode(target_schema.nspacl) target_usage
                            WHERE target.oid IN ('cp6_scheduling_v1.commands'::regclass,'cp6_mes_execution_v1.intents'::regclass)
                              AND target_acl.grantee=role.oid AND target_usage.grantee=role.oid
                              AND target_acl.privilege_type=table_acl.privilege_type AND target_usage.privilege_type='USAGE'))
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA cp6_resource_control_v1 TO %I',source_grant.rolname);
                    EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_resource_control_v1.mapped_tenant() TO %I',source_grant.rolname);
                    EXECUTE format('GRANT %s ON TABLE cp6_resource_control_v1.%I TO %I',
                        source_grant.privilege_type,item.table_name,source_grant.rolname);
                END LOOP;
            END LOOP;
        END $tables$;

        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),menu."MenuId",action.code,action.label,action.sort,tenant."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" menu CROSS JOIN public."Sys_Tenants" tenant
        CROSS JOIN (VALUES ('effect-manage','登记资源效力',30),('effect-activate','启用资源效力',31),
            ('effect-deactivate','停用资源效力',32)) action(code,label,sort)
        WHERE menu."MenuKey" IN ('mes-machine','mes-work-center') AND NOT EXISTS(
            SELECT FROM public."Sys_MenuAction" existing WHERE existing."MenuId"=menu."MenuId"
                AND existing."TenantId"=tenant."Id" AND existing."ActionCode"=action.code);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("资源效力段、预检及 Claim 原件需要前滚恢复。");
}
