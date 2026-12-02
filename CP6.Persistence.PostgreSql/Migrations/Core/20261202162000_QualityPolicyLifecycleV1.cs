using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261202162000_QualityPolicyLifecycleV1")]
public sealed class QualityPolicyLifecycleV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_quality_policy_v1;
        REVOKE ALL ON SCHEMA cp6_quality_policy_v1 FROM PUBLIC;
        CREATE TABLE cp6_quality_policy_v1.revisions (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL CHECK(mode IN ('DEMO','REAL')),
            object_id uuid NOT NULL, version integer NOT NULL CHECK(version>0), revision bigint NOT NULL CHECK(revision>0),
            kind text NOT NULL CHECK(kind IN ('PLAN','GROUND','POLICY')), specification_id uuid NOT NULL,
            state text NOT NULL, catalog bigint NOT NULL CHECK(catalog>=1), creator_id uuid NOT NULL,
            journal text NOT NULL, operation_id uuid NOT NULL,
            body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            PRIMARY KEY(tenant_id,environment_id,mode,object_id,version,revision),
            FOREIGN KEY(tenant_id,journal,operation_id) REFERENCES cp6_main_owner_v1.operations
                DEFERRABLE INITIALLY DEFERRED,
            FOREIGN KEY(environment_id,tenant_id,specification_id) REFERENCES cp6_quality_specification_v1.heads);
        CREATE INDEX qap_catalog ON cp6_quality_policy_v1.revisions(tenant_id,environment_id,mode,catalog DESC);
        CREATE INDEX qap_spec ON cp6_quality_policy_v1.revisions(tenant_id,environment_id,mode,specification_id);

        -- 原件由独立签发方登记，通过有版本的原文、摘要、控制版和准确范围向质量域提供。
        -- 普通业务角色只读。明显区分 DEMO 与 REAL，迁移不登记任何权威或业务决定。
        CREATE TABLE cp6_quality_policy_v1.source_originals (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL CHECK(mode IN ('DEMO','REAL')),
            issuer text NOT NULL, source_id uuid NOT NULL, version text NOT NULL, control bigint NOT NULL CHECK(control>0),
            schema_name text NOT NULL, active boolean NOT NULL, body bytea NOT NULL,
            digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            PRIMARY KEY(tenant_id,environment_id,mode,issuer,source_id,control),
            CHECK((schema_name='QAP-REQ-TECHNICAL-NA-1' AND issuer IN ('MASTER','ENG')) OR
                  (schema_name IN ('QAP-STANDARD-1','QAP-GROUND-BASIS-1') AND issuer='QUALITY')));
        CREATE TABLE cp6_quality_policy_v1.inspection_sources (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL CHECK(mode IN ('DEMO','REAL')),
            work_order_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0), active boolean NOT NULL,
            body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            PRIMARY KEY(tenant_id,environment_id,mode,work_order_id,revision));
        CREATE TABLE cp6_quality_policy_v1.inspection_adoptions (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL,
            inspection_id uuid NOT NULL, inspection_no text NOT NULL, work_order_id uuid NOT NULL, source_revision bigint NOT NULL,
            object_id uuid NOT NULL, version integer NOT NULL, revision bigint NOT NULL,
            adoption_id uuid NOT NULL, body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            PRIMARY KEY(tenant_id,environment_id,mode,adoption_id),
            FOREIGN KEY(tenant_id,environment_id,mode,object_id,version,revision)
                REFERENCES cp6_quality_policy_v1.revisions,
            FOREIGN KEY(tenant_id,environment_id,mode,work_order_id,source_revision)
                REFERENCES cp6_quality_policy_v1.inspection_sources);
        CREATE INDEX qap_inspection_history ON cp6_quality_policy_v1.inspection_adoptions(tenant_id,inspection_id);
        CREATE FUNCTION cp6_quality_policy_v1.inspection_registered(tenant uuid, realm uuid, evidence text, work_no text, inspection text)
        RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
            SELECT EXISTS (SELECT FROM public."T_WorkOrder" w JOIN cp6_quality_policy_v1.inspection_sources s
                ON s.tenant_id=w."TenantId" AND s.work_order_id=w."Id"
                WHERE w."TenantId"=tenant AND w."WorkOrderNo"=work_no AND (realm IS NULL OR (s.environment_id=realm AND s.mode=evidence)))
                OR EXISTS (SELECT FROM cp6_quality_policy_v1.inspection_adoptions a
                    WHERE a.tenant_id=tenant AND a.inspection_no=inspection AND (realm IS NULL OR (a.environment_id=realm AND a.mode=evidence)))
        $$;
        CREATE TRIGGER qap_enrollment_gate BEFORE INSERT ON cp6_quality_policy_v1.inspection_sources
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER qap_professional_source_gate BEFORE INSERT ON cp6_quality_policy_v1.source_originals
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();

        -- 来源变动与采用按同一租户环境决定锁仲裁。持久历史只能追加。
        CREATE FUNCTION cp6_quality_policy_v1.lock_scope() RETURNS trigger
            LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
            PERFORM pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended(
                'QAP-DECISION/' || NEW.tenant_id::text || '/' || NEW.environment_id::text,0));
            RETURN NEW;
        END $$;
        DO $$
        DECLARE n text; r record;
        BEGIN
          FOREACH n IN ARRAY ARRAY['revisions','source_originals','inspection_sources','inspection_adoptions'] LOOP
            EXECUTE format('CREATE TRIGGER qap_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_quality_policy_v1.%I
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',n);
            IF n<>'inspection_adoptions' THEN
              EXECUTE format('CREATE TRIGGER qap_decision BEFORE INSERT ON cp6_quality_policy_v1.%I
                FOR EACH ROW EXECUTE FUNCTION cp6_quality_policy_v1.lock_scope()',n);
            END IF;
            EXECUTE format('REVOKE ALL ON cp6_quality_policy_v1.%I FROM PUBLIC',n);
            FOR r IN SELECT DISTINCT p.rolname FROM pg_catalog.pg_class c
                CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles p ON p.oid=a.grantee
                WHERE c.relnamespace='cp6_quality_policy_v1'::regnamespace AND c.relname=n AND a.grantee<>c.relowner LOOP
                EXECUTE format('REVOKE ALL ON cp6_quality_policy_v1.%I FROM %I',n,r.rolname);
            END LOOP;
          END LOOP;
          REVOKE ALL ON FUNCTION cp6_quality_policy_v1.lock_scope() FROM PUBLIC;
          REVOKE ALL ON FUNCTION cp6_quality_policy_v1.inspection_registered(uuid,uuid,text,text,text) FROM PUBLIC;
          FOR r IN SELECT DISTINCT p.rolname,f.oid::regprocedure AS fn FROM pg_catalog.pg_proc f CROSS JOIN LATERAL pg_catalog.aclexplode(f.proacl) a
              JOIN pg_catalog.pg_roles p ON p.oid=a.grantee WHERE f.pronamespace='cp6_quality_policy_v1'::regnamespace
              AND a.grantee<>f.proowner LOOP
              EXECUTE format('REVOKE ALL ON FUNCTION %s FROM %I',r.fn,r.rolname);
          END LOOP;
          FOR r IN SELECT DISTINCT p.rolname FROM pg_catalog.pg_class c
              CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles p ON p.oid=a.grantee
              WHERE c.oid='public."T_QualityInspection"'::regclass AND a.privilege_type IN ('INSERT','UPDATE')
              AND a.grantee<>c.relowner LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_quality_policy_v1 TO %I',r.rolname);
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_quality_policy_v1.inspection_registered(uuid,uuid,text,text,text) TO %I',r.rolname);
          END LOOP;
          -- 每种新增对象的权限留在旧原件的直接持有角色，成员资格由 PostgreSQL 逐次判断。
          FOR r IN WITH rel AS (
            SELECT a.grantee, array_agg(c.oid) FILTER(WHERE a.privilege_type='SELECT') AS readable,
                array_agg(c.oid) FILTER(WHERE a.privilege_type='INSERT') AS writable
            FROM pg_catalog.pg_class c CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
            WHERE c.oid IN ('cp6_quality_specification_v1.versions'::regclass,'cp6_quality_specification_v1.records'::regclass,
                'cp6_main_owner_v1.operations'::regclass,'public."T_QualityInspection"'::regclass,'public."T_WorkOrder"'::regclass)
            GROUP BY a.grantee
          ), ns AS (
            SELECT a.grantee,array_agg(n.oid) AS usable FROM pg_catalog.pg_namespace n
            CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) a
            WHERE a.privilege_type='USAGE' GROUP BY a.grantee
          ) SELECT p.rolname,
                'cp6_main_owner_v1'::regnamespace=ANY(ns.usable) AND 'cp6_main_owner_v1.operations'::regclass=ANY(rel.readable) AS journal_read,
                'cp6_main_owner_v1.operations'::regclass=ANY(rel.writable)
                    AND 'cp6_quality_specification_v1.records'::regclass=ANY(rel.writable) AS policy_write,
                'public'::regnamespace=ANY(ns.usable) AND 'public."T_WorkOrder"'::regclass=ANY(rel.readable)
                    AND 'public."T_QualityInspection"'::regclass=ANY(rel.readable) AS mes_read,
                'public."T_QualityInspection"'::regclass=ANY(rel.writable) AS mes_write
            FROM rel JOIN ns USING(grantee) JOIN pg_catalog.pg_roles p ON p.oid=rel.grantee
            WHERE 'cp6_quality_specification_v1'::regnamespace=ANY(ns.usable)
                AND 'cp6_quality_specification_v1.versions'::regclass=ANY(rel.readable)
                AND 'cp6_quality_specification_v1.records'::regclass=ANY(rel.readable)
                AND p.oid<>current_user::regrole LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_quality_policy_v1 TO %I',r.rolname);
            EXECUTE format('GRANT SELECT ON cp6_quality_policy_v1.source_originals TO %I',r.rolname);
            IF r.journal_read THEN
              EXECUTE format('GRANT SELECT ON cp6_quality_policy_v1.revisions TO %I',r.rolname);
              IF r.policy_write THEN EXECUTE format('GRANT INSERT ON cp6_quality_policy_v1.revisions TO %I',r.rolname); END IF;
            END IF;
            IF r.mes_read THEN
              EXECUTE format('GRANT SELECT ON cp6_quality_policy_v1.inspection_sources TO %I',r.rolname);
              IF r.journal_read THEN
                EXECUTE format('GRANT SELECT ON cp6_quality_policy_v1.inspection_adoptions TO %I',r.rolname);
                IF r.mes_write THEN EXECUTE format('GRANT INSERT ON cp6_quality_policy_v1.inspection_adoptions TO %I',r.rolname); END IF;
              END IF;
            END IF;
          END LOOP;
        END $$;
        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",a.code,a.name,a.sort,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('query','读取质检单与策略',19),('policy-draft','编制检验计划与策略',20),('plan-approve','批准检验计划',21),
            ('ground-approve','批准质量豁免依据',22),('policy-approve','批准检验策略',23),('policy-control','控制检验策略版本',24)) a(code,name,sort)
        WHERE m."MenuKey"='mes-quality-inspection' AND NOT EXISTS (SELECT FROM public."Sys_MenuAction" x
            WHERE x."TenantId"=t."Id" AND x."MenuId"=m."MenuId" AND x."ActionCode"=a.code);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("质量计划、策略、依据和采用记录须保留，只支持前滚迁移。");
}
