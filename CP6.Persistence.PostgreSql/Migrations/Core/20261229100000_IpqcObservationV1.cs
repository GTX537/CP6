using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261229100000_IpqcObservationV1")]
public sealed class IpqcObservationV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 首版任务和槽始终指向甲段原件。版本头由同任务最大已提交版本给出。
        CREATE TABLE cp6_ipqc_v1.task_revisions (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, initial_revision bigint NOT NULL DEFAULT 1 CHECK(initial_revision=1),
            revision bigint NOT NULL CHECK(revision>1), operation_id uuid NOT NULL, actor_id uuid NOT NULL,
            action text NOT NULL CHECK(action IN ('I09','I10','I11')),
            owner text COLLATE "C" GENERATED ALWAYS AS ('Main.Mes.Ipqc.v1') STORED,
            body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,revision),
            UNIQUE(tenant_id,operation_id),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,initial_revision) REFERENCES cp6_ipqc_v1.tasks,
            FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations
        );
        CREATE TABLE cp6_ipqc_v1.observations (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, task_revision bigint NOT NULL, slot_id text NOT NULL,
            observation_id uuid NOT NULL, version bigint NOT NULL CHECK(version>0),
            previous bigint GENERATED ALWAYS AS (CASE WHEN version>1 THEN version-1 END) STORED,
            body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,observation_id,version),
            UNIQUE(tenant_id,environment_id,mode,root_id,task_id,slot_id,version),
            UNIQUE(tenant_id,environment_id,mode,root_id,task_id,slot_id,observation_id,version),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,task_revision) REFERENCES cp6_ipqc_v1.task_revisions,
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,slot_id,observation_id,previous)
                REFERENCES cp6_ipqc_v1.observations(tenant_id,environment_id,mode,root_id,task_id,slot_id,observation_id,version)
        );
        CREATE TABLE cp6_ipqc_v1.initial_claims (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, slot_id text NOT NULL, observation_id uuid NOT NULL,
            initial_revision bigint NOT NULL DEFAULT 1 CHECK(initial_revision=1), recorded_at timestamptz NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,slot_id),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,initial_revision,slot_id) REFERENCES cp6_ipqc_v1.slots,
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,slot_id,observation_id,initial_revision)
                REFERENCES cp6_ipqc_v1.observations(tenant_id,environment_id,mode,root_id,task_id,slot_id,observation_id,version)
        );
        ALTER TABLE cp6_ipqc_v1.observations ADD FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,slot_id)
            REFERENCES cp6_ipqc_v1.initial_claims DEFERRABLE INITIALLY DEFERRED;
        CREATE TABLE cp6_ipqc_v1.reviews (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, task_revision bigint NOT NULL, observation_id uuid NOT NULL, version bigint NOT NULL,
            body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,task_revision,observation_id),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,task_revision) REFERENCES cp6_ipqc_v1.task_revisions,
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,observation_id,version) REFERENCES cp6_ipqc_v1.observations
        );
        DO $acl$
        DECLARE rel text; entry record;
        BEGIN
            FOREACH rel IN ARRAY ARRAY['task_revisions','observations','initial_claims','reviews'] LOOP
                EXECUTE format('REVOKE ALL ON cp6_ipqc_v1.%I FROM PUBLIC',rel);
                FOR entry IN SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=to_regclass(format('cp6_ipqc_v1.%I',rel)) AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_ipqc_v1.%I FROM %I',rel,entry.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE cp6_ipqc_v1.%I ENABLE ROW LEVEL SECURITY',rel);
                EXECUTE format('ALTER TABLE cp6_ipqc_v1.%I FORCE ROW LEVEL SECURITY',rel);
                EXECUTE format('CREATE POLICY tenant_rows ON cp6_ipqc_v1.%I USING (tenant_id=cp6_mes_exec_v1.mapped_tenant()) WITH CHECK (tenant_id=cp6_mes_exec_v1.mapped_tenant())',rel);
                EXECUTE format('CREATE TRIGGER keep_original BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_ipqc_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',rel);
                FOR entry IN
                    SELECT r.rolname, count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='INSERT')=4 AS writable
                    FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.oid IN ('cp6_ipqc_v1.tasks'::regclass,'cp6_ipqc_v1.slots'::regclass,
                        'cp6_ipqc_v1.commands'::regclass,'cp6_main_owner_v1.operations'::regclass)
                      AND EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) u
                          WHERE c.relnamespace=n.oid AND u.grantee=a.grantee AND u.privilege_type='USAGE')
                    GROUP BY r.rolname HAVING count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='SELECT')=4
                LOOP
                    EXECUTE format('GRANT SELECT ON cp6_ipqc_v1.%I TO %I',rel,entry.rolname);
                    IF entry.writable THEN
                        EXECUTE format('GRANT INSERT ON cp6_ipqc_v1.%I TO %I',rel,entry.rolname);
                    END IF;
                END LOOP;
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("制造检验观察原件仅允许前滚。");
}
