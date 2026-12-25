using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261225100000_IpqcTaskEvidenceV1")]
public sealed class IpqcTaskEvidenceV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_ipqc_v1;
        -- 首次签发的目录与来源证明独立提交。只读已提交前驱，保存点不能提前发布。
        CREATE TABLE cp6_ipqc_v1.sources (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL CHECK(mode IN ('DEMO','REAL')),
            root_id uuid NOT NULL, source_id uuid NOT NULL, source_revision text NOT NULL, stage text NOT NULL,
            domain_owner text NOT NULL, domain_id uuid NOT NULL, directory_revision bigint NOT NULL,
            directory_digest text NOT NULL, body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,stage,source_id,source_revision),
            FOREIGN KEY(tenant_id,environment_id,mode,domain_owner,domain_id,stage,directory_revision,directory_digest)
                REFERENCES cp6_quality_policy_v1.family_cuts(tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision,digest)
        );
        CREATE TABLE cp6_ipqc_v1.tasks (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision=1), cycle integer NOT NULL CHECK(cycle=1),
            stage text NOT NULL, source_id uuid NOT NULL, source_revision text NOT NULL,
            policy_digest text NOT NULL, population_digest text NOT NULL, context_digest text NOT NULL,
            actor_id uuid NOT NULL, operation_id uuid NOT NULL, body bytea NOT NULL,
            digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')), writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,revision),
            UNIQUE(tenant_id,environment_id,mode,stage,source_id,policy_digest,population_digest,cycle),
            UNIQUE(tenant_id,operation_id),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,stage,source_id,source_revision) REFERENCES cp6_ipqc_v1.sources,
            FOREIGN KEY(tenant_id,environment_id,mode,context_digest) REFERENCES cp6_quality_policy_v1.task_contexts
        );
        CREATE TABLE cp6_ipqc_v1.slots (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, revision bigint NOT NULL, slot_id text NOT NULL,
            requirement text NOT NULL, member text NOT NULL, point text NOT NULL, episode text NOT NULL,
            body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,revision,slot_id),
            UNIQUE(tenant_id,environment_id,mode,root_id,task_id,revision,requirement,member,point,episode),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,revision) REFERENCES cp6_ipqc_v1.tasks
        );
        CREATE TABLE cp6_ipqc_v1.commands (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            operation_id uuid NOT NULL, actor_id uuid NOT NULL, action text NOT NULL CHECK(action IN ('I03','I05')),
            context_digest text NOT NULL, task_id uuid, revision bigint,
            owner text COLLATE "C" GENERATED ALWAYS AS ('Main.Mes.Ipqc.v1') STORED,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,operation_id),
            CHECK((action='I03' AND task_id IS NULL AND revision IS NULL) OR
                  (action='I05' AND task_id IS NOT NULL AND revision IS NOT NULL)),
            FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations,
            FOREIGN KEY(tenant_id,environment_id,mode,context_digest) REFERENCES cp6_quality_policy_v1.task_contexts,
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,revision) REFERENCES cp6_ipqc_v1.tasks
        );
        ALTER TABLE cp6_ipqc_v1.tasks ADD FOREIGN KEY(tenant_id,operation_id)
            REFERENCES cp6_ipqc_v1.commands DEFERRABLE INITIALLY DEFERRED;
        REVOKE ALL ON SCHEMA cp6_ipqc_v1 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_ipqc_v1 FROM PUBLIC;
        DO $acl$
        DECLARE entry record; rel text;
        BEGIN
            FOR entry IN SELECT r.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE n.oid='cp6_ipqc_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_ipqc_v1 FROM %I',entry.rolname);
            END LOOP;
            FOREACH rel IN ARRAY ARRAY['sources','tasks','slots','commands'] LOOP
                FOR entry IN SELECT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=to_regclass(format('cp6_ipqc_v1.%I',rel)) AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_ipqc_v1.%I FROM %I',rel,entry.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE cp6_ipqc_v1.%I ENABLE ROW LEVEL SECURITY',rel);
                EXECUTE format('ALTER TABLE cp6_ipqc_v1.%I FORCE ROW LEVEL SECURITY',rel);
                EXECUTE format('CREATE POLICY tenant_rows ON cp6_ipqc_v1.%I USING (tenant_id=cp6_mes_exec_v1.mapped_tenant()) WITH CHECK (tenant_id=cp6_mes_exec_v1.mapped_tenant())',rel);
                EXECUTE format('CREATE TRIGGER keep_original BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_ipqc_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',rel);
                -- 只随原业务证据的直接持有人授权。命令和任务还要求能读取实际策略使用结果。
                FOR entry IN
                    WITH direct AS (
                        SELECT DISTINCT a.grantee,c.oid,a.privilege_type FROM pg_class c
                        JOIN pg_namespace n ON n.oid=c.relnamespace
                        CROSS JOIN LATERAL aclexplode(c.relacl) a CROSS JOIN LATERAL aclexplode(n.nspacl) u
                        WHERE a.grantee=u.grantee AND u.privilege_type='USAGE' AND c.oid IN (
                            'public."T_WorkOrder"'::regclass,'public."T_QualityInspection"'::regclass,
                            'cp6_main_owner_v1.operations'::regclass,'cp6_mes_exec_v1.events'::regclass,
                            'cp6_mes_wo_exec_v1.decisions'::regclass,'cp6_mes_output_v1.outputs'::regclass,
                            'cp6_mes_output_v1.deliveries'::regclass,'cp6_quality_policy_v1.revisions'::regclass,
                            'cp6_quality_policy_v1.task_contexts'::regclass,'cp6_quality_policy_v1.family_cuts'::regclass,
                            'cp6_quality_policy_v1.effect_uses'::regclass))
                    SELECT r.rolname,count(*) FILTER(WHERE d.privilege_type='INSERT' AND d.oid IN (
                        'public."T_QualityInspection"'::regclass,'cp6_main_owner_v1.operations'::regclass,
                        'cp6_quality_policy_v1.task_contexts'::regclass,'cp6_quality_policy_v1.family_cuts'::regclass,
                        'cp6_quality_policy_v1.effect_uses'::regclass))=5 AS writable
                    FROM direct d JOIN pg_roles r ON r.oid=d.grantee GROUP BY r.rolname
                    HAVING count(*) FILTER(WHERE d.privilege_type='SELECT' AND d.oid<>'cp6_quality_policy_v1.effect_uses'::regclass)=10
                        AND (rel='sources' OR count(*) FILTER(WHERE d.privilege_type='SELECT')=11)
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA cp6_ipqc_v1 TO %I',entry.rolname);
                    EXECUTE format('GRANT SELECT ON cp6_ipqc_v1.%I TO %I',rel,entry.rolname);
                    IF entry.writable THEN
                        EXECUTE format('GRANT INSERT ON cp6_ipqc_v1.%I TO %I',rel,entry.rolname);
                    END IF;
                END LOOP;
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("制造检验任务原件仅允许前滚。");
}
