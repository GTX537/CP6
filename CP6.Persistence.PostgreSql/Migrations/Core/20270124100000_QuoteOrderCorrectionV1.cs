using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270124100000_QuoteOrderCorrectionV1")]
public sealed class QuoteOrderCorrectionV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 唯一销售后继、取消命令和原分配逐份配对。双向外键在提交时核实，不能只改销售头或只记释放。
        CREATE TABLE cp6_sales_order_draft_v1.quote_corrections (
          tenant_id uuid NOT NULL, order_id uuid NOT NULL, successor bigint NOT NULL CHECK(successor>1),
          actor_id uuid NOT NULL, proof_id uuid NOT NULL, allocation_id uuid NOT NULL,
          quote_id uuid NOT NULL, receipt_id uuid NOT NULL, command_id uuid NOT NULL, entry_id uuid NOT NULL,
          receipt_digest text COLLATE "C" NOT NULL CHECK(receipt_digest ~ '^[0-9a-f]{64}$'),
          correction_digest text COLLATE "C" NOT NULL CHECK(correction_digest ~ '^[0-9a-f]{64}$'),
          original bytea NOT NULL CHECK(octet_length(original)>0),
          recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id() CHECK(recorded_xact=pg_current_xact_id()),
          PRIMARY KEY(tenant_id,order_id), UNIQUE(tenant_id,proof_id), UNIQUE(tenant_id,command_id),
          UNIQUE(tenant_id,allocation_id), UNIQUE(tenant_id,entry_id),
          FOREIGN KEY(tenant_id,order_id) REFERENCES cp6_sales_order_draft_v1.quote_sources,
          FOREIGN KEY(tenant_id,order_id,successor) REFERENCES cp6_sales_order_draft_v1.revisions,
          FOREIGN KEY(tenant_id,quote_id,allocation_id) REFERENCES cp6_quote_v1.allocations(tenant_id,quote_id,allocation_id),
          FOREIGN KEY(tenant_id,proof_id) REFERENCES cp6_quote_v1.allocation_releases(tenant_id,proof_id)
            DEFERRABLE INITIALLY DEFERRED
        );
        ALTER TABLE cp6_quote_v1.allocation_releases ADD CONSTRAINT sales_correction_required
          FOREIGN KEY(tenant_id,proof_id) REFERENCES cp6_sales_order_draft_v1.quote_corrections(tenant_id,proof_id)
            DEFERRABLE INITIALLY DEFERRED;
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_sales_order_draft_v1.quote_corrections
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();

        CREATE OR REPLACE FUNCTION cp6_sales_order_draft_v1.guard_quote_root() RETURNS trigger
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
              OR OLD.discarded OR OLD.effective_version IS NOT NULL OR NEW.effective_version IS NOT NULL
              OR OLD.editing_version IS DISTINCT FROM OLD.head_version OR NEW.head_version<>OLD.head_version+1
              OR NEW.discarded IS DISTINCT FROM (NEW.editing_version IS NULL) THEN
              RAISE EXCEPTION '报价订单只允许追加编辑或永久废弃整单' USING ERRCODE='23514';
            END IF;
          END IF;
          RETURN NEW;
        END $fn$;

        CREATE FUNCTION cp6_sales_order_draft_v1.check_quote_correction() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
        BEGIN
          IF NOT EXISTS (
            SELECT FROM cp6_sales_order_draft_v1.quote_corrections c
            JOIN cp6_sales_order_draft_v1.roots r USING(tenant_id,order_id)
            JOIN cp6_sales_order_draft_v1.quote_sources q USING(tenant_id,order_id)
            JOIN cp6_sales_order_draft_v1.revisions v USING(tenant_id,order_id)
            JOIN cp6_sales_order_draft_v1.revisions prior USING(tenant_id,order_id)
            JOIN cp6_quote_v1.allocations a ON (a.tenant_id,a.quote_id,a.order_id,a.allocation_id,a.receipt_id,a.intent_id,a.plan_id)
              =(c.tenant_id,c.quote_id,c.order_id,c.allocation_id,c.receipt_id,q.intent_id,q.plan_id)
            JOIN cp6_quote_v1.allocation_releases l ON (l.tenant_id,l.quote_id,l.allocation_id,l.proof_id)
              =(c.tenant_id,c.quote_id,c.allocation_id,c.proof_id)
            JOIN cp6_main_owner_v1.operations o ON o.tenant_id=c.tenant_id AND o.operation_id=c.command_id
              AND o.owner='Main.Sales.OrderDraft.v1' AND o.contract='ORD-DRAFT/1' AND o.state='COMMITTED'
              AND o.actor_id=c.actor_id AND o.object_ids=ARRAY[c.order_id]
              AND o.audit_json->>'operation'='ORD_DRAFT_CANCEL' AND o.audit_json->>'revision'=c.successor::text
              AND o.audit_json->>'id'=c.order_id::text
            JOIN cp6_main_owner_v1.operations e ON e.tenant_id=c.tenant_id AND e.operation_id=c.entry_id
              AND e.owner='Main.Erp.QuoteAllocation.v1' AND e.contract='QTN-ALLOCATION/1' AND e.state='COMMITTED'
              AND e.actor_id=c.actor_id AND e.object_ids=ARRAY[c.quote_id,q.environment_id]
            JOIN public."T_Order" t ON t."TenantId"=c.tenant_id AND t."Id"=c.order_id
            WHERE c.tenant_id=NEW.tenant_id AND c.order_id=NEW.order_id AND c.recorded_xact=pg_current_xact_id()
              AND (q.quote_id,q.allocation_id,q.receipt_id)=(c.quote_id,c.allocation_id,c.receipt_id)
              AND r.source_kind='QTN' AND r.discarded AND r.head_version=c.successor
              AND r.editing_version IS NULL AND r.effective_version IS NULL
              AND v.version_no=c.successor AND v.actor_id=c.actor_id AND prior.version_no=c.successor-1
              AND prior.snapshot=v.snapshot AND l.set_revision>a.set_revision
              AND t."OrderStatus"='DRAFT' AND NOT t."IsDeleted" AND t."CancelledAt" IS NULL
              AND NOT EXISTS (SELECT FROM cp6_sales_order_draft_v1.schedule_references x WHERE x.tenant_id=c.tenant_id AND x.order_id=c.order_id)
              AND NOT EXISTS (SELECT FROM cp6_sales_order_source_v1.confirmed_scopes x WHERE x.tenant_id=c.tenant_id AND x.order_id=c.order_id)
              AND NOT EXISTS (SELECT FROM cp6_planning_demand_source_v1.lineages x WHERE x.tenant_id=c.tenant_id AND x.order_id=c.order_id)
              AND NOT EXISTS (SELECT FROM public."T_WorkOrder" x WHERE x."TenantId"=c.tenant_id AND x."WebOrderNo"=t."WebOrderNo")
              AND NOT EXISTS (SELECT FROM public."T_OutboundOrder" x WHERE x."TenantId"=c.tenant_id AND x."WebOrderNo"=t."WebOrderNo")
          ) THEN
            RAISE EXCEPTION '报价草稿取消缺少原命令、完整后继或整份释放证明' USING ERRCODE='23514';
          END IF;
          RETURN NULL;
        END $fn$;
        CREATE CONSTRAINT TRIGGER check_quote_correction AFTER UPDATE ON cp6_sales_order_draft_v1.roots
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.source_kind='QTN' AND NEW.discarded)
          EXECUTE FUNCTION cp6_sales_order_draft_v1.check_quote_correction();
        CREATE CONSTRAINT TRIGGER check_quote_correction AFTER INSERT ON cp6_sales_order_draft_v1.quote_corrections
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_sales_order_draft_v1.check_quote_correction();

        REVOKE ALL ON cp6_sales_order_draft_v1.quote_corrections FROM PUBLIC;
        REVOKE ALL ON FUNCTION cp6_sales_order_draft_v1.check_quote_correction() FROM PUBLIC;
        DO $acl$
        DECLARE candidate record;
        BEGIN
          FOR candidate IN
            SELECT DISTINCT r.rolname FROM pg_roles r WHERE r.oid<>current_user::regrole AND (
              EXISTS (SELECT FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.oid='cp6_sales_order_draft_v1.quote_corrections'::regclass AND a.grantee=r.oid)
              OR EXISTS (SELECT FROM pg_proc p,LATERAL aclexplode(p.proacl) a
                WHERE p.oid='cp6_sales_order_draft_v1.check_quote_correction()'::regprocedure AND a.grantee=r.oid))
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_sales_order_draft_v1.quote_corrections FROM %I',candidate.rolname);
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_sales_order_draft_v1.check_quote_correction() FROM %I',candidate.rolname);
          END LOOP;
          FOR candidate IN
            WITH required(rel,field,action) AS (VALUES
              ('cp6_sales_order_draft_v1.roots'::regclass,'discarded','UPDATE'),
              ('cp6_sales_order_draft_v1.roots'::regclass,'head_version','UPDATE'),
              ('cp6_sales_order_draft_v1.roots'::regclass,'editing_version','UPDATE'),
              ('cp6_sales_order_draft_v1.revisions'::regclass,'snapshot','INSERT'),
              ('cp6_sales_order_draft_v1.quote_sources'::regclass,'original','SELECT'),
              ('cp6_main_owner_v1.operations'::regclass,'input_bytes','INSERT'),
              ('cp6_quote_v1.allocations'::regclass,'digest','SELECT'),
              ('cp6_quote_v1.allocation_releases'::regclass,'proof_id','SELECT'),
              ('cp6_quote_v1.allocation_sets'::regclass,'set_digest','INSERT')),
            rights AS (
              SELECT r.rolname,t.rel,t.field,bool_or(a.privilege_type='SELECT') AS reader,
                bool_or(a.privilege_type=t.action AND (t.action<>'INSERT' OR a.whole_table)) AS writer
              FROM required t JOIN pg_class c ON c.oid=t.rel JOIN pg_namespace n ON n.oid=c.relnamespace
              JOIN pg_attribute col ON col.attrelid=t.rel AND col.attname=t.field
              CROSS JOIN LATERAL (
                SELECT ta.grantee,ta.privilege_type,true AS whole_table FROM aclexplode(c.relacl) ta
                UNION ALL SELECT ca.grantee,ca.privilege_type,false FROM aclexplode(col.attacl) ca) a
              JOIN pg_roles r ON r.oid=a.grantee
              WHERE NOT r.rolsuper AND r.oid<>c.relowner AND EXISTS (
                SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
              GROUP BY r.rolname,t.rel,t.field
            )
            SELECT rolname,bool_and(writer) AS writer FROM rights GROUP BY rolname
              HAVING count(*)=9 AND bool_and(reader)
          LOOP
            EXECUTE format('GRANT SELECT ON cp6_sales_order_draft_v1.quote_corrections TO %I',candidate.rolname);
            IF candidate.writer THEN
              EXECUTE format('GRANT INSERT ON cp6_sales_order_draft_v1.quote_corrections,cp6_quote_v1.allocation_releases TO %I',candidate.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("报价整单更正只支持前滚。");
}
