using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270106110000_QuoteAcceptanceFactV1")]
public sealed class QuoteAcceptanceFactV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE UNIQUE INDEX issued_quote_identity ON cp6_quote_v1.issued_documents
            (tenant_id,environment_id,quote_id,version_no,document_id);
        CREATE TABLE cp6_quote_v1.acceptance_plans (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, actor_id uuid NOT NULL, plan_id uuid NOT NULL,
            quote_id uuid NOT NULL, version_no bigint NOT NULL, document_id uuid NOT NULL, evidence_id uuid NOT NULL,
            expires_at timestamptz NOT NULL, original bytea NOT NULL CHECK(octet_length(original)>0),
            PRIMARY KEY(tenant_id,plan_id),
            UNIQUE(tenant_id,actor_id,quote_id,version_no,plan_id,evidence_id),
            FOREIGN KEY(tenant_id,environment_id,quote_id,version_no,document_id) REFERENCES cp6_quote_v1.issued_documents
                (tenant_id,environment_id,quote_id,version_no,document_id)
        );
        CREATE TABLE cp6_quote_v1.customer_decisions (
            tenant_id uuid NOT NULL, actor_id uuid NOT NULL, command_key uuid NOT NULL, decision_id uuid NOT NULL,
            quote_id uuid NOT NULL, version_no bigint NOT NULL, revision bigint NOT NULL CHECK(revision=3),
            plan_id uuid NOT NULL, evidence_id uuid NOT NULL, use_key uuid NOT NULL, action text NOT NULL CHECK(action='ACCEPT'),
            original bytea NOT NULL CHECK(octet_length(original)>0),
            PRIMARY KEY(tenant_id,decision_id), UNIQUE(tenant_id,actor_id,command_key), UNIQUE(tenant_id,use_key),
            UNIQUE(tenant_id,quote_id,version_no,decision_id),
            FOREIGN KEY(tenant_id,quote_id,version_no,revision) REFERENCES cp6_quote_v1.controls,
            FOREIGN KEY(tenant_id,actor_id,quote_id,version_no,plan_id,evidence_id) REFERENCES cp6_quote_v1.acceptance_plans
                (tenant_id,actor_id,quote_id,version_no,plan_id,evidence_id)
        );
        CREATE UNIQUE INDEX first_acceptance ON cp6_quote_v1.customer_decisions(tenant_id,quote_id,version_no)
            WHERE action='ACCEPT';
        CREATE TABLE cp6_quote_v1.acceptance_facts (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, version_no bigint NOT NULL, decision_id uuid NOT NULL,
            fact_revision bigint NOT NULL CHECK(fact_revision=1), status text NOT NULL CHECK(status='PROVEN'),
            original bytea NOT NULL CHECK(octet_length(original)>0),
            PRIMARY KEY(tenant_id,quote_id,version_no,decision_id,fact_revision),
            FOREIGN KEY(tenant_id,quote_id,version_no,decision_id) REFERENCES cp6_quote_v1.customer_decisions
                (tenant_id,quote_id,version_no,decision_id)
        );
        CREATE TABLE cp6_quote_v1.active_acceptances (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, version_no bigint NOT NULL, decision_id uuid NOT NULL,
            fact_revision bigint NOT NULL, PRIMARY KEY(tenant_id,quote_id),
            FOREIGN KEY(tenant_id,quote_id,version_no,decision_id,fact_revision) REFERENCES cp6_quote_v1.acceptance_facts
        );
        DO $acl$
        DECLARE recipient record; target text; role_name text;
        BEGIN
          FOREACH target IN ARRAY ARRAY['acceptance_plans','customer_decisions','acceptance_facts','active_acceptances'] LOOP
            EXECUTE format('REVOKE ALL ON cp6_quote_v1.%I FROM PUBLIC',target);
            -- 先清除默认表权限，再按原件的直接持有角色重新授权。
            FOR role_name IN
              SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.relnamespace='cp6_quote_v1'::regnamespace AND c.relname=target AND a.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON cp6_quote_v1.%I FROM %I',target,role_name);
            END LOOP;
            FOR recipient IN
              SELECT r.rolname, count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='INSERT'
                  AND c.oid<>'cp6_quote_v1.issued_documents'::regclass)=3 AS writer
              FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.oid IN ('cp6_main_owner_v1.operations'::regclass,'cp6_quote_v1.issued_documents'::regclass,
                  'cp6_quote_v1.controls'::regclass,'main_bp.use_receipts'::regclass)
                AND NOT r.rolsuper AND r.oid<>c.relowner AND r.rolname NOT LIKE 'pg\_%'
                AND EXISTS (SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
              GROUP BY r.rolname HAVING count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='SELECT')=4
            LOOP
              EXECUTE format('GRANT SELECT ON cp6_quote_v1.%I TO %I',target,recipient.rolname);
              IF recipient.writer THEN
                EXECUTE format('GRANT INSERT ON cp6_quote_v1.%I TO %I',target,recipient.rolname);
              END IF;
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("客户接受事实仅支持前滚。");
}
