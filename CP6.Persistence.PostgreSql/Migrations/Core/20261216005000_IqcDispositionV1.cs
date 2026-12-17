using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261216005000_IqcDispositionV1")]
public sealed class IqcDispositionV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_wms_iqc_v1.dispositions (
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, task_id uuid NOT NULL, revision bigint NOT NULL CHECK (revision>0),
          id uuid NOT NULL, actor_id uuid NOT NULL, state text NOT NULL, decision_id uuid, sequence bigint,
          body bytea NOT NULL CHECK (octet_length(body)>0), digest text NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
          writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,environment_id,task_id,revision),
          UNIQUE (tenant_id,environment_id,id),
          UNIQUE (tenant_id,environment_id,task_id,decision_id),
          UNIQUE (tenant_id,environment_id,task_id,sequence),
          FOREIGN KEY (tenant_id,environment_id,task_id) REFERENCES cp6_wms_iqc_v1.tasks,
          CHECK (state IN ('FROZEN','APPROVED','RETURNED','REJECTED','DECIDED','WITHDRAWN','REOPEN','TRANSFERRED')),
          CHECK ((state IN ('DECIDED','WITHDRAWN')) = (decision_id IS NOT NULL)),
          CHECK ((decision_id IS NULL AND sequence IS NULL) OR (decision_id IS NOT NULL AND sequence IS NOT NULL AND sequence>0))
        );
        -- 每条交接的原键和原字节永久保留。消费回执由各自 Owner 负责。
        CREATE TABLE cp6_wms_iqc_v1.deliveries (
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, task_id uuid NOT NULL,
          decision_id uuid NOT NULL, leg text NOT NULL CHECK (leg IN ('GR','STOCK')), message_id uuid NOT NULL,
          body bytea NOT NULL CHECK (octet_length(body)>0), digest text NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
          writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,environment_id,message_id),
          UNIQUE (tenant_id,environment_id,task_id,decision_id,leg),
          FOREIGN KEY (tenant_id,environment_id,task_id,decision_id)
            REFERENCES cp6_wms_iqc_v1.dispositions(tenant_id,environment_id,task_id,decision_id)
        );
        CREATE TABLE cp6_wms_iqc_v1.effect_uses (
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, task_id uuid NOT NULL, decision_id uuid NOT NULL,
          use_key text NOT NULL, body bytea NOT NULL CHECK (octet_length(body)>0),
          digest text NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'), writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,environment_id,use_key),
          FOREIGN KEY (tenant_id,environment_id,task_id,decision_id)
            REFERENCES cp6_wms_iqc_v1.dispositions(tenant_id,environment_id,task_id,decision_id)
        );
        CREATE INDEX iqc_use_decision ON cp6_wms_iqc_v1.effect_uses(tenant_id,environment_id,task_id,decision_id);
        CREATE TABLE cp6_wms_iqc_v1.impacts (
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, task_id uuid NOT NULL, revision bigint NOT NULL,
          wake_id uuid NOT NULL, body bytea NOT NULL CHECK (octet_length(body)>0),
          digest text NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'), writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,environment_id,task_id,revision), UNIQUE (tenant_id,environment_id,wake_id),
          FOREIGN KEY (tenant_id,environment_id,task_id,revision) REFERENCES cp6_wms_iqc_v1.dispositions
        );
        -- GR 只发现其原收货、原叶的登记关系，不授予观察、决定或交接正文的读权。
        CREATE VIEW cp6_wms_iqc_v1.receipt_dependencies WITH (security_barrier=true) AS
          SELECT t.tenant_id,t.environment_id,t.receipt_id,t.part_id FROM cp6_wms_iqc_v1.tasks t
          WHERE t.writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned() AND EXISTS (
            SELECT FROM cp6_wms_iqc_v1.dispositions d WHERE d.tenant_id=t.tenant_id AND d.environment_id=t.environment_id
              AND d.task_id=t.id AND d.writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned());
        DO $acl$
        DECLARE a record; target text;
        BEGIN
          FOREACH target IN ARRAY ARRAY['dispositions','deliveries','effect_uses','impacts','receipt_dependencies'] LOOP
            FOR a IN
              SELECT DISTINCT x.grantee,r.rolname FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) x
              LEFT JOIN pg_roles r ON r.oid=x.grantee
              WHERE n.nspname='cp6_wms_iqc_v1' AND c.relname=target AND x.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON TABLE cp6_wms_iqc_v1.%I FROM %s',target,
                CASE WHEN a.grantee=0 THEN 'PUBLIC' ELSE quote_ident(a.rolname) END);
            END LOOP;
            FOR a IN
              WITH grants AS (
                SELECT DISTINCT c.oid,x.grantee,x.privilege_type FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) x
                WHERE n.nspname='cp6_wms_iqc_v1' AND c.relname IN ('tasks','observation_events')
                  AND (n.nspowner=x.grantee OR EXISTS (
                    SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) s
                    WHERE s.grantee=x.grantee AND s.privilege_type='USAGE'))
              )
              SELECT r.rolname,count(*) FILTER (WHERE g.privilege_type='INSERT')=2 AS writer
              FROM grants g JOIN pg_roles r ON r.oid=g.grantee
              GROUP BY r.rolname HAVING count(*) FILTER (WHERE g.privilege_type='SELECT')=2
            LOOP
              EXECUTE format('GRANT SELECT ON TABLE cp6_wms_iqc_v1.%I TO %I',target,a.rolname);
              IF a.writer AND target<>'receipt_dependencies' THEN
                EXECUTE format('GRANT INSERT ON TABLE cp6_wms_iqc_v1.%I TO %I',target,a.rolname);
              END IF;
            END LOOP;
          END LOOP;
          FOR a IN
            SELECT r.rolname FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) x
            JOIN pg_roles r ON r.oid=x.grantee
            WHERE n.nspname='cp6_pur_gr_v1' AND c.relname IN ('receipts','slices','facts')
              AND x.privilege_type='SELECT' AND (n.nspowner=x.grantee OR EXISTS (
                SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) s
                WHERE s.grantee=x.grantee AND s.privilege_type='USAGE'))
            GROUP BY r.rolname HAVING count(DISTINCT c.oid)=3
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_wms_iqc_v1 TO %I',a.rolname);
            EXECUTE format('GRANT SELECT ON cp6_wms_iqc_v1.receipt_dependencies TO %I',a.rolname);
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("独立处置、交接及影响原件必须保留，请使用前滚迁移。");
}
