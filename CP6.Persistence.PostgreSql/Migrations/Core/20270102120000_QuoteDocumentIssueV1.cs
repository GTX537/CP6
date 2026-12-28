using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270102120000_QuoteDocumentIssueV1")]
public sealed class QuoteDocumentIssueV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE cp6_quote_v1.issued_documents (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, actor_id uuid NOT NULL, command_key uuid NOT NULL,
            quote_id uuid NOT NULL, version_no bigint NOT NULL, revision bigint NOT NULL CHECK(revision=2),
            document_id uuid NOT NULL, plan_id uuid NOT NULL, use_key uuid NOT NULL,
            original bytea NOT NULL CHECK(octet_length(original)>0), payload bytea NOT NULL CHECK(octet_length(payload)>0),
            PRIMARY KEY(tenant_id,document_id), UNIQUE(tenant_id,plan_id), UNIQUE(tenant_id,use_key),
            UNIQUE(tenant_id,quote_id,version_no), UNIQUE(tenant_id,actor_id,command_key),
            FOREIGN KEY(tenant_id,quote_id,version_no,revision) REFERENCES cp6_quote_v1.controls,
            FOREIGN KEY(tenant_id,plan_id) REFERENCES cp6_quote_v1.document_plans,
            CHECK(document_id<>plan_id)
        );
        REVOKE ALL ON cp6_quote_v1.issued_documents FROM PUBLIC;
        DO $acl$
        DECLARE recipient record;
        BEGIN
          FOR recipient IN
            SELECT r.rolname, bool_or(a.privilege_type='INSERT') AS writer
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
            WHERE c.oid='cp6_main_owner_v1.operations'::regclass AND NOT r.rolsuper AND r.oid<>c.relowner
              AND r.rolname NOT LIKE 'pg\_%'
              AND EXISTS (SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=a.grantee AND s.privilege_type='USAGE')
              AND EXISTS (SELECT FROM pg_namespace q CROSS JOIN LATERAL aclexplode(q.nspacl) s
                WHERE q.nspname='cp6_quote_v1' AND s.grantee=a.grantee AND s.privilege_type='USAGE')
            GROUP BY r.rolname HAVING bool_or(a.privilege_type='SELECT')
          LOOP
            EXECUTE format('GRANT SELECT ON cp6_quote_v1.issued_documents TO %I',recipient.rolname);
            IF recipient.writer THEN
              EXECUTE format('GRANT INSERT ON cp6_quote_v1.issued_documents TO %I',recipient.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("正式报价文件签发仅支持前滚。");
}
