using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270108100000_QuoteAcceptanceCorrectionV1")]
public sealed class QuoteAcceptanceCorrectionV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE cp6_quote_v1.acceptance_facts
            DROP CONSTRAINT acceptance_facts_status_check,
            DROP CONSTRAINT acceptance_facts_fact_revision_check,
            ADD CONSTRAINT acceptance_fact_transition CHECK (
              (fact_revision=1 AND status='PROVEN') OR (fact_revision>1 AND status IN ('PROVEN','UNPROVEN')));

        -- 原评估与完整预览使用同一份受保护读切点。未知切点不能转成可执行计划。
        CREATE TABLE cp6_quote_v1.correction_plans (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, version_no bigint NOT NULL, decision_id uuid NOT NULL,
            actor_id uuid NOT NULL, plan_id uuid NOT NULL, kind text NOT NULL, knowledge text NOT NULL, held boolean NOT NULL,
            coordinator uuid, vector text, proof text, captured_at timestamptz,
            original bytea NOT NULL CHECK(octet_length(original)>0),
            PRIMARY KEY(tenant_id,plan_id),
            FOREIGN KEY(tenant_id,quote_id,version_no,decision_id) REFERENCES cp6_quote_v1.customer_decisions
                (tenant_id,quote_id,version_no,decision_id),
            CHECK(kind IN ('CORRECTION_READ','CORRECTION')),
            CHECK((knowledge='UNPROVEN' AND kind='CORRECTION_READ' AND NOT held AND coordinator IS NULL
                    AND vector IS NULL AND proof IS NULL AND captured_at IS NULL) OR
                  (knowledge='PROVEN' AND held AND coordinator IS NOT NULL AND coordinator<>'00000000-0000-0000-0000-000000000000'
                    AND vector IS NOT NULL AND vector ~ '^[a-f0-9]{64}$' AND proof IS NOT NULL AND proof ~ '^[a-f0-9]{64}$'
                    AND captured_at IS NOT NULL))
        );
        -- 换证不必递增控制修订。事件原件由共同命令账持久化，另按业务键防重。
        CREATE UNIQUE INDEX quote_impact_fact_revision ON cp6_main_owner_v1.operations
            (tenant_id,(object_ids[1]),(object_ids[3]),((audit_json->>'Revision')::bigint))
            WHERE owner='Main.Erp.QuoteFactImpact.v1';

        DO $acl$
        DECLARE recipient record; role_name text;
        BEGIN
          REVOKE ALL ON cp6_quote_v1.correction_plans FROM PUBLIC;
          FOR role_name IN
            SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles r ON r.oid=a.grantee
            WHERE c.oid='cp6_quote_v1.correction_plans'::regclass AND a.grantee<>c.relowner
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_quote_v1.correction_plans FROM %I',role_name);
          END LOOP;
          FOR recipient IN
            SELECT r.rolname,count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='INSERT')=5 AS writer
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
            WHERE c.oid IN ('cp6_quote_v1.customer_decisions'::regclass,'cp6_quote_v1.acceptance_facts'::regclass,
                'cp6_quote_v1.active_acceptances'::regclass,'cp6_quote_v1.controls'::regclass,'cp6_main_owner_v1.operations'::regclass)
              AND NOT r.rolsuper AND r.oid<>c.relowner AND r.rolname NOT LIKE 'pg\_%'
              AND EXISTS (SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
            GROUP BY r.rolname HAVING count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='SELECT')=5
          LOOP
            EXECUTE format('GRANT SELECT ON cp6_quote_v1.correction_plans TO %I',recipient.rolname);
            IF recipient.writer THEN
              EXECUTE format('GRANT INSERT ON cp6_quote_v1.correction_plans TO %I',recipient.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("接受证据更正只支持前滚。");
}
