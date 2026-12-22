using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220190000_PurchaseOrderDispositionV1")]
public sealed class PurchaseOrderDispositionV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 已消费的原份额保留不变。由申请方对每次商业取消追加准确分量，不重开原 Claim。
        CREATE TABLE cp6_main_owner_v1.pr_po_dispositions (
          tenant_id uuid NOT NULL, operation_id uuid NOT NULL, application_id uuid NOT NULL,
          pr_id uuid NOT NULL, grant_id uuid NOT NULL, claim_id uuid NOT NULL, effect_id uuid NOT NULL,
          grant_version bigint NOT NULL CHECK(grant_version>0), quantity numeric(19,6) NOT NULL CHECK(quantity>0),
          uom text NOT NULL, original bytea NOT NULL CHECK(octet_length(original)>0),
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,operation_id), UNIQUE(tenant_id,application_id,effect_id),
          FOREIGN KEY(tenant_id,pr_id) REFERENCES cp6_main_owner_v1.pr_heads,
          FOREIGN KEY(tenant_id,grant_id) REFERENCES cp6_main_owner_v1.pr_shares,
          FOREIGN KEY(tenant_id,claim_id) REFERENCES cp6_main_owner_v1.pr_claims,
          FOREIGN KEY(tenant_id,effect_id) REFERENCES cp6_po_v1.portions
        );
        CREATE INDEX pr_disposition_by_grant ON cp6_main_owner_v1.pr_po_dispositions(tenant_id,grant_id);
        CREATE TRIGGER pr_disposition_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_main_owner_v1.pr_po_dispositions
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        DO $migration$
        DECLARE entry record;
        BEGIN
          FOR entry IN
            SELECT DISTINCT a.grantee,r.rolname FROM pg_class c
            CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
            LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE c.oid='cp6_main_owner_v1.pr_po_dispositions'::regclass AND a.grantee<>c.relowner
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_main_owner_v1.pr_po_dispositions FROM %s',
                CASE WHEN entry.grantee=0 THEN 'PUBLIC' ELSE quote_ident(entry.rolname) END);
          END LOOP;
          FOR entry IN
            WITH required(rel) AS (VALUES ('cp6_main_owner_v1.pr_shares'::regclass),('cp6_main_owner_v1.pr_claims'::regclass),
              ('cp6_main_owner_v1.pr_outbox'::regclass),('cp6_po_v1.portions'::regclass),('cp6_po_v1.commands'::regclass))
            SELECT r.rolname,count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='INSERT'
              AND c.relname IN ('pr_outbox','commands'))=2 AS writable
            FROM required d JOIN pg_class c ON c.oid=d.rel JOIN pg_namespace n ON c.relnamespace=n.oid
            CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
            JOIN pg_roles r ON r.oid=a.grantee
            WHERE n.nspowner=a.grantee OR EXISTS (SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) s
              WHERE s.grantee=a.grantee AND s.privilege_type='USAGE')
            GROUP BY r.rolname HAVING count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='SELECT')=(SELECT count(*) FROM required)
          LOOP
            EXECUTE format('GRANT SELECT ON cp6_main_owner_v1.pr_po_dispositions TO %I',entry.rolname);
            IF entry.writable THEN
              EXECUTE format('GRANT INSERT ON cp6_main_owner_v1.pr_po_dispositions TO %I',entry.rolname);
            END IF;
          END LOOP;
        END $migration$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("采购订单来源处置只允许前滚修订。");
}
