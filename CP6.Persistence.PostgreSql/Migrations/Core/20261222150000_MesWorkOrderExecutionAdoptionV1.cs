using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261222150000_MesWorkOrderExecutionAdoptionV1")]
public sealed class MesWorkOrderExecutionAdoptionV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_mes_wo_exec_v1;
        -- 原包与按原命令续办的意图同一行。运输标识允许别名，不用于决定业务版本。
        CREATE TABLE cp6_mes_wo_exec_v1.inbox (
            tenant_id uuid NOT NULL, operation_id uuid NOT NULL, root_id uuid NOT NULL, actor_id uuid NOT NULL,
            message_id uuid NOT NULL, event_id uuid NOT NULL, generation uuid NOT NULL,
            revision bigint NOT NULL CHECK(revision>0), fact_digest text NOT NULL CHECK(fact_digest ~ '^[0-9a-f]{64}$'),
            body bytea NOT NULL, body_digest text NOT NULL CHECK(body_digest=encode(sha256(body),'hex')),
            resolution_intent text NOT NULL DEFAULT 'VERIFY_EXECUTION' CHECK(resolution_intent='VERIFY_EXECUTION'),
            received_at timestamptz NOT NULL DEFAULT clock_timestamp(), writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,operation_id),
            UNIQUE(tenant_id,operation_id,root_id,generation,revision,fact_digest)
        );
        CREATE INDEX by_message ON cp6_mes_wo_exec_v1.inbox(tenant_id,message_id);
        CREATE INDEX by_event ON cp6_mes_wo_exec_v1.inbox(tenant_id,event_id);
        CREATE INDEX by_fact ON cp6_mes_wo_exec_v1.inbox(tenant_id,root_id,generation,revision);

        CREATE TABLE cp6_mes_wo_exec_v1.conflicts (
            tenant_id uuid NOT NULL, operation_id uuid NOT NULL, original_id uuid NOT NULL,
            body bytea NOT NULL, body_digest text NOT NULL CHECK(body_digest=encode(sha256(body),'hex')),
            reason text NOT NULL CHECK(reason IN ('TRANSPORT','FACT')), writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,operation_id,body_digest),
            FOREIGN KEY(tenant_id,original_id) REFERENCES cp6_mes_wo_exec_v1.inbox
        );

        -- 根内 evidence_version 单调递增。每个发生的连续链只有一个末版，查询按末版计算有效性。
        CREATE TABLE cp6_mes_wo_exec_v1.decisions (
            tenant_id uuid NOT NULL, root_id uuid NOT NULL, operation_id uuid NOT NULL, exec_id uuid NOT NULL,
            owner text COLLATE "C" GENERATED ALWAYS AS ('Main.Mes.WorkOrderExecutionAdoption.v1') STORED,
            generation uuid NOT NULL, occurrence_id uuid NOT NULL, domain_id uuid NOT NULL, actual_id uuid NOT NULL,
            revision bigint NOT NULL CHECK(revision>0), prior_revision bigint GENERATED ALWAYS AS (nullif(revision-1,0)) STORED,
            fact_digest text NOT NULL, evidence_version bigint NOT NULL CHECK(evidence_version>0),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,operation_id), UNIQUE(tenant_id,exec_id),
            UNIQUE(tenant_id,root_id,evidence_version), UNIQUE(tenant_id,generation,revision),
            UNIQUE(tenant_id,root_id,occurrence_id,revision), UNIQUE(tenant_id,domain_id,actual_id,revision),
            FOREIGN KEY(tenant_id,operation_id,root_id,generation,revision,fact_digest)
                REFERENCES cp6_mes_wo_exec_v1.inbox(tenant_id,operation_id,root_id,generation,revision,fact_digest),
            FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations,
            FOREIGN KEY(tenant_id,exec_id) REFERENCES cp6_mes_exec_v1.events,
            FOREIGN KEY(tenant_id,root_id,occurrence_id,generation,domain_id,actual_id,revision)
                REFERENCES cp6_mes_exec_v1.events(tenant_id,root_id,occurrence_id,generation,domain_id,actual_id,revision),
            FOREIGN KEY(tenant_id,generation,prior_revision)
                REFERENCES cp6_mes_wo_exec_v1.decisions(tenant_id,generation,revision)
        );
        CREATE TABLE cp6_mes_wo_exec_v1.notifications (
            tenant_id uuid NOT NULL, operation_id uuid NOT NULL,
            target text NOT NULL DEFAULT 'ROOT_METER' CHECK(target='ROOT_METER'),
            body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,operation_id),
            FOREIGN KEY(tenant_id,operation_id) REFERENCES cp6_mes_wo_exec_v1.decisions
        );

        REVOKE ALL ON SCHEMA cp6_mes_wo_exec_v1 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_mes_wo_exec_v1 FROM PUBLIC;
        DO $acl$
        DECLARE entry record; rel text;
        BEGIN
            FOR entry IN SELECT r.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE n.oid='cp6_mes_wo_exec_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_mes_wo_exec_v1 FROM %I',entry.rolname);
            END LOOP;
            FOREACH rel IN ARRAY ARRAY['inbox','conflicts','decisions','notifications'] LOOP
                FOR entry IN SELECT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=to_regclass(format('cp6_mes_wo_exec_v1.%I',rel)) AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_mes_wo_exec_v1.%I FROM %I',rel,entry.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE cp6_mes_wo_exec_v1.%I ENABLE ROW LEVEL SECURITY',rel);
                EXECUTE format('ALTER TABLE cp6_mes_wo_exec_v1.%I FORCE ROW LEVEL SECURITY',rel);
                EXECUTE format('CREATE POLICY tenant_rows ON cp6_mes_wo_exec_v1.%I USING (tenant_id=cp6_mes_exec_v1.mapped_tenant()) WITH CHECK (tenant_id=cp6_mes_exec_v1.mapped_tenant())',rel);
                EXECUTE format('CREATE TRIGGER keep_original BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_mes_wo_exec_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',rel);
                -- 同一直接角色须能读取工单、执行、下达和日志。写权只跟随下达和日志的共同写者。
                FOR entry IN
                    WITH direct AS (
                        SELECT DISTINCT a.grantee,c.oid,a.privilege_type FROM pg_class c
                        JOIN pg_namespace n ON n.oid=c.relnamespace
                        CROSS JOIN LATERAL aclexplode(c.relacl) a CROSS JOIN LATERAL aclexplode(n.nspacl) u
                        WHERE a.grantee=u.grantee AND u.privilege_type='USAGE'
                          AND c.oid IN ('public."T_WorkOrder"'::regclass,'cp6_mes_exec_v1.events'::regclass,
                              'cp6_mes_work_order_release_v1.handoffs'::regclass,'cp6_main_owner_v1.operations'::regclass))
                    SELECT r.rolname,count(*) FILTER(WHERE d.privilege_type='INSERT'
                        AND d.oid IN ('cp6_mes_work_order_release_v1.handoffs'::regclass,'cp6_main_owner_v1.operations'::regclass))=2 AS writable
                    FROM direct d JOIN pg_roles r ON r.oid=d.grantee GROUP BY r.rolname
                    HAVING count(*) FILTER(WHERE d.privilege_type='SELECT')=4
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA cp6_mes_wo_exec_v1 TO %I',entry.rolname);
                    EXECUTE format('GRANT SELECT ON cp6_mes_wo_exec_v1.%I TO %I',rel,entry.rolname);
                    IF entry.writable THEN
                        EXECUTE format('GRANT INSERT ON cp6_mes_wo_exec_v1.%I TO %I',rel,entry.rolname);
                    END IF;
                END LOOP;
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("工单采纳原件只允许前向迁移。");
}
