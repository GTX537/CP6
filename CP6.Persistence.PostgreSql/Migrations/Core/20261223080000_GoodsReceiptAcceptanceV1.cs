using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261223080000_GoodsReceiptAcceptanceV1")]
public sealed class GoodsReceiptAcceptanceV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_pur_gr_v1.quality_inbox (
            tenant_id uuid NOT NULL, receipt_id uuid NOT NULL, part_id uuid NOT NULL, task_id uuid NOT NULL,
            producer text NOT NULL, message_id uuid NOT NULL, original_id uuid NOT NULL, slot text NOT NULL,
            seq bigint NOT NULL CHECK (seq>0), state text NOT NULL, actor_id uuid NOT NULL,
            body bytea NOT NULL, digest text NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id,producer,message_id,digest),
            CHECK (state IN ('RECEIVED','ALIAS','CONFLICT','GAP','PENDING_SCOPE') AND octet_length(body)>0)
        );
        CREATE UNIQUE INDEX gr_quality_slot ON cp6_pur_gr_v1.quality_inbox(tenant_id,producer,slot)
          WHERE state NOT IN ('ALIAS','CONFLICT');
        CREATE UNIQUE INDEX gr_transport ON cp6_pur_gr_v1.quality_inbox(tenant_id,producer,message_id)
          WHERE state<>'CONFLICT';
        CREATE INDEX gr_quality_pending ON cp6_pur_gr_v1.quality_inbox(tenant_id,receipt_id,part_id,seq);
        CREATE TABLE cp6_pur_gr_v1.acceptance_claims (
            tenant_id uuid NOT NULL, receipt_id uuid NOT NULL, epoch bigint NOT NULL CHECK(epoch>0),
            actor_id uuid NOT NULL, expires_at timestamptz NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), PRIMARY KEY(tenant_id,receipt_id,epoch)
        );
        CREATE TABLE cp6_pur_gr_v1.acceptance_applications (
            tenant_id uuid NOT NULL, receipt_id uuid NOT NULL, id uuid NOT NULL, revision bigint NOT NULL,
            previous_id uuid, scope_tag text NOT NULL, heads text NOT NULL, actor_id uuid NOT NULL,
            body bytea NOT NULL, digest text NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,id), UNIQUE(tenant_id,receipt_id,scope_tag,heads),
            UNIQUE(tenant_id,receipt_id,revision), UNIQUE NULLS NOT DISTINCT(tenant_id,receipt_id,previous_id),
            FOREIGN KEY (tenant_id,previous_id) REFERENCES cp6_pur_gr_v1.acceptance_applications,
            CHECK(revision>0 AND (revision=1)=(previous_id IS NULL) AND octet_length(body)>0)
        );
        CREATE TABLE cp6_pur_gr_v1.acceptance_commands (
            tenant_id uuid NOT NULL, actor_id uuid NOT NULL, request_id uuid NOT NULL, receipt_id uuid NOT NULL,
            application_id uuid NOT NULL, intent bytea NOT NULL, result bytea NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), PRIMARY KEY(tenant_id,actor_id,request_id),
            FOREIGN KEY(tenant_id,application_id) REFERENCES cp6_pur_gr_v1.acceptance_applications
        );
        CREATE TABLE cp6_pur_gr_v1.acceptance_outbox (
            tenant_id uuid NOT NULL, event_id uuid NOT NULL, receipt_id uuid NOT NULL, kind text NOT NULL,
            body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,kind,event_id), CHECK(kind IN ('QUALITY_RECEIVED','ACCEPTANCE','SCOPE_CHANGED'))
        );
        CREATE TABLE cp6_po_v1.acceptance_snapshots (
            tenant_id uuid NOT NULL, po_id uuid NOT NULL, revision_id uuid NOT NULL, receipt_id uuid NOT NULL,
            application_id uuid NOT NULL, previous_id uuid, fact_digest text NOT NULL, state text NOT NULL,
            body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,application_id), UNIQUE NULLS NOT DISTINCT(tenant_id,receipt_id,previous_id),
            FOREIGN KEY(tenant_id,previous_id) REFERENCES cp6_po_v1.acceptance_snapshots,
            CHECK(state IN ('APPLIED','PRECISION_BLOCKED') AND octet_length(body)>0)
        );
        CREATE INDEX po_acceptance_order ON cp6_po_v1.acceptance_snapshots(tenant_id,po_id,revision_id);
        DO $migration$
        DECLARE obj regclass; role_acl record; originals regclass[];
        BEGIN
          FOREACH obj IN ARRAY ARRAY['cp6_pur_gr_v1.quality_inbox','cp6_pur_gr_v1.acceptance_claims',
            'cp6_pur_gr_v1.acceptance_applications','cp6_pur_gr_v1.acceptance_commands',
            'cp6_pur_gr_v1.acceptance_outbox','cp6_po_v1.acceptance_snapshots']::regclass[]
          LOOP
            EXECUTE format('CREATE TRIGGER gr_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON %s FOR EACH STATEMENT EXECUTE FUNCTION cp6_pur_gr_v1.immutable()',obj);
            FOR role_acl IN SELECT DISTINCT a.grantee,r.rolname FROM pg_class c
              CROSS JOIN LATERAL aclexplode(c.relacl) a LEFT JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.oid=obj AND a.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON %s FROM %s',obj,
                CASE WHEN role_acl.grantee=0 THEN 'PUBLIC' ELSE quote_ident(role_acl.rolname) END);
            END LOOP;
            originals := CASE WHEN obj='cp6_po_v1.acceptance_snapshots'::regclass
              THEN ARRAY['cp6_po_v1.events','cp6_po_v1.commands']::regclass[]
              ELSE ARRAY['cp6_pur_gr_v1.facts','cp6_pur_gr_v1.commands']::regclass[] END;
            FOR role_acl IN
              SELECT r.rolname, count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='INSERT')=2 AS writable
              FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
              JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.oid=ANY(originals) AND (a.grantee=n.nspowner OR EXISTS (
                SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=a.grantee AND s.privilege_type='USAGE'))
              GROUP BY r.rolname HAVING count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='SELECT')=2
            LOOP
              EXECUTE format('GRANT SELECT%s ON %s TO %I',CASE WHEN role_acl.writable THEN ',INSERT' ELSE '' END,obj,role_acl.rolname);
            END LOOP;
          END LOOP;
        END $migration$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("验收原件和订单投影只允许前滚修订。");
}
