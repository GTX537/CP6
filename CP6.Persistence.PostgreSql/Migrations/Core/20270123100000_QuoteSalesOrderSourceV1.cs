using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270123100000_QuoteSalesOrderSourceV1")]
public sealed class QuoteSalesOrderSourceV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE cp6_sales_order_draft_v1.roots DROP CONSTRAINT roots_source_kind_check,
          ADD CONSTRAINT roots_source_kind_check CHECK (
            source_kind IN ('DIRECT_EVIDENCED','EXTERNAL_AUTHORIZED','REPEAT_REFERENCE')
            OR (source_kind='QTN' AND source_intent_key ~ '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
              AND source_intent_key<>'00000000-0000-0000-0000-000000000000'));

        CREATE TABLE cp6_sales_order_draft_v1.quote_sources (
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, order_id uuid NOT NULL,
          quote_id uuid NOT NULL, intent_id uuid NOT NULL, plan_id uuid NOT NULL,
          command_id uuid NOT NULL, allocation_id uuid NOT NULL, receipt_id uuid NOT NULL, use_id uuid NOT NULL,
          source_digest text COLLATE "C" NOT NULL CHECK(source_digest ~ '^[0-9a-f]{64}$'),
          fact_digest text COLLATE "C" NOT NULL CHECK(fact_digest ~ '^[0-9a-f]{64}$'),
          line_count integer NOT NULL CHECK(line_count BETWEEN 1 AND 200),
          original bytea NOT NULL CHECK(octet_length(original)>0),
          PRIMARY KEY(tenant_id,order_id), UNIQUE(tenant_id,intent_id), UNIQUE(tenant_id,command_id),
          UNIQUE(tenant_id,receipt_id), UNIQUE(tenant_id,allocation_id), UNIQUE(tenant_id,use_id),
          FOREIGN KEY(tenant_id,order_id) REFERENCES cp6_sales_order_draft_v1.roots,
          FOREIGN KEY(tenant_id,quote_id,intent_id,plan_id) REFERENCES cp6_quote_v1.order_previews
            (tenant_id,quote_id,intent_id,plan_id)
        );
        CREATE TABLE cp6_sales_order_draft_v1.quote_lines (
          tenant_id uuid NOT NULL, order_id uuid NOT NULL, quote_line_id uuid NOT NULL,
          order_line_id uuid NOT NULL, line_digest text COLLATE "C" NOT NULL CHECK(line_digest ~ '^[0-9a-f]{64}$'),
          PRIMARY KEY(tenant_id,order_id,quote_line_id), UNIQUE(tenant_id,order_line_id),
          FOREIGN KEY(tenant_id,order_id) REFERENCES cp6_sales_order_draft_v1.quote_sources
        );
        CREATE TRIGGER quote_source_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_sales_order_draft_v1.quote_sources
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
        CREATE TRIGGER quote_line_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_sales_order_draft_v1.quote_lines
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();

        -- 即使旧程序不认识新来源，也不能把普通根改成报价、撤销报价或替换来源。
        CREATE FUNCTION cp6_sales_order_draft_v1.guard_quote_root() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
        BEGIN
          IF TG_OP='INSERT' THEN
            IF NEW.source_kind='QTN' THEN
              PERFORM pg_advisory_xact_lock(hashtextextended(
                format('cp6:sales-draft:%s:source:["QTN","%s"]',NEW.tenant_id,NEW.source_intent_key),0));
              IF NEW.discarded OR NEW.head_version<>1 OR NEW.editing_version IS DISTINCT FROM 1 OR NEW.effective_version IS NOT NULL THEN
                RAISE EXCEPTION '报价订单必须从首版草稿开始' USING ERRCODE='23514';
              END IF;
            END IF;
          ELSIF OLD.source_kind='QTN' OR NEW.source_kind='QTN' THEN
            IF (NEW.tenant_id,NEW.order_id,NEW.source_kind,NEW.source_intent_key,NEW.original_operation,NEW.source_input)
              IS DISTINCT FROM (OLD.tenant_id,OLD.order_id,OLD.source_kind,OLD.source_intent_key,OLD.original_operation,OLD.source_input)
              OR NEW.discarded OR NEW.editing_version IS NULL OR NEW.effective_version IS DISTINCT FROM OLD.effective_version THEN
              RAISE EXCEPTION '报价订单来源不可变，取消须经整单释放' USING ERRCODE='23514';
            END IF;
          END IF;
          RETURN NEW;
        END $fn$;
        CREATE TRIGGER guard_quote_root BEFORE INSERT OR UPDATE ON cp6_sales_order_draft_v1.roots
          FOR EACH ROW EXECUTE FUNCTION cp6_sales_order_draft_v1.guard_quote_root();

        CREATE FUNCTION cp6_sales_order_draft_v1.guard_quote_revision() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
        DECLARE initial jsonb; proposed jsonb;
        BEGIN
          IF NEW.version_no>1 AND EXISTS(SELECT FROM cp6_sales_order_draft_v1.roots
            WHERE tenant_id=NEW.tenant_id AND order_id=NEW.order_id AND source_kind='QTN') THEN
            SELECT convert_from(snapshot,'UTF8')::jsonb->'Content' INTO initial FROM cp6_sales_order_draft_v1.revisions
              WHERE tenant_id=NEW.tenant_id AND order_id=NEW.order_id AND version_no=1;
            proposed:=convert_from(NEW.snapshot,'UTF8')::jsonb->'Content';
            IF initial IS NULL OR proposed IS NULL OR
              (initial->'SoldTo',initial->'Currency',initial->'Lines') IS DISTINCT FROM
              (proposed->'SoldTo',proposed->'Currency',proposed->'Lines') THEN
              RAISE EXCEPTION '原报价行、客户、数量和金额不可变' USING ERRCODE='23514';
            END IF;
          END IF;
          RETURN NEW;
        END $fn$;
        CREATE TRIGGER guard_quote_revision BEFORE INSERT ON cp6_sales_order_draft_v1.revisions
          FOR EACH ROW EXECUTE FUNCTION cp6_sales_order_draft_v1.guard_quote_revision();

        -- 提交点再核本单的全部外部效果。不能拿签发或接受用途抵替新单的独立用途。
        CREATE FUNCTION cp6_sales_order_draft_v1.quote_complete() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
        BEGIN
          IF NOT EXISTS(
            SELECT FROM cp6_sales_order_draft_v1.quote_sources q
            JOIN cp6_sales_order_draft_v1.roots r USING(tenant_id,order_id)
            JOIN cp6_sales_order_draft_v1.revisions v USING(tenant_id,order_id)
            JOIN public."T_Order" t ON t."TenantId"=q.tenant_id AND t."Id"=q.order_id
            JOIN cp6_main_owner_v1.operations o ON o.tenant_id=q.tenant_id AND o.operation_id=q.command_id
              AND o.owner='Main.Sales.OrderDraft.v1' AND o.contract='ORD-QTN/1' AND o.state='COMMITTED'
              AND o.object_ids=ARRAY[q.order_id,q.intent_id,q.receipt_id,q.allocation_id,q.use_id]
              AND o.audit_json->>'SourceDigest'=q.source_digest AND o.audit_json->>'FactSnapshotDigest'=q.fact_digest
            JOIN cp6_quote_v1.allocations a ON (a.tenant_id,a.quote_id,a.intent_id,a.plan_id,a.order_id,a.allocation_id,a.receipt_id)
              =(q.tenant_id,q.quote_id,q.intent_id,q.plan_id,q.order_id,q.allocation_id,q.receipt_id)
            JOIN cp6_quote_v1.order_intent_revisions i ON (i.tenant_id,i.quote_id,i.intent_id)=(q.tenant_id,q.quote_id,q.intent_id)
              AND i.state='COMMITTED'
            JOIN main_bp.use_receipts b ON b.tenant_id=q.tenant_id AND b.consumer_owner='Main.Sales'
              AND b.consumer_id=q.intent_id::text AND b.use_key=q.use_id AND b.purpose='SALES_NEW_SOURCE'
              AND b.business_effect_key=q.order_id::text
            WHERE q.tenant_id=NEW.tenant_id AND q.order_id=NEW.order_id AND v.version_no=1
              AND r.source_kind='QTN' AND r.source_intent_key=q.intent_id::text AND r.original_operation=q.command_id
              AND t."OrderStatus"='DRAFT' AND NOT t."IsDeleted" AND NOT r.discarded
              AND q.line_count=(SELECT count(*) FROM cp6_sales_order_draft_v1.quote_lines l
                WHERE l.tenant_id=q.tenant_id AND l.order_id=q.order_id)
              AND q.line_count=jsonb_array_length(convert_from(v.snapshot,'UTF8')::jsonb->'Content'->'Lines')
          ) THEN
            RAISE EXCEPTION '报价订单缺少对应的原件、分配、回执或伙伴用途' USING ERRCODE='23514';
          END IF;
          RETURN NULL;
        END $fn$;
        CREATE CONSTRAINT TRIGGER quote_complete AFTER INSERT ON cp6_sales_order_draft_v1.roots
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.source_kind='QTN')
          EXECUTE FUNCTION cp6_sales_order_draft_v1.quote_complete();
        CREATE CONSTRAINT TRIGGER quote_complete AFTER INSERT ON cp6_sales_order_draft_v1.quote_sources
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_sales_order_draft_v1.quote_complete();
        CREATE CONSTRAINT TRIGGER quote_complete AFTER INSERT ON cp6_sales_order_draft_v1.quote_lines
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_sales_order_draft_v1.quote_complete();

        REVOKE ALL ON cp6_sales_order_draft_v1.quote_sources,cp6_sales_order_draft_v1.quote_lines FROM PUBLIC;
        REVOKE ALL ON FUNCTION cp6_sales_order_draft_v1.guard_quote_root(),cp6_sales_order_draft_v1.guard_quote_revision(),
          cp6_sales_order_draft_v1.quote_complete() FROM PUBLIC;
        DO $acl$
        DECLARE grantee record;
        BEGIN
          FOR grantee IN
            SELECT DISTINCT r.rolname FROM pg_roles r WHERE r.oid<>current_user::regrole AND (
              EXISTS(SELECT FROM pg_class c,LATERAL aclexplode(c.relacl) a WHERE a.grantee=r.oid
                AND c.oid IN ('cp6_sales_order_draft_v1.quote_sources'::regclass,'cp6_sales_order_draft_v1.quote_lines'::regclass))
              OR EXISTS(SELECT FROM pg_proc p,LATERAL aclexplode(p.proacl) a WHERE a.grantee=r.oid AND
                p.oid IN ('cp6_sales_order_draft_v1.guard_quote_root()'::regprocedure,
                'cp6_sales_order_draft_v1.guard_quote_revision()'::regprocedure,'cp6_sales_order_draft_v1.quote_complete()'::regprocedure)))
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_sales_order_draft_v1.quote_sources,cp6_sales_order_draft_v1.quote_lines FROM %I',grantee.rolname);
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_sales_order_draft_v1.guard_quote_root(),cp6_sales_order_draft_v1.guard_quote_revision(),
              cp6_sales_order_draft_v1.quote_complete() FROM %I',grantee.rolname);
          END LOOP;

          FOR grantee IN
            WITH required(rel,field) AS (VALUES
              ('cp6_sales_order_draft_v1.roots'::regclass,'source_input'),
              ('cp6_sales_order_draft_v1.roots'::regclass,'source_intent_key'),
              ('cp6_sales_order_draft_v1.roots'::regclass,'original_operation'),
              ('cp6_sales_order_draft_v1.revisions'::regclass,'snapshot'),
              ('cp6_main_owner_v1.operations'::regclass,'input_bytes')),
            rights AS (
              SELECT r.rolname,t.rel,t.field,bool_or(a.privilege_type='SELECT') AS reader,
                bool_or(a.privilege_type='INSERT' AND a.whole_table) AS writer
              FROM required t JOIN pg_class c ON c.oid=t.rel JOIN pg_namespace n ON n.oid=c.relnamespace
              JOIN pg_attribute col ON col.attrelid=t.rel AND col.attname=t.field
              CROSS JOIN LATERAL (
                SELECT ta.grantee,ta.privilege_type,true AS whole_table FROM aclexplode(c.relacl) ta
                UNION ALL SELECT ca.grantee,ca.privilege_type,false FROM aclexplode(col.attacl) ca) a
              JOIN pg_roles r ON r.oid=a.grantee
              WHERE NOT r.rolsuper AND r.oid<>current_user::regrole AND EXISTS (
                SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
              GROUP BY r.rolname,t.rel,t.field
            )
            SELECT rolname,bool_and(writer) AS writer FROM rights GROUP BY rolname
              HAVING count(*)=5 AND bool_and(reader)
          LOOP
            EXECUTE format('GRANT SELECT ON cp6_sales_order_draft_v1.quote_sources,cp6_sales_order_draft_v1.quote_lines TO %I',grantee.rolname);
            IF grantee.writer THEN
              EXECUTE format('GRANT INSERT ON cp6_sales_order_draft_v1.quote_sources,cp6_sales_order_draft_v1.quote_lines TO %I',grantee.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("销售报价来源与稳定行映射只允许前滚迁移。");
}
