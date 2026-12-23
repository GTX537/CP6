using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261222223000_MesFinalOutputV1")]
public sealed class MesFinalOutputV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_mes_output_v1;
        -- 以顶层事务号区分保存点内的暂存原件。主日志保留原命令、回执与审计。
        CREATE TABLE cp6_mes_output_v1.commands (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, operation_id uuid NOT NULL,
            actor_id uuid NOT NULL, root_id uuid NOT NULL, execution_id uuid NOT NULL,
            owner text COLLATE "C" GENERATED ALWAYS AS ('Main.Mes.FinalOutput.v1') STORED,
            kind text NOT NULL CHECK(kind IN ('PLAN','DECLARE','GRANT','CLOSE')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,operation_id),
            UNIQUE(tenant_id,environment_id,root_id,execution_id,operation_id),
            FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations,
            FOREIGN KEY(tenant_id,execution_id) REFERENCES cp6_mes_exec_v1.events
        );
        -- 普通 EXEC 只在每代结束时给出一个 PRIMARY 集合。该集合整体占用一次，分区和收货不再写计量。
        CREATE TABLE cp6_mes_output_v1.outputs (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, output_id uuid NOT NULL,
            root_id uuid NOT NULL, operation_id uuid NOT NULL, execution_id uuid NOT NULL, adoption_id uuid NOT NULL,
            domain_id uuid NOT NULL, actual_id uuid NOT NULL, occurrence_id uuid NOT NULL, generation uuid NOT NULL,
            revision bigint NOT NULL, technical_id uuid NOT NULL, quantity numeric(21,8) NOT NULL CHECK(quantity>0),
            allowance_id text NOT NULL CHECK(allowance_id='OUTPUT/'||output_id::text),
            body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,output_id), UNIQUE(tenant_id,operation_id), UNIQUE(tenant_id,execution_id),
            UNIQUE(tenant_id,environment_id,domain_id,actual_id), UNIQUE(tenant_id,environment_id,generation),
            UNIQUE(tenant_id,environment_id,root_id,execution_id,output_id),
            FOREIGN KEY(tenant_id,environment_id,root_id,execution_id,operation_id)
                REFERENCES cp6_mes_output_v1.commands(tenant_id,environment_id,root_id,execution_id,operation_id),
            FOREIGN KEY(tenant_id,adoption_id) REFERENCES cp6_mes_wo_exec_v1.decisions,
            FOREIGN KEY(tenant_id,root_id,occurrence_id,generation,domain_id,actual_id,revision)
                REFERENCES cp6_mes_exec_v1.events(tenant_id,root_id,occurrence_id,generation,domain_id,actual_id,revision)
        );
        CREATE TABLE cp6_mes_output_v1.deliveries (
            tenant_id uuid NOT NULL, output_id uuid NOT NULL, target text NOT NULL CHECK(target IN ('SUP','QA','WO')),
            body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,output_id,target),
            FOREIGN KEY(tenant_id,output_id) REFERENCES cp6_mes_output_v1.outputs
        );
        CREATE TABLE cp6_mes_output_v1.grants (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, root_id uuid NOT NULL, execution_id uuid NOT NULL,
            output_id uuid NOT NULL, request_id uuid NOT NULL, operation_id uuid NOT NULL, leaf text NOT NULL,
            start_at numeric(21,8) NOT NULL, end_at numeric(21,8) NOT NULL, CHECK(start_at>=0 AND end_at>start_at),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,request_id), UNIQUE(tenant_id,leaf), UNIQUE(tenant_id,operation_id),
            FOREIGN KEY(tenant_id,environment_id,root_id,execution_id,operation_id)
                REFERENCES cp6_mes_output_v1.commands(tenant_id,environment_id,root_id,execution_id,operation_id),
            FOREIGN KEY(tenant_id,environment_id,root_id,execution_id,output_id)
                REFERENCES cp6_mes_output_v1.outputs(tenant_id,environment_id,root_id,execution_id,output_id),
            FOREIGN KEY(tenant_id,request_id) REFERENCES cp6_inbound_receipt_v1.requests(tenant_id,id)
        );
        CREATE INDEX by_range ON cp6_mes_output_v1.grants(tenant_id,output_id,start_at,end_at);
        CREATE TABLE cp6_mes_output_v1.closures (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, root_id uuid NOT NULL, execution_id uuid NOT NULL,
            output_id uuid NOT NULL, request_id uuid NOT NULL, operation_id uuid NOT NULL,
            state text NOT NULL CHECK(state IN ('NOT_RESERVED','FENCE_ONLY','FENCED_NOT_SENT')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,request_id), UNIQUE(tenant_id,operation_id),
            FOREIGN KEY(tenant_id,environment_id,root_id,execution_id,operation_id)
                REFERENCES cp6_mes_output_v1.commands(tenant_id,environment_id,root_id,execution_id,operation_id),
            FOREIGN KEY(tenant_id,environment_id,root_id,execution_id,output_id)
                REFERENCES cp6_mes_output_v1.outputs(tenant_id,environment_id,root_id,execution_id,output_id),
            FOREIGN KEY(tenant_id,request_id) REFERENCES cp6_inbound_receipt_v1.requests(tenant_id,id)
        );

        REVOKE ALL ON SCHEMA cp6_mes_output_v1 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_mes_output_v1 FROM PUBLIC;
        DO $acl$
        DECLARE entry record; rel text;
        BEGIN
            FOR entry IN SELECT r.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE n.oid='cp6_mes_output_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_mes_output_v1 FROM %I',entry.rolname);
            END LOOP;
            FOREACH rel IN ARRAY ARRAY['commands','outputs','deliveries','grants','closures'] LOOP
                FOR entry IN SELECT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=to_regclass(format('cp6_mes_output_v1.%I',rel)) AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_mes_output_v1.%I FROM %I',rel,entry.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE cp6_mes_output_v1.%I ENABLE ROW LEVEL SECURITY',rel);
                EXECUTE format('ALTER TABLE cp6_mes_output_v1.%I FORCE ROW LEVEL SECURITY',rel);
                EXECUTE format('CREATE POLICY tenant_rows ON cp6_mes_output_v1.%I USING (tenant_id=cp6_mes_exec_v1.mapped_tenant()) WITH CHECK (tenant_id=cp6_mes_exec_v1.mapped_tenant())',rel);
                EXECUTE format('CREATE TRIGGER keep_original BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_mes_output_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',rel);
                -- 直接持有业务原件权限才随迁。涉及 IN 原请求的表另核原请求读权。
                FOR entry IN
                    WITH direct AS (
                        SELECT DISTINCT a.grantee,c.oid,a.privilege_type FROM pg_class c
                        JOIN pg_namespace n ON n.oid=c.relnamespace
                        CROSS JOIN LATERAL aclexplode(c.relacl) a CROSS JOIN LATERAL aclexplode(n.nspacl) u
                        WHERE a.grantee=u.grantee AND u.privilege_type='USAGE'
                          AND c.oid IN ('public."T_WorkOrder"'::regclass,'cp6_mes_exec_v1.events'::regclass,
                              'cp6_mes_wo_exec_v1.decisions'::regclass,'cp6_main_owner_v1.operations'::regclass,
                              'cp6_inbound_receipt_v1.requests'::regclass))
                    SELECT r.rolname,count(*) FILTER(WHERE d.privilege_type='INSERT'
                        AND d.oid IN ('cp6_mes_wo_exec_v1.decisions'::regclass,'cp6_main_owner_v1.operations'::regclass))=2 AS writable
                    FROM direct d JOIN pg_roles r ON r.oid=d.grantee GROUP BY r.rolname
                    HAVING count(*) FILTER(WHERE d.privilege_type='SELECT' AND d.oid<>'cp6_inbound_receipt_v1.requests'::regclass)=4
                       AND (rel NOT IN ('grants','closures') OR count(*) FILTER(WHERE d.privilege_type='SELECT')=5)
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA cp6_mes_output_v1 TO %I',entry.rolname);
                    EXECUTE format('GRANT SELECT ON cp6_mes_output_v1.%I TO %I',rel,entry.rolname);
                    IF entry.writable THEN
                        EXECUTE format('GRANT INSERT ON cp6_mes_output_v1.%I TO %I',rel,entry.rolname);
                    END IF;
                END LOOP;
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("产出与分批原件仅允许前滚。");
}
