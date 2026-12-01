using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261130103000_SupplierBeneficiaryBank")]
public sealed class SupplierBeneficiaryBank : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE cp6_fin_gl_v1.roots DROP CONSTRAINT roots_master_kind_check,
          ADD CHECK(master_kind IN ('GL_ACCOUNT','TAX_CODE','COST_CENTER','SUPPLIER_BANK')),
          ADD CHECK(master_kind <> 'SUPPLIER_BANK' OR length(code)<=20);
        ALTER TABLE cp6_fin_gl_v1.outbox DROP CONSTRAINT outbox_route_key_check,
          ADD CHECK(route_key IN ('finance.gl-account.refresh.v1','finance.tax-code.refresh.v1',
            'finance.cost-center.refresh.v1','finance.supplier-bank.refresh.v1'));

        CREATE TABLE cp6_fin_gl_v1.bank_secrets (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,id uuid NOT NULL,root_id uuid NOT NULL,sealed_body bytea NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,id), UNIQUE(tenant_id,ledger_id,id,root_id),
          FOREIGN KEY(tenant_id,ledger_id,root_id) REFERENCES cp6_fin_gl_v1.roots DEFERRABLE INITIALLY DEFERRED,
          CHECK(octet_length(sealed_body)>32));
        CREATE TABLE cp6_fin_gl_v1.bank_formats (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL,country text NOT NULL CHECK(country~'^[A-Z]{2}$'),
          identifier_type text NOT NULL CHECK(identifier_type IN ('LOCAL','IBAN','BIC')),
          revision bigint NOT NULL CHECK(revision>0),enabled boolean NOT NULL,
          account_length integer NOT NULL CHECK(account_length BETWEEN 1 AND 128),
          alphabet text NOT NULL CHECK(length(alphabet) BETWEEN 1 AND 128),
          PRIMARY KEY(tenant_id,ledger_id,country,identifier_type),
          FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_gl_v1.books);
        CREATE TRIGGER bank_format_gate BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_fin_gl_v1.bank_formats
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE FUNCTION cp6_fin_gl_v1.bank_format_revision() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
          IF (NEW.tenant_id,NEW.ledger_id,NEW.country,NEW.identifier_type) IS DISTINCT FROM
             (OLD.tenant_id,OLD.ledger_id,OLD.country,OLD.identifier_type) OR NEW.revision<=OLD.revision THEN
            RAISE EXCEPTION '银行格式修订须保持主体且严格递增' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $$;
        REVOKE ALL ON FUNCTION cp6_fin_gl_v1.bank_format_revision() FROM PUBLIC;
        CREATE TRIGGER bank_format_revision BEFORE UPDATE ON cp6_fin_gl_v1.bank_formats
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_gl_v1.bank_format_revision();
        CREATE TABLE cp6_fin_gl_v1.bank_proofs (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,id uuid NOT NULL,root_id uuid NOT NULL,version_id uuid NOT NULL,
          subject_digest text NOT NULL CHECK(subject_digest~'^[0-9a-f]{64}$'),secret_id uuid NOT NULL,
          valid_dates daterange NOT NULL CHECK(NOT isempty(valid_dates) AND NOT lower_inf(valid_dates)),
          actor_id uuid NOT NULL,file_id uuid NOT NULL,file_revision bigint NOT NULL,file_digest text NOT NULL CHECK(file_digest~'^[0-9a-f]{64}$'),
          recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(tenant_id,ledger_id,id),
          FOREIGN KEY(tenant_id,ledger_id,root_id,version_id) REFERENCES cp6_fin_gl_v1.versions,
          FOREIGN KEY(tenant_id,ledger_id,secret_id,root_id) REFERENCES cp6_fin_gl_v1.bank_secrets(tenant_id,ledger_id,id,root_id),
          FOREIGN KEY(tenant_id,file_id,file_revision) REFERENCES cp6_file_content_v1.events(tenant_id,file_id,revision));
        CREATE INDEX bank_proof_subject ON cp6_fin_gl_v1.bank_proofs(tenant_id,ledger_id,root_id,subject_digest);
        CREATE TABLE cp6_fin_gl_v1.bank_revocations (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,id uuid NOT NULL,actor_id uuid NOT NULL,operation_id uuid NOT NULL,
          recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(tenant_id,ledger_id,id),
          FOREIGN KEY(tenant_id,ledger_id,id) REFERENCES cp6_fin_gl_v1.bank_proofs);
        CREATE TABLE cp6_fin_gl_v1.bank_disclosures (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,id uuid NOT NULL,root_id uuid NOT NULL,version_id uuid NOT NULL,
          actor_id uuid NOT NULL,purpose text NOT NULL CHECK(purpose='SUPPLIER_PAYMENT'),
          recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),PRIMARY KEY(tenant_id,ledger_id,id),
          FOREIGN KEY(tenant_id,ledger_id,root_id,version_id) REFERENCES cp6_fin_gl_v1.versions);

        -- FILE 的修订会更新 head，处置插入对内容行持有外键键共享锁。只冻结该原件直至使用事务结束。
        CREATE FUNCTION cp6_fin_gl_v1.lock_bank_file(t uuid,f uuid) RETURNS boolean
        LANGUAGE plpgsql SECURITY DEFINER STRICT SET search_path=pg_catalog AS $$
        BEGIN
          IF NOT has_table_privilege(session_user,'cp6_file_content_v1.contents','SELECT') OR
             NOT has_table_privilege(session_user,'cp6_file_content_v1.heads','SELECT') THEN RETURN false; END IF;
          PERFORM 1 FROM cp6_file_content_v1.contents c WHERE c.tenant_id=t AND c.file_id=f FOR UPDATE NOWAIT;
          IF NOT FOUND THEN RETURN false; END IF;
          PERFORM 1 FROM cp6_file_content_v1.heads h WHERE h.tenant_id=t AND h.file_id=f FOR SHARE NOWAIT;
          RETURN FOUND;
        END $$;
        REVOKE ALL ON FUNCTION cp6_fin_gl_v1.lock_bank_file(uuid,uuid) FROM PUBLIC;
        CREATE TABLE cp6_fin_gl_v1.bank_queries (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,actor_id uuid NOT NULL,id uuid NOT NULL,
          root_id uuid NOT NULL,version_id uuid NOT NULL,operation_id uuid NOT NULL,generation bigint NOT NULL CHECK(generation>0),
          scope_revision bigint NOT NULL,request text NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,id),UNIQUE(tenant_id,ledger_id,actor_id,operation_id),
          UNIQUE(tenant_id,ledger_id,actor_id,root_id,generation),
          FOREIGN KEY(tenant_id,ledger_id,root_id,version_id) REFERENCES cp6_fin_gl_v1.versions);
        CREATE TABLE cp6_fin_gl_v1.bank_query_events (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,id uuid NOT NULL,epoch bigint NOT NULL CHECK(epoch>0),
          kind text NOT NULL CHECK(kind IN ('CLAIM','CAPTURE','INSTALL')),claim uuid NOT NULL,
          outcome text NOT NULL CHECK(outcome IN ('UNKNOWN','OBSERVED_AS_OF','HISTORY_ONLY')),
          observed_at timestamptz NOT NULL DEFAULT clock_timestamp(),business_date date NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,id,epoch,kind),
          FOREIGN KEY(tenant_id,ledger_id,id) REFERENCES cp6_fin_gl_v1.bank_queries);
        DO $bank$ DECLARE tab text; r record; BEGIN
          FOREACH tab IN ARRAY ARRAY['bank_secrets','bank_proofs','bank_revocations','bank_disclosures','bank_formats','bank_queries','bank_query_events'] LOOP
            IF tab<>'bank_formats' THEN
              EXECUTE format('CREATE TRIGGER immutable_bank_original BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_gl_v1.%I
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',tab);
            END IF;
            EXECUTE format('REVOKE ALL ON cp6_fin_gl_v1.%I FROM PUBLIC',tab);
            FOR r IN SELECT DISTINCT rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles roles ON roles.oid=a.grantee WHERE c.relnamespace='cp6_fin_gl_v1'::regnamespace AND c.relname=tab AND a.grantee<>c.relowner
            LOOP EXECUTE format('REVOKE ALL ON cp6_fin_gl_v1.%I FROM %I',tab,r.rolname); END LOOP;
            FOR r IN SELECT DISTINCT rolname,a.privilege_type FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles roles ON roles.oid=a.grantee WHERE c.oid='cp6_fin_gl_v1.versions'::regclass AND a.grantee<>c.relowner
                AND ((a.privilege_type='SELECT' AND tab<>'bank_disclosures') OR (a.privilege_type='INSERT' AND tab<>'bank_formats'))
            LOOP EXECUTE format('GRANT %s ON cp6_fin_gl_v1.%I TO %I',r.privilege_type,tab,r.rolname); END LOOP;
          END LOOP;
          FOR r IN SELECT DISTINCT rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            JOIN pg_roles roles ON roles.oid=a.grantee WHERE c.oid='cp6_fin_gl_v1.books'::regclass
              AND a.grantee<>c.relowner AND a.privilege_type='SELECT'
          LOOP EXECUTE format('GRANT EXECUTE ON FUNCTION main_bp.lock_use_scope(uuid,text,boolean),
            main_bp.use_scope_held(uuid,text,boolean),main_bp.use_scope_key(uuid,text),cp6_fin_gl_v1.lock_bank_file(uuid,uuid) TO %I',r.rolname); END LOOP;
          -- 只有能够追加正式 BP 资料版本的角色才能绑定。来源只读者不继承绑定写权。
          REVOKE ALL ON cp6_bp_finance_ref_v1.links,cp6_bp_finance_ref_v1.guards FROM PUBLIC;
          FOR r IN SELECT roles.rolname FROM pg_roles roles
            WHERE NOT roles.rolsuper AND roles.rolname !~ '^pg_' AND
              has_column_privilege(roles.oid,'main_bp.heads','revision','UPDATE') AND NOT EXISTS (
                SELECT FROM unnest(ARRAY['tenant_id','legal_entity_key','bp_id','revision','row_version',
                  'content_hash','protected_body','recorded_at']) AS required(col)
                WHERE NOT has_column_privilege(roles.oid,'main_bp.profile_revisions',required.col,'INSERT'))
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_bp_finance_ref_v1 TO %I',r.rolname);
            EXECUTE format('GRANT SELECT (tenant_id,partner_id,bp_revision,field,ledger_id,owner,source_id,version,digest,purpose),
              INSERT (tenant_id,partner_id,bp_revision,field,ledger_id,owner,source_id,version,digest,purpose)
              ON cp6_bp_finance_ref_v1.links TO %I',r.rolname);
            EXECUTE format('GRANT INSERT (tenant_id,ledger_id,revision), SELECT (tenant_id,ledger_id,revision), UPDATE (revision)
              ON cp6_bp_finance_ref_v1.guards TO %I',r.rolname);
          END LOOP;
        END $bank$;
        DO $qualification$ DECLARE rel regclass; cname text; condition text; BEGIN
          FOREACH rel IN ARRAY ARRAY['cp6_fin_mfg_v1.qualifications'::regclass,'cp6_fin_mfg_v1.qualification_decisions'::regclass] LOOP
            SELECT conname,pg_get_expr(conbin,conrelid) INTO STRICT cname,condition FROM pg_constraint WHERE conrelid=rel
              AND conname IN ('qualifications_action_check','qualification_decisions_action_check');
            EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I, ADD CONSTRAINT %I CHECK ((%s) OR action IN
              (''supplier-bank-review'',''supplier-bank-release''))',rel,cname,cname,condition);
          END LOOP;
        END $qualification$;
        INSERT INTO public."Sys_MenuAction"("Id","TenantId","MenuId","ActionCode","ActionName","Sort","CreateDate")
        SELECT gen_random_uuid(),t."Id",m."MenuId",'bank-'||a.code,'供应商银行'||a.name,120+a.sort,LOCALTIMESTAMP
        FROM public."Sys_Tenants" t JOIN public."Sys_Menus" m ON m."MenuKey"='fin-account'
        CROSS JOIN (VALUES('view','读取',1),('add','建草稿',2),('edit','修订',3),('submit','送审与撤回',4),
          ('review','复核',5),('release','发布',6),('deactivate','暂停',7),('restore','恢复',8),('retire','退休',9),
          ('history','读取历史',10),('secret-write','替换秘密',11),('verify','独立核验',12),
          ('revoke-verification','撤销核验',13),('reveal','揭示账号',14),('export','遮罩导出',15)) a(code,name,sort)
        ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("供应商银行历史与披露原件仅允许前滚。");
}
