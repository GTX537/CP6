using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270126100000_SpaceNonReceiptV1")]
public sealed class SpaceNonReceiptV1 : Migration
{
    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("未收决定和迟到原包屏障只允许前滚。");

    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE cp6_wms_adoption_v1.non_receipts(
          tenant_id uuid NOT NULL, warehouse_id uuid NOT NULL, operation_id uuid NOT NULL,
          delivery_id uuid NOT NULL, claim_id uuid NOT NULL, consumer_id uuid NOT NULL,
          slot text COLLATE "C" NOT NULL CHECK(slot ~ '^[0-9a-f]{64}$'),
          body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
          raw bytea NOT NULL CHECK(octet_length(raw) BETWEEN 1 AND 2097152),
          recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
          owner text COLLATE "C" GENERATED ALWAYS AS ('Main.Wms.SpaceAdoption.NonReceipt.v1'::text) STORED,
          PRIMARY KEY(tenant_id,operation_id), UNIQUE(tenant_id,delivery_id,claim_id),
          FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations
            DEFERRABLE INITIALLY DEFERRED);
        CREATE INDEX non_receipt_slot ON cp6_wms_adoption_v1.non_receipts(tenant_id,slot);
        CREATE INDEX non_receipt_consumer ON cp6_wms_adoption_v1.non_receipts(tenant_id,consumer_id);
        CREATE TRIGGER adoption_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
          ON cp6_wms_adoption_v1.non_receipts FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
        REVOKE ALL ON cp6_wms_adoption_v1.non_receipts FROM PUBLIC;
        DO $$
        DECLARE r record;
        BEGIN
          FOR r IN SELECT DISTINCT a.grantee::regrole AS who FROM pg_class c,LATERAL aclexplode(c.relacl) a
            WHERE c.oid='cp6_wms_adoption_v1.non_receipts'::regclass AND a.grantee NOT IN (0,c.relowner)
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_wms_adoption_v1.non_receipts FROM %s',r.who);
          END LOOP;
          -- 仅继承运输原件的直接读组。写组还须能直接追加运输原件，不展开组成员。
          FOR r IN SELECT a.grantee::regrole AS who,bool_or(a.privilege_type='INSERT') AS writer
            FROM pg_class c,LATERAL aclexplode(c.relacl) a
            WHERE c.oid='cp6_wms_adoption_v1.deliveries'::regclass AND a.grantee NOT IN (0,c.relowner)
            GROUP BY a.grantee HAVING bool_or(a.privilege_type='SELECT')
          LOOP
            EXECUTE format('GRANT SELECT ON cp6_wms_adoption_v1.non_receipts TO %s',r.who);
            IF r.writer THEN
              EXECUTE format('GRANT INSERT(tenant_id,warehouse_id,operation_id,delivery_id,claim_id,consumer_id,slot,body,digest,raw)
                ON cp6_wms_adoption_v1.non_receipts TO %s',r.who);
            END IF;
          END LOOP;
        END $$;
        """);
}
