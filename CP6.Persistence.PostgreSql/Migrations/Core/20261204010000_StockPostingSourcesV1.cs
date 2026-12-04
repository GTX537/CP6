using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261204010000_StockPostingSourcesV1")]
public sealed class StockPostingSourcesV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_stock_posting_v1;
        REVOKE ALL ON SCHEMA cp6_stock_posting_v1 FROM PUBLIC;

        CREATE TABLE cp6_stock_posting_v1.executions(
          tenant_id uuid NOT NULL, producer text COLLATE "C" NOT NULL CHECK(length(producer) BETWEEN 1 AND 64),
          execution_key text COLLATE "C" NOT NULL CHECK(length(execution_key) BETWEEN 1 AND 160),
          write_kind text NOT NULL CHECK(write_kind IN ('POSTING','CLAIM_CREATE','CLAIM_BACKING','CLAIM_ALLOCATE',
            'CLAIM_PICK','CLAIM_RELEASE','CLAIM_REBIND','HOLD_PLACE','HOLD_RELEASE','CORRECTION_APPLY',
            'RECONCILIATION_APPLY','SOURCE_APPLICATION')),
          business_digest text NOT NULL CHECK(business_digest ~ '^[0-9a-f]{64}$'),
          scope_digest text NOT NULL CHECK(scope_digest ~ '^[0-9a-f]{64}$'),
          terminal_owner text NOT NULL, terminal_id uuid NOT NULL, result_digest text NOT NULL CHECK(result_digest ~ '^[0-9a-f]{64}$'),
          PRIMARY KEY(tenant_id,producer,execution_key), UNIQUE(tenant_id,terminal_owner,terminal_id)
        );
        CREATE TABLE cp6_stock_posting_v1.aliases(
          tenant_id uuid NOT NULL, producer text COLLATE "C" NOT NULL CHECK(length(producer) BETWEEN 1 AND 64),
          execution_key text COLLATE "C" NOT NULL CHECK(length(execution_key) BETWEEN 1 AND 160),
          origin text COLLATE "C" NOT NULL, origin_key text COLLATE "C" NOT NULL,
          proof_digest text NOT NULL CHECK(proof_digest ~ '^[0-9a-f]{64}$'),
          PRIMARY KEY(tenant_id,producer,execution_key),
          FOREIGN KEY(tenant_id,origin,origin_key) REFERENCES cp6_stock_posting_v1.executions
        );
        CREATE TABLE cp6_stock_posting_v1.source_uses(
          tenant_id uuid NOT NULL, producer text COLLATE "C" NOT NULL CHECK(length(producer) BETWEEN 1 AND 64),
          occurrence_key text COLLATE "C" NOT NULL CHECK(length(occurrence_key) BETWEEN 1 AND 160),
          effect_key text COLLATE "C" NOT NULL CHECK(length(effect_key) BETWEEN 1 AND 160),
          origin text COLLATE "C" NOT NULL, origin_key text COLLATE "C" NOT NULL,
          allowance_key text NOT NULL CHECK(allowance_key ~ '^[0-9a-f]{64}$'),
          allowance_digest text NOT NULL CHECK(allowance_digest ~ '^[0-9a-f]{64}$'),
          base_unit_digest text NOT NULL CHECK(base_unit_digest ~ '^[0-9a-f]{64}$'),
          ceiling numeric(21,8) NOT NULL CHECK(ceiling>0), amount numeric(21,8) NOT NULL CHECK(amount>=0 AND amount<=ceiling),
          PRIMARY KEY(tenant_id,producer,occurrence_key,effect_key),
          FOREIGN KEY(tenant_id,origin,origin_key) REFERENCES cp6_stock_posting_v1.executions
        );
        CREATE INDEX stock_source_allowance ON cp6_stock_posting_v1.source_uses(tenant_id,allowance_key);
        CREATE INDEX stock_source_origin ON cp6_stock_posting_v1.source_uses(tenant_id,origin,origin_key);

        CREATE TABLE cp6_stock_posting_v1.legs(
          tenant_id uuid NOT NULL,terminal_owner text NOT NULL,terminal_id uuid NOT NULL,line_key text COLLATE "C" NOT NULL,
          ordinal integer NOT NULL CHECK(ordinal IN (0,1)),kind text NOT NULL CHECK(kind IN ('SOURCE','DIFFERENCE','LOCATION','TRANSIT','EXTERNAL','CONSUMED')),
          delta numeric(21,8) NOT NULL CHECK((ordinal=0 AND delta<0) OR (ordinal=1 AND delta>0)),
          unit_digest text NOT NULL CHECK(unit_digest ~ '^[0-9a-f]{64}$'),movement_id uuid,body bytea NOT NULL,
          opposite integer GENERATED ALWAYS AS (1-ordinal) STORED, reciprocal numeric(21,8) GENERATED ALWAYS AS (-delta) STORED,
          CHECK((kind='LOCATION')=(movement_id IS NOT NULL)),
          PRIMARY KEY(tenant_id,terminal_owner,terminal_id,line_key,ordinal),
          UNIQUE(tenant_id,terminal_owner,terminal_id,line_key,ordinal,delta,unit_digest),UNIQUE(tenant_id,movement_id),
          FOREIGN KEY(tenant_id,terminal_owner,terminal_id) REFERENCES cp6_stock_posting_v1.executions(tenant_id,terminal_owner,terminal_id)
            DEFERRABLE INITIALLY DEFERRED,
          FOREIGN KEY(tenant_id,terminal_owner,terminal_id,line_key,opposite,reciprocal,unit_digest)
            REFERENCES cp6_stock_posting_v1.legs(tenant_id,terminal_owner,terminal_id,line_key,ordinal,delta,unit_digest)
            DEFERRABLE INITIALLY DEFERRED
        );
        CREATE TABLE cp6_stock_posting_v1.root_legs(
          tenant_id uuid NOT NULL,terminal_owner text NOT NULL,terminal_id uuid NOT NULL,line_key text COLLATE "C" NOT NULL,
          ordinal integer NOT NULL,root_id uuid NOT NULL,range_from numeric(21,8) NOT NULL,range_to numeric(21,8) NOT NULL,
          account_digest text NOT NULL CHECK(account_digest ~ '^[0-9a-f]{64}$'),CHECK(range_from>=0 AND range_to>range_from),
          PRIMARY KEY(tenant_id,terminal_owner,terminal_id,line_key,ordinal,root_id,range_from),
          FOREIGN KEY(tenant_id,terminal_owner,terminal_id,line_key,ordinal) REFERENCES cp6_stock_posting_v1.legs
        );
        CREATE INDEX stock_root_account ON cp6_stock_posting_v1.root_legs(tenant_id,root_id,account_digest,range_from,range_to);
        CREATE TABLE cp6_stock_posting_v1.root_identities(
          tenant_id uuid NOT NULL,root_id uuid NOT NULL,origin_site uuid NOT NULL,dimensions bytea NOT NULL,
          terminal_owner text NOT NULL,terminal_id uuid NOT NULL,line_key text NOT NULL,source_basis bytea NOT NULL,
          PRIMARY KEY(tenant_id,root_id),FOREIGN KEY(tenant_id,terminal_owner,terminal_id)
            REFERENCES cp6_stock_posting_v1.executions(tenant_id,terminal_owner,terminal_id) DEFERRABLE INITIALLY DEFERRED
        );
        CREATE TABLE cp6_stock_posting_v1.command_keys(
          tenant_id uuid NOT NULL,command_id uuid NOT NULL,terminal_owner text NOT NULL,terminal_id uuid NOT NULL,
          PRIMARY KEY(tenant_id,command_id),FOREIGN KEY(tenant_id,terminal_owner,terminal_id)
            REFERENCES cp6_stock_posting_v1.executions(tenant_id,terminal_owner,terminal_id) DEFERRABLE INITIALLY DEFERRED
        );
        CREATE TABLE cp6_stock_posting_v1.results(
          tenant_id uuid NOT NULL,owner text NOT NULL,terminal_id uuid NOT NULL,
          intent_id uuid NOT NULL,command_id uuid NOT NULL,actor_id uuid NOT NULL,body bytea NOT NULL,original_intent bytea NOT NULL,
          UNIQUE(tenant_id,command_id),
          PRIMARY KEY(tenant_id,owner,terminal_id),
          FOREIGN KEY(tenant_id,owner,terminal_id) REFERENCES cp6_stock_posting_v1.executions(tenant_id,terminal_owner,terminal_id)
            DEFERRABLE INITIALLY DEFERRED
        );
        CREATE TABLE cp6_stock_posting_v1.outbox(
          tenant_id uuid NOT NULL,event_id uuid NOT NULL,owner text NOT NULL,terminal_id uuid NOT NULL,
          event_type text NOT NULL CHECK(event_type IN ('STOCK_QUANTITY_POSTED','STOCK_ACTION_APPLIED','STOCK_CONTINUATION_APPLIED','STOCK_SOURCE_CLOSED','STOCK_SOURCE_REJECTED')),payload bytea NOT NULL,
          PRIMARY KEY(tenant_id,event_id),UNIQUE(tenant_id,owner,terminal_id,event_type),
          FOREIGN KEY(tenant_id,owner,terminal_id) REFERENCES cp6_stock_posting_v1.executions(tenant_id,terminal_owner,terminal_id)
            DEFERRABLE INITIALLY DEFERRED
        );
        CREATE TABLE cp6_stock_posting_v1.resolved_ranges(
          tenant_id uuid NOT NULL,fact_id uuid NOT NULL,line_key text NOT NULL,
          range_from numeric(21,8) NOT NULL,range_to numeric(21,8) NOT NULL CHECK(range_to>range_from AND range_from>=0),
          unit_digest text NOT NULL CHECK(unit_digest ~ '^[0-9a-f]{64}$'),body bytea NOT NULL,
          terminal_owner text NOT NULL,terminal_id uuid NOT NULL,PRIMARY KEY(tenant_id,fact_id,line_key,range_from),
          FOREIGN KEY(tenant_id,terminal_owner,terminal_id) REFERENCES cp6_stock_posting_v1.executions(tenant_id,terminal_owner,terminal_id)
        );
        CREATE TABLE cp6_stock_posting_v1.action_results(
          tenant_id uuid NOT NULL, subject_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
          terminal_owner text NOT NULL,terminal_id uuid NOT NULL,actor_id uuid NOT NULL,command_id uuid NOT NULL,body bytea NOT NULL,original_intent bytea NOT NULL,
          UNIQUE(tenant_id,command_id),
          PRIMARY KEY(tenant_id,subject_id,revision),UNIQUE(tenant_id,terminal_owner,terminal_id),
          FOREIGN KEY(tenant_id,terminal_owner,terminal_id) REFERENCES cp6_stock_posting_v1.executions(tenant_id,terminal_owner,terminal_id)
            DEFERRABLE INITIALLY DEFERRED
        );
        CREATE TABLE cp6_stock_posting_v1.control_ranges(
          tenant_id uuid NOT NULL,subject_id uuid NOT NULL,revision bigint NOT NULL,ordinal integer NOT NULL,
          binding_id uuid NOT NULL,state text NOT NULL CHECK(state IN ('RESERVED','ALLOCATED','PICKED','HOLD')),
          root_id uuid NOT NULL,range_from numeric(21,8) NOT NULL,range_to numeric(21,8) NOT NULL,
          change integer NOT NULL CHECK(change IN (-1,1)),CHECK(range_from>=0 AND range_to>range_from),
          PRIMARY KEY(tenant_id,subject_id,revision,ordinal),
          FOREIGN KEY(tenant_id,subject_id,revision) REFERENCES cp6_stock_posting_v1.action_results DEFERRABLE INITIALLY DEFERRED
        );
        CREATE INDEX stock_current_controls ON cp6_stock_posting_v1.control_ranges(tenant_id,root_id,range_from,range_to);
        CREATE TABLE cp6_stock_posting_v1.claim_spends(
          tenant_id uuid NOT NULL,terminal_owner text NOT NULL,terminal_id uuid NOT NULL,line_key text NOT NULL,
          claim_id uuid NOT NULL,binding_id uuid NOT NULL,state text NOT NULL CHECK(state IN ('RESERVED','ALLOCATED','PICKED')),
          root_id uuid NOT NULL,range_from numeric(21,8) NOT NULL,range_to numeric(21,8) NOT NULL,CHECK(range_from>=0 AND range_to>range_from),
          PRIMARY KEY(tenant_id,terminal_owner,terminal_id,line_key,claim_id,binding_id,root_id,range_from),
          FOREIGN KEY(tenant_id,terminal_owner,terminal_id) REFERENCES cp6_stock_posting_v1.executions(tenant_id,terminal_owner,terminal_id)
            DEFERRABLE INITIALLY DEFERRED
        );
        CREATE INDEX stock_spent_claim ON cp6_stock_posting_v1.claim_spends(tenant_id,root_id,range_from,range_to);
        CREATE TABLE cp6_stock_posting_v1.pool_writes(
          tenant_id uuid NOT NULL,pool_id uuid NOT NULL,row_version bytea NOT NULL,
          warehouse text COLLATE public.cp6_ci_as_provider_v1 NOT NULL,location text COLLATE public.cp6_ci_as_provider_v1 NOT NULL,
          product text COLLATE public.cp6_ci_as_provider_v1 NOT NULL,lot text COLLATE public.cp6_ci_as_provider_v1 NOT NULL,
          movement_id uuid NOT NULL,owner text NOT NULL CHECK(owner IN ('WMS-IN-01','WMS_DISPOSITION','WMS_CORRECTION','WMS-STOCK-01')),
          allocated_delta numeric(21,8) NOT NULL DEFAULT 0 CHECK(allocated_delta=0 OR owner='WMS-STOCK-01'),
          original_id uuid NOT NULL,dimension_digest text NOT NULL CHECK(dimension_digest ~ '^[0-9a-f]{64}$'),
          PRIMARY KEY(tenant_id,pool_id,row_version),UNIQUE(tenant_id,movement_id)
        );
        CREATE INDEX stock_governed_position ON cp6_stock_posting_v1.pool_writes(tenant_id,warehouse,location,product,lot);

        CREATE FUNCTION cp6_stock_posting_v1.check_pool_write() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $pool$
        DECLARE registered boolean; prior_qty numeric:=0; prior_allocated numeric:=0;
        BEGIN
          IF TG_OP='TRUNCATE' THEN
            IF EXISTS(SELECT FROM cp6_stock_posting_v1.pool_writes) THEN
              RAISE EXCEPTION USING ERRCODE='P0001',MESSAGE='STOCK_REGISTERED_POSTING_REQUIRED';
            END IF;
            RETURN NULL;
          END IF;
          IF TG_OP<>'INSERT' THEN
            SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.pool_writes p WHERE p.tenant_id=OLD."TenantId" AND p.pool_id=OLD."Id") INTO registered;
            IF registered AND (TG_OP='DELETE' OR
              (OLD."TenantId",OLD."Id",OLD."WarehouseCd",OLD."LocationCd",OLD."ProductCd",OLD."LotNo",OLD."UnitCd",OLD."OwnerType",OLD."OwnerCd",OLD."IsDeleted")
              IS DISTINCT FROM
              (NEW."TenantId",NEW."Id",NEW."WarehouseCd",NEW."LocationCd",NEW."ProductCd",NEW."LotNo",NEW."UnitCd",NEW."OwnerType",NEW."OwnerCd",NEW."IsDeleted")) THEN
              RAISE EXCEPTION USING ERRCODE='P0001',MESSAGE='STOCK_REGISTERED_POSTING_REQUIRED';
            END IF;
            IF TG_OP='DELETE' THEN RETURN NULL; END IF;
            prior_qty:=OLD."PhysicalQty"; prior_allocated:=OLD."AllocatedQty";
            IF (OLD."TenantId",OLD."Id",OLD."WarehouseCd",OLD."LocationCd",OLD."ProductCd",OLD."LotNo",OLD."PhysicalQty",OLD."AllocatedQty",OLD."AvailableQty",OLD."IsDeleted")
              IS NOT DISTINCT FROM (NEW."TenantId",NEW."Id",NEW."WarehouseCd",NEW."LocationCd",NEW."ProductCd",NEW."LotNo",NEW."PhysicalQty",NEW."AllocatedQty",NEW."AvailableQty",NEW."IsDeleted") THEN
              RETURN NULL;
            END IF;
          END IF;
          IF NOT EXISTS(SELECT FROM cp6_stock_posting_v1.pool_writes p WHERE p.tenant_id=NEW."TenantId" AND
             (p.pool_id=NEW."Id" OR (p.warehouse,p.location,p.product,p.lot)=(NEW."WarehouseCd",NEW."LocationCd",NEW."ProductCd",NEW."LotNo"))) THEN RETURN NULL; END IF;
          IF NEW."IsDeleted" OR NEW."PhysicalQty"<0 OR NEW."AllocatedQty"<0 OR NEW."AvailableQty"<0 OR
              NEW."AvailableQty"<>NEW."PhysicalQty"-NEW."AllocatedQty" OR NOT EXISTS(
            SELECT FROM cp6_stock_posting_v1.pool_writes p JOIN cp6_stock_return_v1.movement_sequences m
              ON (m.tenant_id,m.pool_id,m.movement_id)=(p.tenant_id,p.pool_id,p.movement_id)
            JOIN public."T_StockTransaction" t ON (t."TenantId",t."Id")=(p.tenant_id,p.movement_id)
            WHERE (p.tenant_id,p.pool_id,p.row_version)=(NEW."TenantId",NEW."Id",NEW."RowVersion")
              AND (t."WarehouseCd",t."LocationCd",t."ProductCd",t."LotNo")=(p.warehouse,p.location,p.product,p.lot)
              AND (p.warehouse,p.location,p.product,p.lot)=(NEW."WarehouseCd",NEW."LocationCd",NEW."ProductCd",NEW."LotNo")
              AND NEW."AllocatedQty"-prior_allocated=p.allocated_delta AND NOT t."IsDeleted" AND t."UnitCd" IS NOT DISTINCT FROM NEW."UnitCd"
              AND t."OwnerType" IS NOT DISTINCT FROM NEW."OwnerType" AND t."OwnerCd" IS NOT DISTINCT FROM NEW."OwnerCd"
              AND NEW."PhysicalQty"-prior_qty=CASE WHEN t."TxnType" IN ('RSV','UNRSV') THEN 0 WHEN t."TxnType"='OUT' THEN -t."Qty" ELSE t."Qty" END
              AND ((p.owner='WMS-IN-01' AND t."RelatedType"='INBOUND-RMA' AND t."TxnType"='IN' AND EXISTS(
                SELECT FROM cp6_stock_return_v1.root_receipts r JOIN cp6_stock_posting_v1.executions e
                  ON e.tenant_id=r.tenant_id AND e.terminal_owner='WMS-IN-01' AND e.terminal_id=r.plan_id
                  WHERE (r.tenant_id,r.plan_id,r.movement_id)=(p.tenant_id,p.original_id,p.movement_id)))
                OR (p.owner='WMS_DISPOSITION' AND t."RelatedType"='RMA-DISPOSITION' AND t."TxnType" IN ('MOVE','OUT','ADJ') AND EXISTS(
                  SELECT FROM cp6_return_disposition_v2.stock_movements d WHERE (d.tenant_id,d.work_id,d.movement_id)=(p.tenant_id,p.original_id,p.movement_id)))
                OR (p.owner='WMS-STOCK-01' AND t."RelatedType"='STOCK-POSTING' AND t."RelatedNo"=p.original_id::text AND EXISTS(
                  SELECT FROM cp6_stock_posting_v1.legs l JOIN cp6_stock_posting_v1.results r
                    ON (r.tenant_id,r.owner,r.terminal_id)=(l.tenant_id,l.terminal_owner,l.terminal_id)
                    WHERE (l.tenant_id,l.terminal_owner,l.terminal_id,l.movement_id)=(p.tenant_id,p.owner,p.original_id,p.movement_id)
                    AND l.delta=NEW."PhysicalQty"-prior_qty))
                OR (p.owner='WMS-STOCK-01' AND t."RelatedType"='STOCK-CLAIM' AND t."RelatedNo"=p.original_id::text
                    AND t."TxnType" IN ('RSV','UNRSV') AND NEW."PhysicalQty"=prior_qty
                    AND p.allocated_delta=CASE WHEN t."TxnType"='RSV' THEN t."Qty" ELSE -t."Qty" END AND EXISTS(
                      SELECT FROM cp6_stock_posting_v1.action_results a
                      WHERE (a.tenant_id,a.terminal_owner,a.terminal_id)=(p.tenant_id,p.owner,p.original_id)
                      AND convert_from(a.body,'UTF8')::jsonb->'movements' @> jsonb_build_array(p.movement_id::text)))
                OR (p.owner='WMS_CORRECTION' AND t."RelatedType"='RMA-CORRECTION' AND t."TxnType" IN ('MOVE','ADJ') AND EXISTS(
                  SELECT FROM cp6_return_correction_v1.stock_movements c WHERE (c.tenant_id,c.proposal_id,c.movement_id)=(p.tenant_id,p.original_id,p.movement_id))))
          ) THEN RAISE EXCEPTION USING ERRCODE='P0001',MESSAGE='STOCK_REGISTERED_POSTING_REQUIRED'; END IF;
          RETURN NULL;
        END $pool$;
        CREATE CONSTRAINT TRIGGER stock_posting_quantity AFTER INSERT OR UPDATE OR DELETE ON public."T_Stock"
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_stock_posting_v1.check_pool_write();
        CREATE TRIGGER stock_posting_truncate BEFORE TRUNCATE ON public."T_Stock"
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_stock_posting_v1.check_pool_write();
        -- 新账保存已经落定的原件。迁移保留旧计划、流水和库存行。
        DO $acl$
        DECLARE tab text; r record;
        BEGIN
          FOR r IN SELECT DISTINCT p.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            JOIN pg_roles p ON p.oid=a.grantee WHERE n.oid='cp6_stock_posting_v1'::regnamespace AND a.grantee<>n.nspowner LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_stock_posting_v1 FROM %I',r.rolname);
          END LOOP;
          REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_stock_posting_v1 FROM PUBLIC;
          FOR r IN SELECT DISTINCT p.rolname FROM pg_proc f CROSS JOIN LATERAL aclexplode(f.proacl) a
            JOIN pg_roles p ON p.oid=a.grantee WHERE f.pronamespace='cp6_stock_posting_v1'::regnamespace AND a.grantee<>f.proowner LOOP
            EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_stock_posting_v1 FROM %I',r.rolname);
          END LOOP;
          FOREACH tab IN ARRAY ARRAY['executions','aliases','source_uses','pool_writes','legs','root_legs','results','outbox','action_results','control_ranges','claim_spends','resolved_ranges','command_keys','root_identities'] LOOP
            EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_stock_posting_v1.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',tab);
            EXECUTE format('REVOKE ALL ON cp6_stock_posting_v1.%I FROM PUBLIC',tab);
            FOR r IN SELECT DISTINCT p.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles p ON p.oid=a.grantee WHERE c.relnamespace='cp6_stock_posting_v1'::regnamespace
              AND c.relname=tab AND a.grantee<>c.relowner LOOP
              EXECUTE format('REVOKE ALL ON cp6_stock_posting_v1.%I FROM %I',tab,r.rolname);
            END LOOP;
            -- 只有能直接访问对应业务原件的角色可以读取回执索引或写来源消费。
            FOR r IN SELECT p.rolname,a.privilege_type FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles p ON p.oid=a.grantee
              WHERE c.oid=CASE WHEN tab IN ('source_uses','pool_writes','legs','root_legs','control_ranges','claim_spends','resolved_ranges','root_identities') THEN 'cp6_stock_return_v1.root_receipts'::regclass
                ELSE 'cp6_stock_return_v1.operations'::regclass END AND a.privilege_type IN ('SELECT','INSERT')
                AND EXISTS(SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) u
                  WHERE u.privilege_type='USAGE' AND u.grantee IN (0,a.grantee)) LOOP
              EXECUTE format('GRANT USAGE ON SCHEMA cp6_stock_posting_v1 TO %I',r.rolname);
              EXECUTE format('GRANT %s ON cp6_stock_posting_v1.%I TO %I',r.privilege_type,tab,r.rolname);
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("库存来源消费与原结果索引须保留，只支持前滚。");
}
