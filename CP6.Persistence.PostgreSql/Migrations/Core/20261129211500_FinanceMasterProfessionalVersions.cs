using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261129211500_FinanceMasterProfessionalVersions")]
public sealed class FinanceMasterProfessionalVersions : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE cp6_fin_gl_v1.roots ADD COLUMN master_kind text NOT NULL DEFAULT 'GL_ACCOUNT'
          CHECK(master_kind IN ('GL_ACCOUNT','TAX_CODE','COST_CENTER')),
          ADD CHECK(master_kind <> 'TAX_CODE' OR length(code)<=20),
          DROP CONSTRAINT roots_tenant_id_ledger_id_code_key,
          ADD UNIQUE(tenant_id,ledger_id,master_kind,code);
        CREATE TRIGGER finance_root_kind_immutable BEFORE UPDATE OF master_kind ON cp6_fin_gl_v1.roots
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();

        ALTER TABLE cp6_fin_gl_v1.outbox DROP CONSTRAINT outbox_route_key_check,
          ADD CHECK(route_key IN ('finance.gl-account.refresh.v1','finance.tax-code.refresh.v1','finance.cost-center.refresh.v1'));

        -- 同一政策身份固定精确组合。撤销单独保留，不能覆写旧票所引用的政策。
        CREATE TABLE cp6_fin_gl_v1.tax_policies (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL,
          direction text NOT NULL CHECK(direction IN ('INPUT','OUTPUT')), recoverable boolean NOT NULL,
          rate_text text COLLATE "C" NOT NULL CHECK(rate_text ~ '^(0|[1-9][0-9]{0,2})\.[0-9]{6}$'),
          jurisdiction_key text NOT NULL, category_key text NOT NULL, allowed_uses text[] NOT NULL,
          valid_dates daterange NOT NULL CHECK(NOT isempty(valid_dates) AND NOT lower_inf(valid_dates)),
          enabled boolean NOT NULL, PRIMARY KEY(tenant_id,ledger_id,id),
          FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_gl_v1.books,
          CHECK(cardinality(allowed_uses)>0 AND array_position(allowed_uses,NULL) IS NULL AND
            ((direction='INPUT' AND allowed_uses <@ ARRAY['AP_INPUT','PURCHASE_QUOTE']) OR
             (direction='OUTPUT' AND NOT recoverable AND allowed_uses <@ ARRAY['AR_OUTPUT','SALES_QUOTE']))));
        CREATE TRIGGER tax_policy_identity BEFORE UPDATE OF tenant_id,ledger_id,id,direction,recoverable,rate_text,
          jurisdiction_key,category_key,allowed_uses,valid_dates ON cp6_fin_gl_v1.tax_policies
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER tax_policy_retention BEFORE DELETE OR TRUNCATE ON cp6_fin_gl_v1.tax_policies
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TABLE cp6_fin_gl_v1.center_sources (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL,owner_key text NOT NULL,source_id uuid NOT NULL,
          valid_dates daterange NOT NULL CHECK(NOT isempty(valid_dates) AND NOT lower_inf(valid_dates)),
          enabled boolean NOT NULL, PRIMARY KEY(tenant_id,ledger_id,owner_key,source_id),
          FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_gl_v1.books);
        CREATE TABLE cp6_fin_gl_v1.legacy_sources(
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,master_kind text NOT NULL CHECK(master_kind IN ('COST_CENTER','TAX_CODE')),
          legacy_id uuid NOT NULL,PRIMARY KEY(tenant_id,master_kind,legacy_id),
          FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_gl_v1.books);
        CREATE TRIGGER legacy_source_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_gl_v1.legacy_sources
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER legacy_source_fence BEFORE INSERT ON cp6_fin_gl_v1.legacy_sources
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE FUNCTION cp6_fin_gl_v1.professional_registered(t uuid,k text) RETURNS boolean
          LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog AS $reg$
            SELECT EXISTS(SELECT FROM cp6_fin_gl_v1.roots WHERE tenant_id=t AND master_kind=k)
                OR EXISTS(SELECT FROM cp6_fin_gl_v1.legacy_sources WHERE tenant_id=t AND master_kind=k)
                OR (k='TAX_CODE' AND EXISTS(SELECT FROM cp6_fin_gl_v1.tax_policies WHERE tenant_id=t))
                OR (k='COST_CENTER' AND EXISTS(SELECT FROM cp6_fin_gl_v1.center_sources WHERE tenant_id=t))
          $reg$;
        REVOKE ALL ON FUNCTION cp6_fin_gl_v1.professional_registered(uuid,text) FROM PUBLIC;
        -- 普通票行和维度写入在登记提交前后取同一把锁；业务写不推进 IAM 管理修订。
        CREATE FUNCTION cp6_fin_gl_v1.legacy_writer_fence() RETURNS trigger
          LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fence$
        BEGIN
          PERFORM 1 FROM cp6_platform_admin_guard_v1.root WHERE singleton FOR SHARE;
          IF NOT FOUND THEN RAISE EXCEPTION 'PLATFORM_ADMIN_GUARD_UNAVAILABLE' USING ERRCODE='P0001'; END IF;
          RETURN NULL;
        END $fence$;
        REVOKE ALL ON FUNCTION cp6_fin_gl_v1.legacy_writer_fence() FROM PUBLIC;
        CREATE FUNCTION cp6_fin_gl_v1.guard_professional_legacy() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $guard$
        DECLARE k text:=TG_ARGV[0]; old_tenant uuid; new_tenant uuid;
        BEGIN
          IF TG_OP IN ('UPDATE','DELETE') THEN old_tenant:=OLD."TenantId"; END IF;
          IF TG_OP IN ('UPDATE','INSERT') THEN new_tenant:=NEW."TenantId"; END IF;
          IF (TG_OP='TRUNCATE' AND (EXISTS(SELECT FROM cp6_fin_gl_v1.roots WHERE master_kind=k)
             OR EXISTS(SELECT FROM cp6_fin_gl_v1.legacy_sources WHERE master_kind=k)
             OR (k='TAX_CODE' AND EXISTS(SELECT FROM cp6_fin_gl_v1.tax_policies))
             OR (k='COST_CENTER' AND EXISTS(SELECT FROM cp6_fin_gl_v1.center_sources))))
             OR cp6_fin_gl_v1.professional_registered(old_tenant,k) OR cp6_fin_gl_v1.professional_registered(new_tenant,k)
          THEN RAISE EXCEPTION 'MASTER_VERSION_REQUIRED' USING ERRCODE='23514'; END IF;
          IF TG_OP='DELETE' THEN RETURN OLD; ELSIF TG_OP='TRUNCATE' THEN RETURN NULL; END IF;
          RETURN NEW;
        END $guard$;
        DO $legacy$
        DECLARE r record;
        BEGIN
          FOR r IN SELECT * FROM (VALUES ('Fin_TaxCode','TAX_CODE'),('Fin_CostCenter','COST_CENTER')) AS v(tab,kind) LOOP
            EXECUTE format('CREATE TRIGGER master_legacy_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON public.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change()',r.tab);
            EXECUTE format('CREATE TRIGGER master_legacy_guard BEFORE INSERT OR UPDATE OR DELETE ON public.%I
              FOR EACH ROW EXECUTE FUNCTION cp6_fin_gl_v1.guard_professional_legacy(%L)',r.tab,r.kind);
            EXECUTE format('CREATE TRIGGER master_legacy_truncate BEFORE TRUNCATE ON public.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_fin_gl_v1.guard_professional_legacy(%L)',r.tab,r.kind);
          END LOOP;
        END $legacy$;
        REVOKE ALL ON FUNCTION cp6_fin_gl_v1.guard_professional_legacy() FROM PUBLIC;
        -- 只登记中心也须封闭旧裸 ID。旧桶与旧票的未变维度继续保留原值。
        CREATE FUNCTION cp6_fin_gl_v1.require_legacy_center() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $center$
        BEGIN
          IF NEW."CostCenterId" IS NULL OR NEW."CostCenterId"='00000000-0000-0000-0000-000000000000' THEN RETURN NEW; END IF;
          IF TG_OP='UPDATE' AND (NEW."TenantId",NEW."CostCenterId") IS NOT DISTINCT FROM (OLD."TenantId",OLD."CostCenterId") THEN RETURN NEW; END IF;
          IF cp6_fin_gl_v1.professional_registered(NEW."TenantId",'COST_CENTER') THEN
            RAISE EXCEPTION 'COST_CENTER_VERSION_REQUIRED' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $center$;
        REVOKE ALL ON FUNCTION cp6_fin_gl_v1.require_legacy_center() FROM PUBLIC;
        DO $dimensions$ DECLARE tab text; BEGIN
          FOREACH tab IN ARRAY ARRAY['Fin_ApInvoiceLine','Fin_ArInvoiceLine','Fin_BudgetLine','Fin_DepreciationEntry'] LOOP
            IF tab IN ('Fin_BudgetLine','Fin_DepreciationEntry') THEN
              EXECUTE format('CREATE TRIGGER center_dimension_fence BEFORE INSERT OR UPDATE OF "TenantId","CostCenterId" ON public.%I
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_fin_gl_v1.legacy_writer_fence()',tab);
            END IF;
            EXECUTE format('CREATE TRIGGER center_dimension_guard BEFORE INSERT OR UPDATE OF "TenantId","CostCenterId" ON public.%I
              FOR EACH ROW EXECUTE FUNCTION cp6_fin_gl_v1.require_legacy_center()',tab);
          END LOOP;
        END $dimensions$;
        CREATE TABLE cp6_fin_gl_v1.invoice_tax_freezes (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,invoice_kind text NOT NULL CHECK(invoice_kind IN ('AP','AR')),
          invoice_id uuid NOT NULL,line_no integer NOT NULL CHECK(line_no>0),root_id uuid NOT NULL,version_id uuid NOT NULL,
          policy_id uuid NOT NULL,rate numeric(9,6) NOT NULL,recoverable boolean NOT NULL,business_date date NOT NULL,
          currency text NOT NULL,calculation_policy text NOT NULL, taxable_amount numeric(18,2) NOT NULL,actual_tax numeric(18,2) NOT NULL,
          PRIMARY KEY(tenant_id,invoice_kind,invoice_id,line_no),
          FOREIGN KEY(tenant_id,ledger_id,root_id,version_id) REFERENCES cp6_fin_gl_v1.versions,
          FOREIGN KEY(tenant_id,ledger_id,policy_id) REFERENCES cp6_fin_gl_v1.tax_policies);
        CREATE TRIGGER tax_freeze_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_gl_v1.invoice_tax_freezes
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        -- 延迟到发票及冻结原件均已落库才核对。同一身份门阻止登记或撤权穿过提交。
        CREATE FUNCTION cp6_fin_gl_v1.require_invoice_freeze() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $freeze$
        DECLARE f cp6_fin_gl_v1.invoice_tax_freezes%ROWTYPE; embedded boolean;
        BEGIN
          IF TG_OP IN ('DELETE','UPDATE') AND EXISTS(SELECT FROM cp6_fin_gl_v1.invoice_tax_freezes WHERE
              (tenant_id,invoice_kind,invoice_id,line_no)=(OLD."TenantId",TG_ARGV[0],OLD."InvoiceId",OLD."LineNo"))
          THEN RAISE EXCEPTION 'INVOICE_TAX_FROZEN' USING ERRCODE='23514'; END IF;
          IF TG_OP='DELETE' THEN RETURN OLD; END IF;
          IF NOT cp6_fin_gl_v1.professional_registered(NEW."TenantId",'TAX_CODE') THEN RETURN NEW; END IF;
          SELECT * INTO f FROM cp6_fin_gl_v1.invoice_tax_freezes WHERE
              (tenant_id,invoice_kind,invoice_id,line_no)=(NEW."TenantId",TG_ARGV[0],NEW."InvoiceId",NEW."LineNo");
          embedded := TG_ARGV[0]='AP' AND NOT f.recoverable;
          IF f.root_id IS NULL OR NEW."TaxCodeId" IS DISTINCT FROM f.root_id OR
             NEW."Amount"<>f.taxable_amount+(CASE WHEN embedded THEN f.actual_tax ELSE 0 END) OR
             NEW."TaxAmount"<>(CASE WHEN embedded THEN 0 ELSE f.actual_tax END)
          THEN RAISE EXCEPTION 'TAX_VERSION_REQUIRED' USING ERRCODE='23514'; END IF;
          RETURN NEW;
        END $freeze$;
        REVOKE ALL ON FUNCTION cp6_fin_gl_v1.require_invoice_freeze() FROM PUBLIC;
        DO $lines$ DECLARE r record; BEGIN
          FOR r IN SELECT * FROM (VALUES ('Fin_ApInvoiceLine','AP'),('Fin_ArInvoiceLine','AR')) AS v(tab,kind) LOOP
            EXECUTE format('CREATE TRIGGER invoice_tax_fence BEFORE INSERT OR DELETE OR UPDATE ON public.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_fin_gl_v1.legacy_writer_fence()',r.tab);
            EXECUTE format('CREATE CONSTRAINT TRIGGER invoice_tax_evidence AFTER INSERT OR DELETE OR UPDATE OF
              "TenantId","InvoiceId","LineNo","Amount","TaxAmount","TaxCodeId" ON public.%I DEFERRABLE INITIALLY DEFERRED
              FOR EACH ROW EXECUTE FUNCTION cp6_fin_gl_v1.require_invoice_freeze(%L)',r.tab,r.kind);
          END LOOP;
        END $lines$;
        CREATE TRIGGER tax_policy_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_fin_gl_v1.tax_policies
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER center_source_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_fin_gl_v1.center_sources
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER finance_ledger_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_fin_mfg_v1.ledgers
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER finance_member_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_fin_mfg_v1.members
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();

        REVOKE ALL ON cp6_fin_gl_v1.tax_policies, cp6_fin_gl_v1.center_sources, cp6_fin_gl_v1.legacy_sources, cp6_fin_gl_v1.invoice_tax_freezes FROM PUBLIC;
        DO $acl$
        DECLARE grant_row record;
        BEGIN
          -- 默认授权可能比既有逐对象权限宽。先收回新表的非属主默认权，再映射业务登录。
          FOR grant_row IN
            SELECT DISTINCT c.relname,r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles r ON r.oid=a.grantee WHERE c.relnamespace='cp6_fin_gl_v1'::regnamespace
              AND c.relname IN ('tax_policies','center_sources','legacy_sources','invoice_tax_freezes') AND c.relowner<>r.oid
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_fin_gl_v1.%I FROM %I',grant_row.relname,grant_row.rolname);
          END LOOP;
          -- 旧发票、预算与折旧登录只需判断本租户是否登记，不能由此获得专业表读取权。
          FOR grant_row IN
            SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles r ON r.oid=a.grantee WHERE c.relnamespace='public'::regnamespace
              AND c.relname IN ('Fin_ApInvoiceLine','Fin_ArInvoiceLine','Fin_TaxCode','Fin_CostCenter','Fin_DepreciationEntry','Fin_BudgetLine')
              AND a.grantee<>c.relowner AND a.privilege_type IN ('SELECT','INSERT')
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_fin_gl_v1 TO %I',grant_row.rolname);
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_gl_v1.professional_registered(uuid,text) TO %I',grant_row.rolname);
          END LOOP;
          FOR grant_row IN
            SELECT r.rolname,a.privilege_type,c.relname
            FROM pg_catalog.pg_class c CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
            JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE a.grantee<>c.relowner AND ((c.oid='cp6_fin_gl_v1.books'::regclass AND a.privilege_type='SELECT')
              OR (c.oid='cp6_fin_gl_v1.versions'::regclass AND a.privilege_type IN ('SELECT','INSERT')))
          LOOP
            IF grant_row.relname='books' THEN
              -- 与专业来源表的读取角色相同，仅补快照查询直接调用的函数。
              EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_resource_source_v1.payload(text,jsonb), cp6_engineering_routing_v1.ready() TO %I', grant_row.rolname);
              EXECUTE format('GRANT SELECT ON cp6_fin_gl_v1.tax_policies, cp6_fin_gl_v1.center_sources, cp6_fin_gl_v1.legacy_sources TO %I', grant_row.rolname);
            ELSE
              EXECUTE format('GRANT %s ON cp6_fin_gl_v1.invoice_tax_freezes TO %I',grant_row.privilege_type,grant_row.rolname);
            END IF;
          END LOOP;
        END $acl$;
        -- 继承当前所有资格种类，新增税务资格；成本中心沿用既有 center-review/release。
        DO $qualifications$
        DECLARE rel regclass; constraint_name text; condition text;
        BEGIN
          FOREACH rel IN ARRAY ARRAY['cp6_fin_mfg_v1.qualifications'::regclass,'cp6_fin_mfg_v1.qualification_decisions'::regclass] LOOP
            SELECT conname,pg_get_expr(conbin,conrelid) INTO STRICT constraint_name,condition FROM pg_constraint
              WHERE conrelid=rel AND conname IN ('qualifications_action_check','qualification_decisions_action_check');
            EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I, ADD CONSTRAINT %I CHECK ((%s) OR action IN (''tax-code-review'',''tax-code-release''))',
              rel,constraint_name,constraint_name,condition);
          END LOOP;
        END $qualifications$;

        INSERT INTO public."Sys_MenuAction"("Id","TenantId","MenuId","ActionCode","ActionName","Sort","CreateDate")
        SELECT gen_random_uuid(),t."Id",m."MenuId",k.prefix||a.code,k.name||a.name,100+a.sort,LOCALTIMESTAMP
        FROM public."Sys_Tenants" t JOIN public."Sys_Menus" m ON m."MenuKey"='fin-account'
        CROSS JOIN (VALUES('tax-','税码'),('center-','成本中心')) k(prefix,name)
        CROSS JOIN (VALUES('view','读取',1),('add','新建草稿',2),('edit','编辑草稿',3),('submit','送审与撤回',4),
          ('review','专业复核',5),('release','发布版本',6),('deactivate','暂停',7),('restore','恢复',8),
          ('retire','退休',9),('history','读取历史',10)) a(code,name,sort)
        ON CONFLICT DO NOTHING;
        INSERT INTO public."Sys_MenuAction"("Id","TenantId","MenuId","ActionCode","ActionName","Sort","CreateDate")
        SELECT gen_random_uuid(),t."Id",m."MenuId",'tax-history','读取发票冻结税额',110,LOCALTIMESTAMP
        FROM public."Sys_Tenants" t JOIN public."Sys_Menus" m ON m."MenuKey" IN ('fin-ap-invoice','fin-ar-invoice')
        ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("财务专业发布与税冻结原件仅允许前滚。");
}
