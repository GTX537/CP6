using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270121100000_PurchaseRequestConversionPreviewsV1")]
public sealed class PurchaseRequestConversionPreviewsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL search_path=cp6_main_owner_v1,pg_catalog;
        CREATE TABLE pr_conversion_previews (
          tenant_id uuid NOT NULL, environment_id text NOT NULL, preview_id uuid NOT NULL,
          subject uuid NOT NULL, pr_id uuid NOT NULL, draft_id uuid NOT NULL, revision bigint NOT NULL,
          authorization_bytes bytea NOT NULL, input_bytes bytea NOT NULL, output_bytes bytea NOT NULL,
          evidence_bytes bytea NOT NULL, intent_digest jsonb NOT NULL, ledger_digest jsonb NOT NULL,
          created_at timestamptz NOT NULL, expires_at timestamptz NOT NULL CHECK(expires_at>created_at),
          PRIMARY KEY(tenant_id,preview_id),
          UNIQUE(tenant_id,environment_id,subject,pr_id,draft_id),
          FOREIGN KEY(tenant_id,environment_id) REFERENCES pr_installations(tenant_id,environment_id),
          FOREIGN KEY(tenant_id,pr_id,revision) REFERENCES pr_revisions,
          CHECK(octet_length(input_bytes) BETWEEN 1 AND 2097152 AND octet_length(evidence_bytes)>0
            AND octet_length(output_bytes)>0 AND octet_length(authorization_bytes)>0));
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON pr_conversion_previews
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
        CREATE TABLE pr_conversion_control (
          tenant_id uuid NOT NULL, preview_id uuid NOT NULL, state text NOT NULL CHECK(state IN ('ACTIVE','CONSUMED')),
          consumed_by uuid, snapshot_hash text NOT NULL CHECK(snapshot_hash ~ '^[0-9a-f]{64}$'),
          PRIMARY KEY(tenant_id,preview_id), FOREIGN KEY(tenant_id,preview_id) REFERENCES pr_conversion_previews,
          UNIQUE(tenant_id,consumed_by), CHECK((state='ACTIVE')=(consumed_by IS NULL)));
        -- 只采用直接持有业务原件与商业证据读权的角色。预览写入另需原拆合预览和操作原件的写权。
        DO $access$
        DECLARE tab text; recipient record;
        BEGIN
          FOREACH tab IN ARRAY ARRAY['pr_conversion_previews','pr_conversion_control'] LOOP
            FOR recipient IN SELECT DISTINCT a.grantee,r.rolname FROM pg_class c
              CROSS JOIN LATERAL aclexplode(c.relacl) a LEFT JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.relnamespace='cp6_main_owner_v1'::regnamespace AND c.relname=tab AND a.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON cp6_main_owner_v1.%I FROM %s',tab,
                CASE WHEN recipient.grantee=0 THEN 'PUBLIC' ELSE quote_ident(recipient.rolname) END);
            END LOOP;
            FOR recipient IN
              WITH required(rel) AS (VALUES ('pr_heads'::regclass),('pr_revisions'),('pr_lines'),('pr_roots'),
                ('pr_shares'),('pr_assignments'),('pr_changes'),('pr_previews'),('pr_submissions'),
                ('pr_decision_streams'),('pr_decision_inbox'),('pr_application_receipts'),('pr_outbox'),('operations'),
                ('cp6_po_v1.site_access'),('cp6_po_v1.evidence'),('cp6_po_v1.evidence_readers')),
              direct AS (SELECT c.oid,a.grantee,a.privilege_type FROM required q JOIN pg_class c ON c.oid=q.rel
                CROSS JOIN LATERAL aclexplode(c.relacl) a WHERE a.grantee<>c.relowner)
              SELECT r.rolname,count(*) FILTER(WHERE privilege_type='INSERT' AND d.oid IN
                  ('pr_previews'::regclass,'operations'::regclass))=2 AS writer
              FROM direct d JOIN pg_roles r ON r.oid=d.grantee WHERE NOT r.rolsuper AND r.rolname !~ '^pg_'
              GROUP BY r.rolname HAVING count(DISTINCT d.oid) FILTER(WHERE privilege_type='SELECT')=(SELECT count(*) FROM required)
            LOOP
              EXECUTE format('GRANT %s ON cp6_main_owner_v1.%I TO %I',
                  CASE WHEN recipient.writer THEN 'SELECT,INSERT' ELSE 'SELECT' END,tab,recipient.rolname);
              IF recipient.writer AND tab='pr_conversion_control' THEN
                EXECUTE format('GRANT UPDATE(state,consumed_by) ON cp6_main_owner_v1.pr_conversion_control TO %I',recipient.rolname);
              END IF;
            END LOOP;
          END LOOP;
        END $access$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("采购申请的商业预览原件只允许前滚。");
}
