using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261208030000_InboundReceiptProtocolV1")]
public sealed class InboundReceiptProtocolV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_inbound_receipt_v1;
        CREATE TABLE cp6_inbound_receipt_v1.requests (
          tenant_id uuid NOT NULL, id uuid NOT NULL, environment_id uuid NOT NULL,
          actor_id uuid NOT NULL, request_key uuid NOT NULL, source_kind text NOT NULL,
          gr_operation_id uuid, input bytea NOT NULL, digest text NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY (tenant_id,id),
          CHECK (source_kind IN ('PRODUCTION','TRIAL','PURCHASE')),
          CHECK ((source_kind='PURCHASE')=(gr_operation_id IS NOT NULL)),
          CHECK (octet_length(input) BETWEEN 1 AND 524288 AND digest ~ '^[0-9a-f]{64}$')
        );
        CREATE UNIQUE INDEX inbound_production_request
          ON cp6_inbound_receipt_v1.requests (tenant_id,actor_id,request_key) WHERE gr_operation_id IS NULL;
        CREATE UNIQUE INDEX inbound_purchase_request
          ON cp6_inbound_receipt_v1.requests (tenant_id,gr_operation_id) WHERE gr_operation_id IS NOT NULL;
        CREATE TABLE cp6_inbound_receipt_v1.facts (
          tenant_id uuid NOT NULL, request_id uuid NOT NULL, stage text NOT NULL,
          fact_id uuid NOT NULL, body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY (tenant_id,request_id,stage), UNIQUE (tenant_id,fact_id),
          FOREIGN KEY (tenant_id,request_id) REFERENCES cp6_inbound_receipt_v1.requests (tenant_id,id),
          CHECK (stage IN ('OWNER_CALL','GRANT','STOCK_PLAN','TERMINAL','CLOSE_CALL')),
          CHECK (octet_length(body)>0)
        );
        CREATE TABLE cp6_inbound_receipt_v1.source_roots (
          tenant_id uuid NOT NULL, source_key text NOT NULL,
          PRIMARY KEY (tenant_id,source_key)
        );
        CREATE TABLE cp6_inbound_receipt_v1.source_ranges (
          tenant_id uuid NOT NULL, request_id uuid NOT NULL, line_key text NOT NULL, source_key text NOT NULL,
          from_qty numeric(21,8) NOT NULL, to_qty numeric(21,8) NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY (tenant_id,request_id,line_key),
          FOREIGN KEY (tenant_id,request_id) REFERENCES cp6_inbound_receipt_v1.requests (tenant_id,id),
          FOREIGN KEY (tenant_id,source_key) REFERENCES cp6_inbound_receipt_v1.source_roots (tenant_id,source_key),
          CHECK (from_qty>=0 AND to_qty>from_qty)
        );
        CREATE INDEX inbound_source_ranges ON cp6_inbound_receipt_v1.source_ranges (tenant_id,source_key,from_qty,to_qty);

        CREATE FUNCTION cp6_inbound_receipt_v1.hold_request(uuid,uuid) RETURNS void
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
          SELECT FROM cp6_inbound_receipt_v1.requests WHERE tenant_id=$1 AND id=$2 FOR UPDATE
        $$;
        CREATE FUNCTION cp6_inbound_receipt_v1.hold_source(uuid,text) RETURNS void
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
          SELECT FROM cp6_inbound_receipt_v1.source_roots WHERE tenant_id=$1 AND source_key=$2 FOR UPDATE
        $$;
        CREATE FUNCTION cp6_inbound_receipt_v1.immutable() RETURNS trigger LANGUAGE plpgsql
        SET search_path = pg_catalog, pg_temp AS $$
        BEGIN RAISE EXCEPTION 'IN_ORIGINAL_IMMUTABLE'; END
        $$;

        DO $migration$
        DECLARE obj text; grantee record;
        BEGIN
          REVOKE ALL ON SCHEMA cp6_inbound_receipt_v1 FROM PUBLIC;
          FOREACH obj IN ARRAY ARRAY['requests','facts','source_roots','source_ranges'] LOOP
            EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_inbound_receipt_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_inbound_receipt_v1.immutable()',obj);
          END LOOP;
          FOR grantee IN
            SELECT DISTINCT a.grantee, r.rolname, s.nspname
            FROM pg_namespace s CROSS JOIN LATERAL aclexplode(s.nspacl) a
            LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE s.nspname='cp6_inbound_receipt_v1' AND a.grantee<>s.nspowner
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA %I FROM %s',grantee.nspname,
              CASE WHEN grantee.grantee=0 THEN 'PUBLIC' ELSE quote_ident(grantee.rolname) END);
          END LOOP;
          FOR grantee IN
            SELECT DISTINCT c.relname, a.grantee, r.rolname
            FROM pg_class c JOIN pg_namespace s ON s.oid=c.relnamespace
            CROSS JOIN LATERAL aclexplode(c.relacl) a LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE s.nspname='cp6_inbound_receipt_v1' AND c.relkind='r' AND a.grantee<>c.relowner
          LOOP
            EXECUTE format('REVOKE ALL ON TABLE cp6_inbound_receipt_v1.%I FROM %s',grantee.relname,
              CASE WHEN grantee.grantee=0 THEN 'PUBLIC' ELSE quote_ident(grantee.rolname) END);
          END LOOP;
          FOR grantee IN
            SELECT DISTINCT p.oid::regprocedure AS proc, a.grantee, r.rolname
            FROM pg_proc p JOIN pg_namespace s ON s.oid=p.pronamespace
            CROSS JOIN LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
            LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE s.nspname='cp6_inbound_receipt_v1' AND a.grantee<>p.proowner
          LOOP
            EXECUTE format('REVOKE ALL ON FUNCTION %s FROM %s',grantee.proc,
              CASE WHEN grantee.grantee=0 THEN 'PUBLIC' ELSE quote_ident(grantee.rolname) END);
          END LOOP;
          -- 以收货原件和现行 Owner 权限目录的直接持有者为候选，保留各源模式的 USAGE 约束。
          FOR grantee IN
            WITH direct AS (
              SELECT n.nspname,c.relname,a.grantee,a.privilege_type
              FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
              WHERE (n.nspname,c.relname) IN (('public','T_InboundReceipt'),('public','T_InboundReceiptDetail'),
                    ('cp6_main_owner_v1','operations'))
                AND (n.nspowner=a.grantee OR EXISTS (
                  SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) acl
                  WHERE acl.grantee=a.grantee AND acl.privilege_type='USAGE'))
            )
            SELECT r.rolname, count(*) FILTER (WHERE d.privilege_type='INSERT')=3 AS can_write
            FROM direct d JOIN pg_roles r ON r.oid=d.grantee
            GROUP BY r.rolname HAVING count(*) FILTER (WHERE d.privilege_type='SELECT')=3
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_inbound_receipt_v1 TO %I',grantee.rolname);
            EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA cp6_inbound_receipt_v1 TO %I',grantee.rolname);
            IF grantee.can_write THEN
              EXECUTE format('GRANT INSERT ON ALL TABLES IN SCHEMA cp6_inbound_receipt_v1 TO %I',grantee.rolname);
              EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_inbound_receipt_v1.hold_request(uuid,uuid), cp6_inbound_receipt_v1.hold_source(uuid,text) TO %I',grantee.rolname);
            END IF;
          END LOOP;
        END $migration$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("入库原请求、来源份额和结果必须保留，请通过前滚迁移修订。");
}
