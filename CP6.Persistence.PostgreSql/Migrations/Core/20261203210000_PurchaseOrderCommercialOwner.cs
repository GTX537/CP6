using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261203210000_PurchaseOrderCommercialOwner")]
public sealed class PurchaseOrderCommercialOwner : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_po_v1;
        REVOKE ALL ON SCHEMA cp6_po_v1 FROM PUBLIC;
        INSERT INTO public."Sys_MenuAction"("Id","TenantId","MenuId","ActionCode","ActionName","Sort","CreateDate")
          SELECT gen_random_uuid(),t."Id",m."MenuId",v.code,v.label,0,now()
          FROM public."Sys_Tenants" t CROSS JOIN public."Sys_Menus" m CROSS JOIN (VALUES
            ('query','查看采购订单'),('commercial.read','查看商业原件'),('source.read','查看采购来源'),
            ('create.prepare','准备采购订单'),('create.execute','按来源创建采购订单'),('approval.submit','提交订单审批'),
            ('release','发行订单'),('confirmation.record','登记供应商回应'),('confirmation.apply','确认分交期'),
            ('command.read','查询订单原命令'),('command.fence','封闭订单原命令'),('attachment.disclose','向指定收件人披露附件'),
            ('creation.revoke','按来源撤销未执行的采购组')
          ) v(code,label) WHERE m."MenuKey"='pur-po' AND NOT EXISTS(SELECT FROM public."Sys_MenuAction" a
            WHERE a."TenantId"=t."Id" AND a."MenuId"=m."MenuId" AND a."ActionCode"=v.code);
        CREATE TABLE cp6_po_v1.site_access (
            tenant_id uuid NOT NULL, subject uuid NOT NULL, legal text NOT NULL, site text NOT NULL,
            mode text NOT NULL CHECK(mode IN ('REAL','SIMULATED')), valid_until timestamptz NOT NULL,finance_context uuid,
            PRIMARY KEY(tenant_id,subject,site)
        );
        -- 业务登录只能读取受信提供者已登记的版本；普通命令不能自行制造批准、日历或供应商同意。
        CREATE TABLE cp6_po_v1.evidence (
            tenant_id uuid NOT NULL, legal text NOT NULL, site text NOT NULL, mode text NOT NULL CHECK(mode IN ('REAL','SIMULATED')),
            kind text NOT NULL, source_key text NOT NULL, version text NOT NULL, generation bigint NOT NULL CHECK(generation>0),
            body bytea NOT NULL, PRIMARY KEY(tenant_id,site,kind,source_key,version),
            UNIQUE(tenant_id,site,kind,source_key,generation)
        );
        CREATE TABLE cp6_po_v1.evidence_readers (
            tenant_id uuid NOT NULL, site text NOT NULL, kind text NOT NULL, source_key text NOT NULL,
            subject uuid NOT NULL, valid_until timestamptz NOT NULL, PRIMARY KEY(tenant_id,site,kind,source_key,subject)
        );
        CREATE TABLE cp6_po_v1.preparations (
            tenant_id uuid NOT NULL,id uuid NOT NULL,version_id uuid NOT NULL,generation bigint NOT NULL CHECK(generation>0),
            creator uuid NOT NULL,department uuid,site text NOT NULL,legal text NOT NULL,mode text NOT NULL,
            state text NOT NULL CHECK(state IN ('DRAFT','VALIDATED','CREATED')),body bytea NOT NULL,bundle_ref bytea,
            snapshot_hash text,creation_key uuid,po_id uuid,
            PRIMARY KEY(tenant_id,id,generation),UNIQUE(tenant_id,version_id),
            CHECK((state='DRAFT')=(bundle_ref IS NULL)), CHECK((state='DRAFT')=(snapshot_hash IS NULL)),
            CHECK((state='DRAFT')=(creation_key IS NULL)),CHECK((state='CREATED')=(po_id IS NOT NULL))
        );
        CREATE TABLE cp6_po_v1.orders (
            tenant_id uuid NOT NULL, id uuid NOT NULL, po_no text NOT NULL, creator uuid NOT NULL, department uuid,
            legal text NOT NULL, site text NOT NULL, mode text NOT NULL CHECK(mode IN ('REAL','SIMULATED')),
            source_kind text NOT NULL CHECK(source_kind IN ('RFQ','AUTHORIZED_PURCHASE')), creation_key uuid NOT NULL,
            manifest_hash text NOT NULL, initial_revision uuid NOT NULL, supplier text NOT NULL, currency text NOT NULL,
            created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,id), UNIQUE(tenant_id,po_no), UNIQUE(tenant_id,creation_key)
        );
        CREATE TABLE cp6_po_v1.group_stops (
            tenant_id uuid NOT NULL, group_id uuid NOT NULL, manifest_hash text NOT NULL, request_ref bytea NOT NULL,
            execution bytea NOT NULL, PRIMARY KEY(tenant_id,group_id)
        );
        CREATE TABLE cp6_po_v1.revisions (
            tenant_id uuid NOT NULL, po_id uuid NOT NULL, id uuid NOT NULL, business_revision bigint NOT NULL CHECK(business_revision>0),
            predecessor uuid, content bytea NOT NULL, digest bytea GENERATED ALWAYS AS (sha256(content)) STORED,
            PRIMARY KEY(tenant_id,po_id,id), UNIQUE(tenant_id,po_id,business_revision),
            FOREIGN KEY(tenant_id,po_id) REFERENCES cp6_po_v1.orders,
            FOREIGN KEY(tenant_id,po_id,predecessor) REFERENCES cp6_po_v1.revisions, CHECK((business_revision=1)=(predecessor IS NULL))
        );
        ALTER TABLE cp6_po_v1.orders ADD FOREIGN KEY(tenant_id,id,initial_revision)
            REFERENCES cp6_po_v1.revisions DEFERRABLE INITIALLY DEFERRED;
        CREATE TABLE cp6_po_v1.lines (
            tenant_id uuid NOT NULL, po_id uuid NOT NULL, revision_id uuid NOT NULL, id uuid NOT NULL, line_no integer NOT NULL CHECK(line_no>0),
            manifest_row uuid NOT NULL, item text NOT NULL, qty numeric(19,6) NOT NULL CHECK(qty>0), uom text NOT NULL,
            goods_amount numeric(19,4) NOT NULL, commercial_hash text NOT NULL, delivery_hash text NOT NULL,
            PRIMARY KEY(tenant_id,po_id,revision_id,id), UNIQUE(tenant_id,po_id,revision_id,line_no),
            UNIQUE(tenant_id,po_id,revision_id,manifest_row), FOREIGN KEY(tenant_id,po_id,revision_id) REFERENCES cp6_po_v1.revisions
        );
        CREATE TABLE cp6_po_v1.tiers (
            tenant_id uuid NOT NULL, po_id uuid NOT NULL, revision_id uuid NOT NULL, line_id uuid NOT NULL,
            ordinal integer NOT NULL, applied_qty numeric(19,6) NOT NULL, unit_price numeric(19,8) NOT NULL,
            PRIMARY KEY(tenant_id,po_id,revision_id,line_id,ordinal), FOREIGN KEY(tenant_id,po_id,revision_id,line_id) REFERENCES cp6_po_v1.lines
        );
        CREATE TABLE cp6_po_v1.rates (
            tenant_id uuid NOT NULL, po_id uuid NOT NULL, revision_id uuid NOT NULL, source_id uuid NOT NULL, version_ref bytea NOT NULL,
            rate numeric(28,12) NOT NULL CHECK(rate>0), command_id uuid NOT NULL,result_id uuid NOT NULL,use_ref bytea NOT NULL,
            UNIQUE(tenant_id,result_id),UNIQUE(tenant_id,command_id),PRIMARY KEY(tenant_id,po_id,revision_id,source_id),
            FOREIGN KEY(tenant_id,po_id,revision_id) REFERENCES cp6_po_v1.revisions
        );
        CREATE TABLE cp6_po_v1.schedules (
            tenant_id uuid NOT NULL, po_id uuid NOT NULL, revision_id uuid NOT NULL, line_id uuid NOT NULL, id uuid NOT NULL,
            quantity numeric(19,6) NOT NULL CHECK(quantity>0), uom text NOT NULL, delivery bytea NOT NULL,
            PRIMARY KEY(tenant_id,po_id,revision_id,id), FOREIGN KEY(tenant_id,po_id,revision_id,line_id) REFERENCES cp6_po_v1.lines
        );
        CREATE TABLE cp6_po_v1.portions (
            tenant_id uuid NOT NULL, po_id uuid NOT NULL, revision_id uuid NOT NULL, schedule_id uuid NOT NULL, effect_id uuid NOT NULL,
            grant_id uuid NOT NULL, claim_id uuid NOT NULL, grant_version bigint NOT NULL, qty numeric(19,6) NOT NULL CHECK(qty>0),
            uom text NOT NULL, PRIMARY KEY(tenant_id,effect_id), UNIQUE(tenant_id,grant_id,grant_version), UNIQUE(tenant_id,claim_id),
            FOREIGN KEY(tenant_id,po_id,revision_id,schedule_id) REFERENCES cp6_po_v1.schedules,
            FOREIGN KEY(tenant_id,claim_id) REFERENCES cp6_main_owner_v1.pr_claims
        );
        CREATE TABLE cp6_po_v1.events (
            tenant_id uuid NOT NULL, po_id uuid NOT NULL, revision_id uuid NOT NULL, id uuid NOT NULL, ordinal bigint NOT NULL,
            kind text NOT NULL, body bytea NOT NULL, recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,id), UNIQUE(tenant_id,po_id,ordinal),
            FOREIGN KEY(tenant_id,po_id,revision_id) REFERENCES cp6_po_v1.revisions
        );
        CREATE TABLE cp6_po_v1.outbox (
            tenant_id uuid NOT NULL, event_id uuid NOT NULL, topic text NOT NULL, body bytea NOT NULL, PRIMARY KEY(tenant_id,event_id,topic),
            FOREIGN KEY(tenant_id,event_id) REFERENCES cp6_po_v1.events
        );
        CREATE TABLE cp6_po_v1.tax_uses (
            tenant_id uuid NOT NULL,po_id uuid NOT NULL,revision_id uuid NOT NULL,receipt_id uuid NOT NULL,
            policy_ref bytea NOT NULL,subject bytea NOT NULL,receipt bytea NOT NULL,
            PRIMARY KEY(tenant_id,receipt_id), FOREIGN KEY(tenant_id,po_id,revision_id) REFERENCES cp6_po_v1.revisions
        );
        CREATE TABLE cp6_po_v1.tax_lines (
            tenant_id uuid NOT NULL,po_id uuid NOT NULL,revision_id uuid NOT NULL,manifest_row uuid NOT NULL,receipt_id uuid NOT NULL,
            tax_mode text NOT NULL,goods numeric(19,4) NOT NULL,rate numeric(28,12) NOT NULL,
            PRIMARY KEY(tenant_id,po_id,revision_id,manifest_row),FOREIGN KEY(tenant_id,receipt_id) REFERENCES cp6_po_v1.tax_uses,
            FOREIGN KEY(tenant_id,po_id,revision_id) REFERENCES cp6_po_v1.revisions
        );
        CREATE TABLE cp6_po_v1.commands (
            tenant_id uuid NOT NULL, key uuid NOT NULL, actor uuid NOT NULL, site text, group_id uuid, po_id uuid,
            journal_owner text NOT NULL, status integer NOT NULL, response bytea NOT NULL, valid_until timestamptz NOT NULL,
            original_key uuid, original_hash text, refs bytea NOT NULL,preparation_id uuid,read_scopes bytea NOT NULL,
            CHECK((original_key IS NULL)=(original_hash IS NULL)),
            UNIQUE(tenant_id,original_key),
            PRIMARY KEY(tenant_id,key), FOREIGN KEY(tenant_id,po_id) REFERENCES cp6_po_v1.orders,
            FOREIGN KEY(tenant_id,journal_owner,key) REFERENCES cp6_main_owner_v1.operations DEFERRABLE INITIALLY DEFERRED
        );
        CREATE FUNCTION cp6_po_v1.check_deadline() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $f$
          BEGIN
            IF NEW.valid_until <= clock_timestamp() THEN RAISE EXCEPTION 'PO_AUTHORITY_EXPIRED'; END IF;
            RETURN NULL;
          END $f$;
        -- 旧采番共用 PO 号，已受控的询价来源只能经最终门；缺少该来源登记时继续原写入。
        CREATE FUNCTION cp6_po_v1.guard_legacy_origin() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
        SET search_path=pg_catalog,pg_temp AS $f$
        BEGIN
          IF EXISTS(SELECT FROM cp6_rfq_v1.rfqs r WHERE r.tenant_id=NEW."TenantId"
                 AND r.number COLLATE public.cp6_ci_as_provider_v1=NEW."SourceRfqNo"::text) OR EXISTS(
                 SELECT FROM cp6_po_v1.orders p WHERE p.tenant_id=NEW."TenantId"
                   AND p.po_no COLLATE public.cp6_ci_as_provider_v1=NEW."PoNo"::text) THEN
            RAISE EXCEPTION USING ERRCODE='P0001', MESSAGE='PO_REGISTERED_SOURCE_REQUIRED';
          END IF;
          RETURN NEW;
        END $f$;
        CREATE TRIGGER po_legacy_origin BEFORE INSERT OR UPDATE OF "TenantId","PoNo","SourceRfqNo" ON public."Pur_PurchaseOrder"
            FOR EACH ROW EXECUTE FUNCTION cp6_po_v1.guard_legacy_origin();
        CREATE CONSTRAINT TRIGGER po_deadline AFTER INSERT ON cp6_po_v1.commands DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW EXECUTE FUNCTION cp6_po_v1.check_deadline();
        CREATE TRIGGER po_site_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_po_v1.site_access
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER po_evidence_fence BEFORE INSERT ON cp6_po_v1.evidence
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER po_reader_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_po_v1.evidence_readers
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        DO $$
        DECLARE rel text; entry record; role_entry record;
        BEGIN
          FOREACH rel IN ARRAY ARRAY['evidence','preparations','orders','group_stops','revisions','lines','tiers','rates','tax_uses','tax_lines','schedules','portions','events','outbox','commands'] LOOP
            EXECUTE format('CREATE TRIGGER po_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_po_v1.%I
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',rel);
          END LOOP;
          REVOKE ALL ON ALL TABLES IN SCHEMA cp6_po_v1 FROM PUBLIC;
          REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_po_v1 FROM PUBLIC;
          -- 清除安装角色全局默认授权复制到新对象上的任何直接权限。
          FOR entry IN SELECT DISTINCT p.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            JOIN pg_roles p ON p.oid=a.grantee WHERE n.oid='cp6_po_v1'::regnamespace AND a.grantee<>n.nspowner LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_po_v1 FROM %I',entry.rolname);
          END LOOP;
          FOR entry IN SELECT DISTINCT p.rolname,c.relname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            JOIN pg_roles p ON p.oid=a.grantee WHERE c.relnamespace='cp6_po_v1'::regnamespace AND a.grantee<>c.relowner LOOP
            EXECUTE format('REVOKE ALL ON cp6_po_v1.%I FROM %I',entry.relname,entry.rolname);
          END LOOP;
          FOR entry IN SELECT DISTINCT p.rolname FROM pg_proc f CROSS JOIN LATERAL aclexplode(f.proacl) a
            JOIN pg_roles p ON p.oid=a.grantee WHERE f.pronamespace='cp6_po_v1'::regnamespace AND a.grantee<>f.proowner LOOP
            EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_po_v1 FROM %I',entry.rolname);
          END LOOP;
          FOR role_entry IN WITH original AS (
            SELECT a.grantee,a.privilege_type,c.oid FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE a.grantee<>0 AND EXISTS(SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) u
                WHERE u.privilege_type='USAGE' AND u.grantee IN (0,a.grantee))
          )
          SELECT p.rolname,array_agg(o.oid) FILTER(WHERE privilege_type='SELECT') reads,
                 array_agg(o.oid) FILTER(WHERE privilege_type='INSERT') writes
            FROM original o JOIN pg_roles p ON p.oid=o.grantee GROUP BY p.rolname
          LOOP
            IF ARRAY['public."Pur_PurchaseOrder"'::regclass,'public."Pur_PurchaseOrderLine"'::regclass,
                   'cp6_main_owner_v1.operations'::regclass,'cp6_main_owner_v1.pr_claims'::regclass,
                   'cp6_rfq_v1.records'::regclass]::oid[] <@ role_entry.reads THEN
              EXECUTE format('GRANT USAGE ON SCHEMA cp6_po_v1 TO %I',role_entry.rolname);
              EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA cp6_po_v1 TO %I',role_entry.rolname);
              IF ARRAY['public."Pur_PurchaseOrder"'::regclass,'public."Pur_PurchaseOrderLine"'::regclass,
                     'cp6_main_owner_v1.operations'::regclass]::oid[] <@ role_entry.writes THEN
                EXECUTE format('GRANT INSERT ON cp6_po_v1.preparations,cp6_po_v1.orders,cp6_po_v1.group_stops,cp6_po_v1.revisions,cp6_po_v1.lines,cp6_po_v1.tiers,
                    cp6_po_v1.rates,cp6_po_v1.tax_uses,cp6_po_v1.tax_lines,cp6_po_v1.schedules,cp6_po_v1.portions,cp6_po_v1.events,cp6_po_v1.outbox,cp6_po_v1.commands
                    TO %I',role_entry.rolname);
              END IF;
            END IF;
          END LOOP;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("采购订单修订、来源份额及供应承诺须保留，只支持前滚。");
}
