using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261208061000_GoodsReceiptProviderV1")]
public sealed class GoodsReceiptProviderV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_pur_gr_v1;
        CREATE TABLE cp6_pur_gr_v1.arrivals (
          tenant_id uuid NOT NULL, id uuid NOT NULL, environment_id uuid NOT NULL, po_id uuid NOT NULL,
          producer text NOT NULL, event_id text NOT NULL, original bytea NOT NULL, digest text NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,id), UNIQUE (tenant_id,environment_id,producer,event_id),
          CHECK (octet_length(original)>0 AND digest ~ '^[0-9a-f]{64}$')
        );
        CREATE TABLE cp6_pur_gr_v1.receipts (
          tenant_id uuid NOT NULL, id uuid NOT NULL, arrival_id uuid NOT NULL, po_id uuid NOT NULL, revision_id uuid NOT NULL,
          original bytea NOT NULL, digest text NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,id), FOREIGN KEY (tenant_id,arrival_id) REFERENCES cp6_pur_gr_v1.arrivals,
          CHECK (octet_length(original)>0 AND digest ~ '^[0-9a-f]{64}$')
        );
        CREATE TABLE cp6_pur_gr_v1.slices (
          tenant_id uuid NOT NULL, receipt_id uuid NOT NULL, id uuid NOT NULL, arrival_id uuid NOT NULL, arrival_line text NOT NULL,
          po_id uuid NOT NULL, schedule_id uuid NOT NULL, portion_id uuid NOT NULL,
          from_qty numeric(21,8) NOT NULL, to_qty numeric(21,8) NOT NULL, po_qty numeric(19,6) NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,id), FOREIGN KEY (tenant_id,receipt_id) REFERENCES cp6_pur_gr_v1.receipts,
          FOREIGN KEY (tenant_id,arrival_id) REFERENCES cp6_pur_gr_v1.arrivals,
          CHECK (from_qty>=0 AND to_qty>from_qty AND po_qty>0)
        );
        CREATE INDEX gr_slices_arrival ON cp6_pur_gr_v1.slices(tenant_id,arrival_id,arrival_line,from_qty,to_qty);
        CREATE INDEX gr_slices_po ON cp6_pur_gr_v1.slices(tenant_id,po_id,schedule_id,portion_id);
        CREATE TABLE cp6_pur_gr_v1.facts (
          tenant_id uuid NOT NULL, root_id uuid NOT NULL, kind text NOT NULL, revision bigint NOT NULL,
          original bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,root_id,kind,revision),
          CHECK (kind IN ('GRANT','RECEIVED','VOID') AND revision>0 AND octet_length(original)>0)
        );
        CREATE TABLE cp6_pur_gr_v1.commands (
          tenant_id uuid NOT NULL, actor_id uuid NOT NULL, id uuid NOT NULL, root_id uuid NOT NULL, kind text NOT NULL,
          input_digest text NOT NULL, original bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,actor_id,id),
          CHECK (kind IN ('ARRIVAL','RECEIPT','GRANT','VOID') AND octet_length(original)>0 AND input_digest ~ '^[0-9a-f]{64}$')
        );

        CREATE FUNCTION cp6_pur_gr_v1.committed_facts(uuid,uuid,pg_catalog.pg_snapshot)
        RETURNS TABLE(kind text, revision bigint, original bytea)
        LANGUAGE sql STABLE SET search_path = pg_catalog, pg_temp AS $$
          SELECT f.kind,f.revision,f.original FROM cp6_pur_gr_v1.facts AS f
          WHERE f.tenant_id=$1 AND f.root_id=$2
            AND f.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            AND pg_visible_in_snapshot(f.writer_xid,$3)
        $$;
        -- PO 原行早于 xid8 记录。由当前顶层事务确定纪元，并排除自身尚未提交的子事务。
        -- 其他事务的行先受同一原生 MVCC 快照约束，冻结行也保持有效。
        CREATE FUNCTION cp6_pur_gr_v1.committed_tuple(pg_catalog.xid) RETURNS boolean
        LANGUAGE sql STABLE SET search_path = pg_catalog, pg_temp AS $$
          WITH top AS (SELECT pg_current_xact_id_if_assigned()::text::numeric AS full_id),
          offset_id AS (
            SELECT full_id, age((mod(full_id,4294967296)::text)::xid)::bigint-age($1)::bigint AS delta FROM top
          )
          SELECT CASE WHEN full_id IS NULL OR $1::text::bigint<3 OR delta<0 THEN true
            ELSE pg_xact_status(cast((full_id+delta)::text AS xid8)) IS DISTINCT FROM 'in progress' END
          FROM offset_id
        $$;
        CREATE FUNCTION cp6_pur_gr_v1.hold_arrival(uuid,uuid) RETURNS void
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
          SELECT FROM cp6_pur_gr_v1.arrivals WHERE tenant_id=$1 AND id=$2 FOR UPDATE
        $$;
        CREATE FUNCTION cp6_pur_gr_v1.hold_receipt(uuid,uuid) RETURNS void
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
          SELECT FROM cp6_pur_gr_v1.receipts WHERE tenant_id=$1 AND id=$2 FOR UPDATE
        $$;
        CREATE FUNCTION cp6_pur_gr_v1.immutable() RETURNS trigger
        LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
        BEGIN RAISE EXCEPTION 'GR_ORIGINAL_IMMUTABLE'; END
        $$;
        DO $migration$
        DECLARE obj text; grantee record;
        BEGIN
          FOREACH obj IN ARRAY ARRAY['arrivals','receipts','slices','facts','commands'] LOOP
            EXECUTE format('CREATE TRIGGER gr_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_pur_gr_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_pur_gr_v1.immutable()',obj);
          END LOOP;
          FOR grantee IN
            SELECT DISTINCT a.grantee,r.rolname
            FROM pg_namespace s CROSS JOIN LATERAL aclexplode(s.nspacl) a
            LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE s.nspname='cp6_pur_gr_v1' AND a.grantee<>s.nspowner
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_pur_gr_v1 FROM %s',
              CASE WHEN grantee.grantee=0 THEN 'PUBLIC' ELSE quote_ident(grantee.rolname) END);
          END LOOP;
          FOR grantee IN
            SELECT DISTINCT c.relname,a.grantee,r.rolname
            FROM pg_class c JOIN pg_namespace s ON s.oid=c.relnamespace
            CROSS JOIN LATERAL aclexplode(c.relacl) a LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE s.nspname='cp6_pur_gr_v1' AND c.relkind='r' AND a.grantee<>c.relowner
          LOOP
            EXECUTE format('REVOKE ALL ON TABLE cp6_pur_gr_v1.%I FROM %s',grantee.relname,
              CASE WHEN grantee.grantee=0 THEN 'PUBLIC' ELSE quote_ident(grantee.rolname) END);
          END LOOP;
          FOR grantee IN
            SELECT DISTINCT p.oid::regprocedure AS proc,a.grantee,r.rolname
            FROM pg_proc p JOIN pg_namespace s ON s.oid=p.pronamespace
            CROSS JOIN LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
            LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE s.nspname='cp6_pur_gr_v1' AND a.grantee<>p.proowner
          LOOP
            EXECUTE format('REVOKE ALL ON FUNCTION %s FROM %s',grantee.proc,
              CASE WHEN grantee.grantee=0 THEN 'PUBLIC' ELSE quote_ident(grantee.rolname) END);
          END LOOP;
          -- 同时持有 GR 表与操作回执的直接权限才继承新原件权限。
          FOR grantee IN
            WITH direct AS (
              SELECT n.nspname,c.relname,a.grantee,a.privilege_type
              FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
              WHERE (n.nspname,c.relname) IN (('public','Pur_GoodsReceipt'),('public','Pur_GoodsReceiptLine'),
                    ('cp6_main_owner_v1','operations'))
                AND (n.nspowner=a.grantee OR EXISTS (
                  SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) acl
                  WHERE acl.grantee=a.grantee AND acl.privilege_type='USAGE'))
            )
            SELECT r.rolname,count(*) FILTER(WHERE d.privilege_type='INSERT')=3 AS can_write
            FROM direct d JOIN pg_roles r ON r.oid=d.grantee
            GROUP BY r.rolname HAVING count(*) FILTER(WHERE d.privilege_type='SELECT')=3
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_pur_gr_v1 TO %I',grantee.rolname);
            EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA cp6_pur_gr_v1 TO %I',grantee.rolname);
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_pur_gr_v1.committed_facts(uuid,uuid,pg_catalog.pg_snapshot),cp6_pur_gr_v1.committed_tuple(pg_catalog.xid) TO %I',grantee.rolname);
            IF grantee.can_write THEN
              EXECUTE format('GRANT INSERT ON ALL TABLES IN SCHEMA cp6_pur_gr_v1 TO %I',grantee.rolname);
              EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_pur_gr_v1.hold_arrival(uuid,uuid),cp6_pur_gr_v1.hold_receipt(uuid,uuid) TO %I',grantee.rolname);
            END IF;
          END LOOP;
        END $migration$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("采购到货、GR 原件和范围后继须保留，请通过前滚迁移修订。");
}
