using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261225110000_QuoteIssueAndSourceV1")]
public sealed class QuoteIssueAndSourceV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_quote_v1;
        REVOKE ALL ON SCHEMA cp6_quote_v1 FROM PUBLIC;
        CREATE TABLE cp6_quote_v1.bindings (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, legal text COLLATE "C" NOT NULL,
            customer uuid NOT NULL, offer text COLLATE "C" NOT NULL, kind text NOT NULL CHECK(kind IN ('MANUAL','INTAKE')),
            creation uuid NOT NULL, original bytea NOT NULL, PRIMARY KEY(tenant_id,quote_id),
            UNIQUE(tenant_id,quote_id,legal,offer,kind)
        );
        CREATE TABLE cp6_quote_v1.claims (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, legal text COLLATE "C" NOT NULL,
            owner text COLLATE "C" NOT NULL CHECK(owner='MAIN_INTAKE'), business_root uuid NOT NULL,
            offer text COLLATE "C" NOT NULL, kind text NOT NULL DEFAULT 'INTAKE' CHECK(kind='INTAKE'),
            PRIMARY KEY(tenant_id,legal,owner,business_root,offer), UNIQUE(tenant_id,quote_id),
            FOREIGN KEY(tenant_id,quote_id,legal,offer,kind)
                REFERENCES cp6_quote_v1.bindings(tenant_id,quote_id,legal,offer,kind)
        );
        CREATE TABLE cp6_quote_v1.selections (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
            selection uuid NOT NULL, original bytea NOT NULL, PRIMARY KEY(tenant_id,selection),
            UNIQUE(tenant_id,quote_id,revision), FOREIGN KEY(tenant_id,quote_id) REFERENCES cp6_quote_v1.bindings
        );
        CREATE TABLE cp6_quote_v1.seals (
            tenant_id uuid NOT NULL,quote_id uuid NOT NULL,version_no bigint NOT NULL CHECK(version_no>0),
            subject_hash text COLLATE "C" NOT NULL CHECK(subject_hash ~ '^[a-f0-9]{64}$'),
            approval uuid NOT NULL, operation uuid NOT NULL, original bytea NOT NULL,
            PRIMARY KEY(tenant_id,quote_id,version_no), UNIQUE(tenant_id,quote_id,subject_hash),
            UNIQUE(tenant_id,quote_id,approval), FOREIGN KEY(tenant_id,quote_id) REFERENCES cp6_quote_v1.bindings
        );
        CREATE TABLE cp6_quote_v1.controls (
            tenant_id uuid NOT NULL,quote_id uuid NOT NULL,version_no bigint NOT NULL,
            revision bigint NOT NULL CHECK(revision>0),status text NOT NULL, original bytea NOT NULL,
            PRIMARY KEY(tenant_id,quote_id,version_no,revision),
            FOREIGN KEY(tenant_id,quote_id,version_no) REFERENCES cp6_quote_v1.seals,
            CHECK(revision<>1 OR status='DRAFT')
        );
        CREATE TABLE cp6_quote_v1.outbox (
            tenant_id uuid NOT NULL,quote_id uuid NOT NULL,ordinal bigint NOT NULL CHECK(ordinal>0),
            event_id text COLLATE "C" NOT NULL, version_no bigint NOT NULL, revision bigint NOT NULL,
            business_digest text NOT NULL, body_hash text NOT NULL, original bytea NOT NULL,
            PRIMARY KEY(tenant_id,quote_id,ordinal), UNIQUE(tenant_id,event_id),
            UNIQUE(tenant_id,quote_id,version_no,revision),
            FOREIGN KEY(tenant_id,quote_id,version_no,revision) REFERENCES cp6_quote_v1.controls
        );
        CREATE TABLE cp6_quote_v1.deliveries (
            tenant_id uuid NOT NULL, event_id text COLLATE "C" NOT NULL, attempts int NOT NULL DEFAULT 0 CHECK(attempts BETWEEN 0 AND 20),
            state text NOT NULL DEFAULT 'PENDING' CHECK(state IN ('PENDING','LEASED','ACK','DEAD')),
            due_at timestamptz NOT NULL DEFAULT clock_timestamp(), lease uuid,
            PRIMARY KEY(tenant_id,event_id), FOREIGN KEY(tenant_id,event_id) REFERENCES cp6_quote_v1.outbox(tenant_id,event_id),
            CHECK((lease IS NOT NULL)=(state='LEASED'))
        );
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_quote_v1 FROM PUBLIC;
        DO $acl$
        DECLARE recipient record;
        BEGIN
          FOR recipient IN
            SELECT r.rolname, bool_or(a.privilege_type='INSERT') AS writer
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
            WHERE c.oid='cp6_main_owner_v1.operations'::regclass AND NOT r.rolsuper AND r.oid<>c.relowner
            AND r.rolname NOT LIKE 'pg\_%' AND EXISTS (SELECT FROM aclexplode(n.nspacl) s
                WHERE s.grantee=a.grantee AND s.privilege_type='USAGE')
            GROUP BY r.rolname HAVING bool_or(a.privilege_type='SELECT')
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_quote_v1 TO %I', recipient.rolname);
            EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA cp6_quote_v1 TO %I', recipient.rolname);
            IF recipient.writer THEN
              EXECUTE format('GRANT INSERT ON ALL TABLES IN SCHEMA cp6_quote_v1 TO %I', recipient.rolname);
              EXECUTE format('GRANT UPDATE(attempts,state,due_at,lease) ON cp6_quote_v1.deliveries TO %I', recipient.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("报价来源认领及控制仅支持前滚。");
}
