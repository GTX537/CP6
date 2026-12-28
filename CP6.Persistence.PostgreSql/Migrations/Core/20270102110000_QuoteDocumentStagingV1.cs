using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270102110000_QuoteDocumentStagingV1")]
public sealed class QuoteDocumentStagingV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE cp6_quote_v1.document_plans (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, actor_id uuid NOT NULL, command_key uuid NOT NULL,
            plan_id uuid NOT NULL, quote_id uuid NOT NULL, version_no bigint NOT NULL, revision bigint NOT NULL,
            previous_plan_id uuid, original bytea NOT NULL CHECK(octet_length(original)>0),
            byte_length int NOT NULL CHECK(byte_length>0),
            sha256 text COLLATE "C" NOT NULL CHECK(sha256 ~ '^[a-f0-9]{64}$'),
            expires_at timestamptz NOT NULL, payload bytea, state text NOT NULL DEFAULT 'STAGED',
            PRIMARY KEY(tenant_id,plan_id), UNIQUE(tenant_id,actor_id,command_key),
            UNIQUE NULLS NOT DISTINCT(tenant_id,environment_id,actor_id,quote_id,version_no,previous_plan_id),
            FOREIGN KEY(tenant_id,quote_id,version_no,revision) REFERENCES cp6_quote_v1.controls,
            FOREIGN KEY(tenant_id,previous_plan_id) REFERENCES cp6_quote_v1.document_plans,
            CHECK(state IN ('STAGED','REFERENCED','CLEARED')),
            CHECK((state='CLEARED')=(payload IS NULL))
        );
        CREATE INDEX document_plans_due ON cp6_quote_v1.document_plans(tenant_id,environment_id,expires_at,plan_id)
            WHERE state='STAGED';
        REVOKE ALL ON cp6_quote_v1.document_plans FROM PUBLIC;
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
            EXECUTE format('GRANT SELECT ON cp6_quote_v1.document_plans TO %I',recipient.rolname);
            IF recipient.writer THEN
              EXECUTE format('GRANT INSERT,UPDATE(state,payload) ON cp6_quote_v1.document_plans TO %I',recipient.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("报价文件暂存仅支持前滚。");
}
