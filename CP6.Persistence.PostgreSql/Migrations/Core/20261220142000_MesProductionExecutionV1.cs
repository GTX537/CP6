using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261220142000_MesProductionExecutionV1")]
public sealed class MesProductionExecutionV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_mes_exec_v1;

        -- 每行均是已确认现场事实、累积状态及按目标投递的不可变发件原件。
        CREATE TABLE cp6_mes_exec_v1.events (
            tenant_id uuid NOT NULL, operation_id uuid NOT NULL, root_id uuid NOT NULL,
            owner text COLLATE "C" GENERATED ALWAYS AS ('Main.Mes.ProductionExecution.v1') STORED,
            intake text COLLATE "C" GENERATED ALWAYS AS ('Main.Mes.WorkOrderIntake.v1') STORED,
            occurrence_id uuid NOT NULL, generation uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
            domain_id uuid NOT NULL, actual_id uuid NOT NULL, source_id uuid NOT NULL, source_revision text NOT NULL,
            action text NOT NULL CHECK(action IN ('START','REPORT','COMPLETE')),
            basis_domains uuid[] NOT NULL DEFAULT '{}' CHECK(action='START' OR cardinality(basis_domains)=0),
            prior_revision bigint GENERATED ALWAYS AS (nullif(revision-1,0)) STORED,
            CHECK((action='START')=(revision=1)),
            unit_start numeric(21,8) NOT NULL DEFAULT 0 CHECK(unit_start>=0 AND (action='START' OR unit_start=0)),
            good numeric(21,8) NOT NULL CHECK(good>=0), defect numeric(21,8) NOT NULL CHECK(defect>=0),
            body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            targets text[] NOT NULL CHECK(cardinality(targets)>0), writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,operation_id), UNIQUE(tenant_id,root_id,occurrence_id,revision),
            UNIQUE(tenant_id,source_id,source_revision),
            -- 后继必须紧接原工序、代次和物理发生的上一版，不能换发生或另起一条报工链。
            UNIQUE(tenant_id,root_id,occurrence_id,generation,domain_id,actual_id,revision),
            FOREIGN KEY(tenant_id,root_id,occurrence_id,generation,domain_id,actual_id,prior_revision)
                REFERENCES cp6_mes_exec_v1.events(tenant_id,root_id,occurrence_id,generation,domain_id,actual_id,revision),
            FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations ON DELETE RESTRICT,
            FOREIGN KEY(tenant_id,intake,root_id) REFERENCES cp6_main_owner_v1.operations ON DELETE RESTRICT
        );
        CREATE UNIQUE INDEX one_execution_generation ON cp6_mes_exec_v1.events(tenant_id,generation) WHERE action='START';
        CREATE UNIQUE INDEX one_actual_registration ON cp6_mes_exec_v1.events(tenant_id,domain_id,actual_id) WHERE action='START';
        CREATE INDEX execution_material_domains ON cp6_mes_exec_v1.events USING gin(basis_domains) WHERE action='START';
        CREATE INDEX execution_domain ON cp6_mes_exec_v1.events(tenant_id,domain_id) WHERE action='START';
        CREATE UNIQUE INDEX one_unit_start ON cp6_mes_exec_v1.events(tenant_id,domain_id) WHERE unit_start>0;

        REVOKE ALL ON SCHEMA cp6_mes_exec_v1 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_mes_exec_v1 FROM PUBLIC;

        CREATE FUNCTION cp6_mes_exec_v1.mapped_tenant() RETURNS uuid
        LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $mapping$
        DECLARE mapped uuid;
        BEGIN
            IF pg_catalog.to_regprocedure('cp6_tenancy_v1.current_tenant_id()') IS NULL THEN RETURN NULL; END IF;
            EXECUTE 'SELECT cp6_tenancy_v1.current_tenant_id()' INTO mapped;
            RETURN mapped;
        END $mapping$;

        REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_mes_exec_v1 FROM PUBLIC;

        DO $acl$
        DECLARE entry record; relation_name text;
        BEGIN
            FOR entry IN SELECT r.rolname FROM pg_catalog.pg_namespace n
                CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) a
                JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                WHERE n.oid='cp6_mes_exec_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_mes_exec_v1 FROM %I',entry.rolname);
            END LOOP;
            FOR entry IN SELECT r.rolname,p.oid::regprocedure AS signature FROM pg_catalog.pg_proc p
                CROSS JOIN LATERAL pg_catalog.aclexplode(p.proacl) a
                JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                WHERE p.pronamespace='cp6_mes_exec_v1'::regnamespace AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION %s FROM %I',entry.signature,entry.rolname);
            END LOOP;
            FOREACH relation_name IN ARRAY ARRAY['events'] LOOP
                FOR entry IN SELECT r.rolname FROM pg_catalog.pg_class c
                    CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
                    JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=to_regclass(format('cp6_mes_exec_v1.%I',relation_name)) AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_mes_exec_v1.%I FROM %I',relation_name,entry.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE cp6_mes_exec_v1.%I ENABLE ROW LEVEL SECURITY',relation_name);
                EXECUTE format('ALTER TABLE cp6_mes_exec_v1.%I FORCE ROW LEVEL SECURITY',relation_name);
                EXECUTE format('CREATE POLICY tenant_rows ON cp6_mes_exec_v1.%I USING (tenant_id=cp6_mes_exec_v1.mapped_tenant()) WITH CHECK (tenant_id=cp6_mes_exec_v1.mapped_tenant())',relation_name);
                EXECUTE format('CREATE TRIGGER keep_original BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_mes_exec_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',relation_name);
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
                          WHERE w.oid='public."T_ProductionResult"'::regclass AND wa.grantee=r.oid AND wu.grantee=r.oid
                            AND wa.privilege_type=a.privilege_type AND wu.privilege_type='USAGE')
                      AND EXISTS (SELECT FROM pg_catalog.pg_class w JOIN pg_catalog.pg_namespace p ON p.oid=w.relnamespace
                          CROSS JOIN LATERAL pg_catalog.aclexplode(w.relacl) wa
                          CROSS JOIN LATERAL pg_catalog.aclexplode(p.nspacl) wu
                          WHERE w.oid='public."T_WorkOrder"'::regclass AND wa.grantee=r.oid AND wu.grantee=r.oid
                            AND wa.privilege_type='SELECT' AND wu.privilege_type='USAGE')
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA cp6_mes_exec_v1 TO %I',entry.rolname);
                    EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_mes_exec_v1.mapped_tenant() TO %I',entry.rolname);
                    EXECUTE format('GRANT %s ON cp6_mes_exec_v1.%I TO %I',entry.privilege_type,relation_name,entry.rolname);
                END LOOP;
            END LOOP;
        END $acl$;

        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("工序执行原件只允许前向迁移。");
}
