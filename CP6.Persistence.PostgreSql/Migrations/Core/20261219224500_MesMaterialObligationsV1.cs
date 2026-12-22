using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261219224500_MesMaterialObligationsV1")]
public sealed class MesMaterialObligationsV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_mes_material_v1;

        CREATE TABLE cp6_mes_material_v1.wo_lines (
            tenant_id uuid NOT NULL, root_id uuid NOT NULL, snapshot_id uuid NOT NULL,
            intake text COLLATE "C" GENERATED ALWAYS AS ('Main.Mes.WorkOrderIntake.v1') STORED,
            snapshot_owner text COLLATE "C" GENERATED ALWAYS AS ('Main.Mes.WorkOrderSnapshot.v1') STORED,
            line_id uuid NOT NULL, obligation_id uuid NOT NULL, occurrence_id uuid NOT NULL, operation_id uuid NOT NULL,
            planned numeric(21,8) NOT NULL CHECK(planned>0), actor_id uuid NOT NULL, body bytea NOT NULL,
            digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,obligation_id), UNIQUE(tenant_id,line_id),
            UNIQUE(tenant_id,snapshot_id,occurrence_id,operation_id),
            FOREIGN KEY(tenant_id,intake,root_id) REFERENCES cp6_main_owner_v1.operations ON DELETE RESTRICT,
            FOREIGN KEY(tenant_id,snapshot_owner,snapshot_id) REFERENCES cp6_main_owner_v1.operations ON DELETE RESTRICT
        );
        CREATE INDEX material_work_order ON cp6_mes_material_v1.wo_lines(tenant_id,root_id,snapshot_id);
        -- WO 不可变转移原件同时作为本地发件箱。MAT 收件回执独立保存，不改写 WO 历史。
        CREATE TABLE cp6_mes_material_v1.transitions (
            tenant_id uuid NOT NULL, transition_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
            obligation_id uuid NOT NULL, actor_id uuid NOT NULL, body bytea NOT NULL,
            digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,transition_id,revision), UNIQUE(tenant_id,obligation_id,revision),
            UNIQUE(tenant_id,transition_id,revision,obligation_id),
            FOREIGN KEY(tenant_id,obligation_id) REFERENCES cp6_mes_material_v1.wo_lines ON DELETE RESTRICT
        );
        CREATE TABLE cp6_mes_material_v1.portions (
            tenant_id uuid NOT NULL, transition_id uuid NOT NULL, revision bigint NOT NULL,
            source_id text COLLATE "C" NOT NULL, portion_id text COLLATE "C" NOT NULL,
            share_key text COLLATE "C" NOT NULL, kind text NOT NULL CHECK(kind IN ('TRANSFERRED','RETAINED','PENDING')),
            range_from numeric(21,8) NOT NULL, range_to numeric(21,8) NOT NULL,
            quantity numeric(21,8) NOT NULL CHECK(quantity>0), CHECK(range_from>=0 AND range_to>range_from),
            PRIMARY KEY(tenant_id,transition_id,revision,share_key),
            UNIQUE(tenant_id,source_id,share_key),
            UNIQUE(tenant_id,source_id,portion_id,range_from),
            FOREIGN KEY(tenant_id,transition_id,revision) REFERENCES cp6_mes_material_v1.transitions ON DELETE RESTRICT
        );
        CREATE TABLE cp6_mes_material_v1.applications (
            tenant_id uuid NOT NULL, transition_id uuid NOT NULL, revision bigint NOT NULL,
            obligation_id uuid NOT NULL, receipt_id uuid NOT NULL, actor_id uuid NOT NULL,
            binding_digest text NOT NULL CHECK(binding_digest ~ '^[0-9a-f]{64}$'),
            body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,transition_id,revision), UNIQUE(tenant_id,receipt_id),
            UNIQUE(tenant_id,obligation_id,revision),
            FOREIGN KEY(tenant_id,transition_id,revision,obligation_id)
                REFERENCES cp6_mes_material_v1.transitions(tenant_id,transition_id,revision,obligation_id) ON DELETE RESTRICT
        );
        CREATE TABLE cp6_mes_material_v1.captures (
            tenant_id uuid NOT NULL, consumer text COLLATE "C" NOT NULL, mapping text COLLATE "C" NOT NULL,
            request_key text COLLATE "C" NOT NULL, obligation_id uuid NOT NULL, revision bigint NOT NULL,
            actor_id uuid NOT NULL, capture_id uuid NOT NULL, stock_cut uuid NOT NULL, anchor_pool uuid NOT NULL,
            request_bytes bytea NOT NULL, request_digest text NOT NULL CHECK(request_digest=encode(sha256(request_bytes),'hex')),
            native_bytes bytea NOT NULL, native_digest text NOT NULL CHECK(native_digest=encode(sha256(native_bytes),'hex')),
            source_bytes bytea NOT NULL, source_digest text NOT NULL CHECK(source_digest=encode(sha256(source_bytes),'hex')),
            body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            recorded_at timestamptz NOT NULL DEFAULT statement_timestamp(), writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,consumer,mapping,request_key), UNIQUE(tenant_id,capture_id),
            FOREIGN KEY(tenant_id,obligation_id,revision) REFERENCES cp6_mes_material_v1.applications(tenant_id,obligation_id,revision) ON DELETE RESTRICT
        );
        CREATE TABLE cp6_mes_material_v1.conflicts (
            tenant_id uuid NOT NULL, id uuid NOT NULL, actor_id uuid NOT NULL, recorded_at timestamptz NOT NULL DEFAULT statement_timestamp(),
            original_digest text NOT NULL, received_digest text NOT NULL, received_body bytea,
            PRIMARY KEY(tenant_id,id), CHECK(original_digest<>received_digest)
        );

        REVOKE ALL ON SCHEMA cp6_mes_material_v1 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_mes_material_v1 FROM PUBLIC;

        CREATE FUNCTION cp6_mes_material_v1.mapped_tenant() RETURNS uuid
        LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $mapping$
        DECLARE mapped uuid;
        BEGIN
            IF pg_catalog.to_regprocedure('cp6_tenancy_v1.current_tenant_id()') IS NULL THEN RETURN NULL; END IF;
            EXECUTE 'SELECT cp6_tenancy_v1.current_tenant_id()' INTO mapped;
            RETURN mapped;
        END $mapping$;

        REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_mes_material_v1 FROM PUBLIC;

        DO $acl$
        DECLARE entry record; relation_name text;
        BEGIN
            FOR entry IN SELECT r.rolname FROM pg_catalog.pg_namespace n
                CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) a
                JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                WHERE n.oid='cp6_mes_material_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_mes_material_v1 FROM %I',entry.rolname);
            END LOOP;
            FOR entry IN SELECT r.rolname,p.oid::regprocedure AS signature FROM pg_catalog.pg_proc p
                CROSS JOIN LATERAL pg_catalog.aclexplode(p.proacl) a
                JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                WHERE p.pronamespace='cp6_mes_material_v1'::regnamespace AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION %s FROM %I',entry.signature,entry.rolname);
            END LOOP;
            FOREACH relation_name IN ARRAY ARRAY['wo_lines','transitions','portions','applications','captures','conflicts'] LOOP
                FOR entry IN SELECT r.rolname FROM pg_catalog.pg_class c
                    CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
                    JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=to_regclass(format('cp6_mes_material_v1.%I',relation_name)) AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_mes_material_v1.%I FROM %I',relation_name,entry.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE cp6_mes_material_v1.%I ENABLE ROW LEVEL SECURITY',relation_name);
                EXECUTE format('ALTER TABLE cp6_mes_material_v1.%I FORCE ROW LEVEL SECURITY',relation_name);
                EXECUTE format('CREATE POLICY tenant_rows ON cp6_mes_material_v1.%I USING (tenant_id=cp6_mes_material_v1.mapped_tenant()) WITH CHECK (tenant_id=cp6_mes_material_v1.mapped_tenant())',relation_name);
                EXECUTE format('CREATE TRIGGER keep_original BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_mes_material_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',relation_name);
                FOR entry IN SELECT DISTINCT r.rolname,a.privilege_type FROM pg_catalog.pg_class j
                    JOIN pg_catalog.pg_namespace s ON s.oid=j.relnamespace
                    CROSS JOIN LATERAL pg_catalog.aclexplode(j.relacl) a
                    CROSS JOIN LATERAL pg_catalog.aclexplode(s.nspacl) u
                    JOIN pg_catalog.pg_roles r ON r.oid=a.grantee AND r.oid=u.grantee
                    WHERE j.oid='cp6_main_owner_v1.operations'::regclass AND u.privilege_type='USAGE'
                      AND a.privilege_type IN ('SELECT','INSERT')
                      -- 捕获包含库存原件，须同时直接持有原切点的相应权限。
                      AND (relation_name<>'captures' OR EXISTS (
                          SELECT FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                          CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) ca
                          CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) na
                          WHERE c.oid='cp6_stock_posting_v1.source_cuts'::regclass AND ca.grantee=r.oid
                            AND na.grantee=r.oid AND na.privilege_type='USAGE' AND ca.privilege_type=a.privilege_type))
                      AND EXISTS (SELECT FROM pg_catalog.pg_class w JOIN pg_catalog.pg_namespace p ON p.oid=w.relnamespace
                          CROSS JOIN LATERAL pg_catalog.aclexplode(w.relacl) wa
                          CROSS JOIN LATERAL pg_catalog.aclexplode(p.nspacl) wu
                          WHERE w.oid='public."T_WorkOrder"'::regclass AND wa.grantee=r.oid AND wu.grantee=r.oid
                            AND wa.privilege_type='SELECT' AND wu.privilege_type='USAGE'
                            -- 共用日志写者可能只读工单。只有直接持有工单写权的角色才可追加材料事实。
                            AND (a.privilege_type='SELECT' OR EXISTS (
                                SELECT FROM pg_catalog.aclexplode(w.relacl) writer
                                WHERE writer.grantee=r.oid AND writer.privilege_type='UPDATE')))
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA cp6_mes_material_v1 TO %I',entry.rolname);
                    EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_mes_material_v1.mapped_tenant() TO %I',entry.rolname);
                    EXECUTE format('GRANT %s ON cp6_mes_material_v1.%I TO %I',entry.privilege_type,relation_name,entry.rolname);
                END LOOP;
            END LOOP;
        END $acl$;

        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),menu."MenuId",action.code,action.label,action.sort,tenant."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" menu CROSS JOIN public."Sys_Tenants" tenant
        CROSS JOIN (VALUES ('material.read','读取材料责任',42),('MAT_MRP_BASIS_READ','读取计划材料依据',43)) action(code,label,sort)
        WHERE menu."MenuKey"='mes-work-order' AND NOT EXISTS (
            SELECT FROM public."Sys_MenuAction" existing WHERE existing."MenuId"=menu."MenuId"
                AND existing."TenantId"=tenant."Id" AND existing."ActionCode"=action.code);
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("材料责任、保护及原始捕获只允许前向迁移。");
}
