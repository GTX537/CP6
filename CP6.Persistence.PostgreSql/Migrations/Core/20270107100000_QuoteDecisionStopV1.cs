using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270107100000_QuoteDecisionStopV1")]
public sealed class QuoteDecisionStopV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE cp6_quote_v1.customer_decisions
            ALTER COLUMN use_key DROP NOT NULL,
            DROP CONSTRAINT customer_decisions_revision_check,
            DROP CONSTRAINT customer_decisions_action_check,
            ADD CONSTRAINT customer_decisions_transition CHECK (
                (action='ACCEPT' AND revision=3 AND use_key IS NOT NULL) OR
                (action='REJECT' AND revision=3 AND use_key IS NULL) OR
                (action='REVOKE_ACCEPTANCE' AND revision>=4 AND use_key IS NULL));
        CREATE UNIQUE INDEX unique_customer_stop ON cp6_quote_v1.customer_decisions(tenant_id,quote_id,version_no)
            WHERE action IN ('REJECT','REVOKE_ACCEPTANCE');
        CREATE UNIQUE INDEX customer_decision_control ON cp6_quote_v1.customer_decisions(tenant_id,quote_id,version_no,revision);

        -- 仅当前指针可移除。原决定、首事实与用途不授予更新或删除权。
        DO $acl$
        DECLARE recipient text;
        BEGIN
          FOR recipient IN
            SELECT r.rolname FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
            WHERE c.oid IN ('cp6_quote_v1.active_acceptances'::regclass,'cp6_quote_v1.customer_decisions'::regclass,
                'cp6_quote_v1.controls'::regclass,'cp6_main_owner_v1.operations'::regclass)
              AND NOT r.rolsuper AND r.oid<>c.relowner AND r.rolname NOT LIKE 'pg\_%'
              AND EXISTS (SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
            GROUP BY r.rolname HAVING count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='SELECT')=4
              AND count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='INSERT')=4
          LOOP
            EXECUTE format('GRANT DELETE ON cp6_quote_v1.active_acceptances TO %I',recipient);
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("客户停止决定只支持前滚。");
}
