using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261212002000_ResourceFactV1")]
public sealed class ResourceFactV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_resource_fact_v1;
        REVOKE ALL ON SCHEMA cp6_resource_fact_v1 FROM PUBLIC;

        CREATE TABLE cp6_resource_fact_v1.evidence(
            tenant_id uuid NOT NULL,
            id uuid NOT NULL,
            body_cipher bytea NOT NULL,
            request_digest text NOT NULL CHECK (request_digest ~ '^[0-9a-f]{64}$'),
            received_at timestamptz NOT NULL,
            PRIMARY KEY(tenant_id,id)
        );
        CREATE TABLE cp6_resource_fact_v1.intents(
            tenant_id uuid NOT NULL,
            command_id uuid NOT NULL,
            intent_id uuid NOT NULL,
            actor_id uuid NOT NULL,
            machine_id uuid NOT NULL,
            evidence_id uuid NOT NULL,
            operation_kind text NOT NULL,
            actor_cipher bytea NOT NULL,
            resource_basis jsonb NOT NULL,
            received_at timestamptz NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,command_id),
            UNIQUE(tenant_id,intent_id),
            UNIQUE(tenant_id,evidence_id),
            FOREIGN KEY(tenant_id,evidence_id) REFERENCES cp6_resource_fact_v1.evidence(tenant_id,id)
        );
        CREATE INDEX resource_fact_intents_due ON cp6_resource_fact_v1.intents(tenant_id,received_at,command_id);

        CREATE TABLE cp6_resource_fact_v1.source_bindings(
            tenant_id uuid NOT NULL,
            source_id uuid NOT NULL,
            machine_id uuid NOT NULL,
            actor_id uuid NOT NULL,
            enabled boolean NOT NULL,
            PRIMARY KEY(tenant_id,source_id,machine_id)
        );
        CREATE TRIGGER resource_fact_binding_authority BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE
            ON cp6_resource_fact_v1.source_bindings FOR EACH STATEMENT
            EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TABLE cp6_resource_fact_v1.source_versions(
            tenant_id uuid NOT NULL,
            source_id uuid NOT NULL,
            source_fact_key text NOT NULL,
            source_revision bigint NOT NULL CHECK(source_revision > 0),
            command_id uuid NOT NULL,
            PRIMARY KEY(tenant_id,source_id,source_fact_key,source_revision),
            UNIQUE(tenant_id,command_id),
            FOREIGN KEY(tenant_id,command_id) REFERENCES cp6_resource_fact_v1.intents(tenant_id,command_id)
        );
        CREATE TABLE cp6_resource_fact_v1.source_messages(
            tenant_id uuid NOT NULL,
            source_id uuid NOT NULL,
            message_id uuid NOT NULL,
            command_id uuid NOT NULL,
            PRIMARY KEY(tenant_id,source_id,message_id),
            FOREIGN KEY(tenant_id,command_id) REFERENCES cp6_resource_fact_v1.source_versions(tenant_id,command_id)
        );

        CREATE TABLE cp6_resource_fact_v1.decisions(
            tenant_id uuid NOT NULL,
            command_id uuid NOT NULL,
            outcome text NOT NULL CHECK (outcome IN ('APPLIED','PENDING','REJECTED','SEALED')),
            result_bytes bytea NOT NULL,
            PRIMARY KEY(tenant_id,command_id),
            FOREIGN KEY(tenant_id,command_id) REFERENCES cp6_resource_fact_v1.intents(tenant_id,command_id)
        );
        CREATE TABLE cp6_resource_fact_v1.attempts(
            tenant_id uuid NOT NULL,
            command_id uuid NOT NULL,
            attempt smallint NOT NULL CHECK(attempt BETWEEN 1 AND 10),
            next_at timestamptz NOT NULL,
            error_code text NOT NULL,
            PRIMARY KEY(tenant_id,command_id,attempt),
            FOREIGN KEY(tenant_id,command_id) REFERENCES cp6_resource_fact_v1.intents(tenant_id,command_id)
        );
        CREATE TABLE cp6_resource_fact_v1.timelines(
            tenant_id uuid NOT NULL,
            machine_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision > 0),
            command_id uuid NOT NULL,
            resource_basis jsonb NOT NULL,
            committed_cut pg_snapshot NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,machine_id,revision),
            UNIQUE(tenant_id,command_id),
            FOREIGN KEY(tenant_id,command_id) REFERENCES cp6_resource_fact_v1.intents(tenant_id,command_id)
        );
        CREATE TABLE cp6_resource_fact_v1.events(
            tenant_id uuid NOT NULL,
            machine_id uuid NOT NULL,
            fact_id uuid NOT NULL,
            timeline_revision bigint NOT NULL,
            decision_revision bigint NOT NULL CHECK (decision_revision > 0),
            body_bytes bytea NOT NULL,
            PRIMARY KEY(tenant_id,fact_id,decision_revision),
            FOREIGN KEY(tenant_id,machine_id,timeline_revision)
                REFERENCES cp6_resource_fact_v1.timelines(tenant_id,machine_id,revision)
        );
        CREATE INDEX resource_fact_events_machine ON cp6_resource_fact_v1.events(tenant_id,machine_id,fact_id,decision_revision DESC);
        CREATE TABLE cp6_resource_fact_v1.conflicts(
            tenant_id uuid NOT NULL,
            machine_id uuid NOT NULL,
            conflict_id uuid NOT NULL,
            timeline_revision bigint NOT NULL,
            body_bytes bytea NOT NULL,
            PRIMARY KEY(tenant_id,conflict_id,timeline_revision),
            FOREIGN KEY(tenant_id,machine_id,timeline_revision)
                REFERENCES cp6_resource_fact_v1.timelines(tenant_id,machine_id,revision)
        );
        CREATE TABLE cp6_resource_fact_v1.invalidations(
            tenant_id uuid NOT NULL,
            machine_id uuid NOT NULL,
            timeline_revision bigint NOT NULL,
            fact_ids uuid[] NOT NULL CHECK(cardinality(fact_ids) > 0),
            PRIMARY KEY(tenant_id,machine_id,timeline_revision),
            FOREIGN KEY(tenant_id,machine_id,timeline_revision)
                REFERENCES cp6_resource_fact_v1.timelines(tenant_id,machine_id,revision)
        );
        DO $acl$
        DECLARE relation_name text; entry record;
        BEGIN
            FOR entry IN SELECT role.rolname FROM pg_catalog.pg_namespace n
                CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) a
                JOIN pg_catalog.pg_roles role ON role.oid=a.grantee
                WHERE n.oid='cp6_resource_fact_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_resource_fact_v1 FROM %I',entry.rolname);
            END LOOP;

            FOREACH relation_name IN ARRAY ARRAY['evidence','intents','source_bindings','source_versions','source_messages',
                'decisions','attempts','timelines','events','conflicts','invalidations']
            LOOP
                EXECUTE format('REVOKE ALL ON TABLE cp6_resource_fact_v1.%I FROM PUBLIC',relation_name);
                FOR entry IN SELECT DISTINCT role.rolname FROM pg_catalog.pg_class c
                    CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
                    JOIN pg_catalog.pg_roles role ON role.oid=a.grantee
                    WHERE c.oid=to_regclass(format('cp6_resource_fact_v1.%I',relation_name)) AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON TABLE cp6_resource_fact_v1.%I FROM %I',relation_name,entry.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE cp6_resource_fact_v1.%I ENABLE ROW LEVEL SECURITY',relation_name);
                EXECUTE format('ALTER TABLE cp6_resource_fact_v1.%I FORCE ROW LEVEL SECURITY',relation_name);
                EXECUTE format('CREATE POLICY tenant_rows ON cp6_resource_fact_v1.%I USING (tenant_id=cp6_resource_control_v1.mapped_tenant()) WITH CHECK (tenant_id=cp6_resource_control_v1.mapped_tenant())',relation_name);
                IF relation_name <> 'source_bindings' THEN
                    EXECUTE format('CREATE TRIGGER resource_fact_keep BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_resource_fact_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',relation_name);
                END IF;
                FOR entry IN
                    SELECT DISTINCT role.rolname, a.privilege_type FROM pg_catalog.pg_class c
                    JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                    CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
                    CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) u
                    JOIN pg_catalog.pg_roles role ON role.oid=a.grantee AND role.oid=u.grantee
                    WHERE c.oid='cp6_main_owner_v1.operations'::regclass AND u.privilege_type='USAGE'
                      AND a.privilege_type IN ('SELECT','INSERT')
                      AND (relation_name <> 'source_bindings' OR a.privilege_type='SELECT')
                      AND EXISTS(SELECT FROM pg_catalog.pg_class e
                          JOIN pg_catalog.pg_namespace s ON s.oid=e.relnamespace
                          CROSS JOIN LATERAL pg_catalog.aclexplode(e.relacl) x
                          CROSS JOIN LATERAL pg_catalog.aclexplode(s.nspacl) y
                          WHERE e.oid='cp6_resource_control_v1.effect_plans'::regclass
                            AND x.grantee=role.oid AND y.grantee=role.oid
                            AND x.privilege_type='SELECT' AND y.privilege_type='USAGE')
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA cp6_resource_fact_v1 TO %I',entry.rolname);
                    EXECUTE format('GRANT %s ON TABLE cp6_resource_fact_v1.%I TO %I',entry.privilege_type,relation_name,entry.rolname);
                END LOOP;
            END LOOP;
        END $acl$;

        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),menu."MenuId",action.code,action.label,action.sort,tenant."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" menu CROSS JOIN public."Sys_Tenants" tenant
        CROSS JOIN (VALUES ('fact.read','读取资源事实',40),('fact.register','登记运行与停机事实',41),
            ('fact.end','结束开放事实',42),('fact.correct-content','更正事实内容',43),
            ('fact.correct-time','更正事实时间',44),('fact.retract','撤回事实效果',45),
            ('conflict.resolve','处置完整冲突组',46),('command.read','读取事实原命令',47),
            ('source.receive','接收已登记的资源来源',48)) action(code,label,sort)
        WHERE menu."MenuKey"='mes-machine' AND NOT EXISTS(
            SELECT FROM public."Sys_MenuAction" existing WHERE existing."MenuId"=menu."MenuId"
              AND existing."TenantId"=tenant."Id" AND existing."ActionCode"=action.code);
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("运行和停机的原件只能前滚恢复。");
}
