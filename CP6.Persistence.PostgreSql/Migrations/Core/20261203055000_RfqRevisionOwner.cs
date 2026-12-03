using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261203055000_RfqRevisionOwner")]
public sealed class RfqRevisionOwner : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_rfq_v1;
        INSERT INTO public."Sys_MenuAction"("Id","TenantId","MenuId","ActionCode","ActionName","Sort","CreateDate")
            SELECT gen_random_uuid(),t."Id",m."MenuId",v.code,v.label,0,now()
            FROM public."Sys_Tenants" t CROSS JOIN public."Sys_Menus" m
            CROSS JOIN (VALUES ('create','新建询价'),('revision.create','新建询价修订'),('draft.edit','编辑询价草稿'),('issue','发行询价修订'),('quote.edit','编辑供应商报价'),('quote.record','收录供应商报价'),('quote.withdraw','登记供应商撤回'),('compare','比较商业条件'),('decision.edit','编辑采购选择'),('approval.submit','提交审批依据'),('price.edit','维护供应价格来源'),('price.publish','发布供应价格'),('price.stop','停止供应价格'),('basis.prepare','准备采购依据'),('basis.freeze','冻结采购依据'),('basis.release','发布采购依据'),('conversion.submit','提交采购组'),('conversion.read','查看采购组结果'),('command.read','查询原命令'),('command.fence','封闭未提交的本地命令'),('query','查看询价修订')) v(code,label)
            WHERE m."MenuKey"='pur-rfq' AND NOT EXISTS(SELECT FROM public."Sys_MenuAction" a WHERE
                a."TenantId"=t."Id" AND a."MenuId"=m."MenuId" AND a."ActionCode"=v.code);
        REVOKE ALL ON SCHEMA cp6_rfq_v1 FROM PUBLIC;
        CREATE TABLE cp6_rfq_v1.site_access (
            tenant_id uuid NOT NULL, subject uuid NOT NULL, legal text NOT NULL, site text NOT NULL,
            evidence_mode text NOT NULL CHECK(evidence_mode IN ('REAL','SIMULATED')),
            valid_until timestamptz NOT NULL, finance_context uuid, PRIMARY KEY(tenant_id,subject,site)
        );
        -- 仅受信配置者提供版本化原件。业务登录没有登记、变更或追认权限。
        CREATE TABLE cp6_rfq_v1.source_versions (
            tenant_id uuid NOT NULL, legal text NOT NULL, site text NOT NULL, kind text NOT NULL,
            source_key text NOT NULL, version text NOT NULL, generation bigint NOT NULL CHECK(generation>0), body bytea NOT NULL,
            provider text NOT NULL CHECK(provider IN ('EVIDENCE','TERMS','ITEM','SUPPLIER','CURRENCY','PR_OBSERVATION','TAX','FX','SOURCE_RECEIPT','WITHDRAWAL','AMOUNT_POLICY','PO_ADAPTER','PRICE_SCOPE','TECHNICAL','DISCLOSURE')),
            evidence_mode text NOT NULL CHECK(evidence_mode IN ('REAL','SIMULATED')),
            PRIMARY KEY(tenant_id,legal,site,kind,source_key,version),
            UNIQUE(tenant_id,legal,site,kind,source_key,generation)
        );
        CREATE TABLE cp6_rfq_v1.source_readers (
            tenant_id uuid NOT NULL, legal text NOT NULL, site text NOT NULL, kind text NOT NULL,
            source_key text NOT NULL, subject uuid NOT NULL, valid_until timestamptz NOT NULL,
            PRIMARY KEY(tenant_id,legal,site,kind,source_key,subject)
        );
        CREATE TABLE cp6_rfq_v1.rfqs (
            tenant_id uuid NOT NULL, id uuid NOT NULL, number text NOT NULL, creator uuid NOT NULL,
            legal text NOT NULL, site text NOT NULL, department uuid, purpose text NOT NULL CHECK(purpose IN ('PROCUREMENT','MARKET')),
            PRIMARY KEY(tenant_id,id), UNIQUE(tenant_id,number)
        );
        CREATE TABLE cp6_rfq_v1.records (
            tenant_id uuid NOT NULL, id uuid NOT NULL, rfq_id uuid NOT NULL,
            kind text NOT NULL CHECK(kind IN ('RFQ_REVISION','QUOTE_VERSION','COMPARISON','SELECTION','BASIS','PRICE_DRAFT','GROUP_CLAIM','FX_REFERENCE')),
            family uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0), predecessor uuid,
            token bytea NOT NULL CHECK(octet_length(token)=8), creator uuid NOT NULL, raw_body bytea NOT NULL,
            content bytea NOT NULL, content_hash bytea GENERATED ALWAYS AS (sha256(content)) STORED,
            created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,id), UNIQUE(tenant_id,rfq_id,kind,family,revision),
            UNIQUE(tenant_id,rfq_id,kind,family,id), UNIQUE(tenant_id,rfq_id,id),
            FOREIGN KEY(tenant_id,rfq_id) REFERENCES cp6_rfq_v1.rfqs,
            FOREIGN KEY(tenant_id,rfq_id,kind,family,predecessor) REFERENCES cp6_rfq_v1.records(tenant_id,rfq_id,kind,family,id),
            CHECK((revision=1)=(predecessor IS NULL))
        );
        CREATE TABLE cp6_rfq_v1.links (
            tenant_id uuid NOT NULL, rfq_id uuid NOT NULL, record_id uuid NOT NULL, source_id uuid NOT NULL,
            PRIMARY KEY(tenant_id,record_id,source_id),
            FOREIGN KEY(tenant_id,rfq_id,record_id) REFERENCES cp6_rfq_v1.records(tenant_id,rfq_id,id),
            FOREIGN KEY(tenant_id,rfq_id,source_id) REFERENCES cp6_rfq_v1.records(tenant_id,rfq_id,id),
            CHECK(record_id<>source_id)
        );
        CREATE TABLE cp6_rfq_v1.states (
            tenant_id uuid NOT NULL, record_id uuid NOT NULL, state text NOT NULL, token bytea NOT NULL CHECK(octet_length(token)=8),
            position bigint NOT NULL, body bytea NOT NULL, recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(), PRIMARY KEY(tenant_id,record_id,state),
            UNIQUE(tenant_id,record_id,position),
            FOREIGN KEY(tenant_id,record_id) REFERENCES cp6_rfq_v1.records
        );
        CREATE TABLE cp6_rfq_v1.edits (
            tenant_id uuid NOT NULL, record_id uuid NOT NULL, position bigint NOT NULL, token bytea NOT NULL CHECK(octet_length(token)=8),
            raw_body bytea NOT NULL, content bytea NOT NULL, recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(), PRIMARY KEY(tenant_id,record_id,position),
            FOREIGN KEY(tenant_id,record_id) REFERENCES cp6_rfq_v1.records
        );
        CREATE TABLE cp6_rfq_v1.commands (
            tenant_id uuid NOT NULL, command_id uuid NOT NULL, actor uuid NOT NULL,
            legal text NOT NULL, site text NOT NULL, journal_owner text NOT NULL, record_id uuid,
            status integer NOT NULL, response bytea NOT NULL, sources bytea NOT NULL,
            PRIMARY KEY(tenant_id,command_id),
            FOREIGN KEY(tenant_id,record_id) REFERENCES cp6_rfq_v1.records,
            FOREIGN KEY(tenant_id,journal_owner,command_id) REFERENCES cp6_main_owner_v1.operations(tenant_id,owner,operation_id)
                DEFERRABLE INITIALLY DEFERRED
        );
        CREATE TABLE cp6_rfq_v1.local_fences (
            tenant_id uuid NOT NULL, original_id uuid NOT NULL, fence_id uuid NOT NULL, actor uuid NOT NULL,
            original_hash text NOT NULL, digest text NOT NULL, scope bytea NOT NULL, resource uuid, response bytea NOT NULL,
            PRIMARY KEY(tenant_id,original_id), UNIQUE(tenant_id,fence_id), CHECK(original_id<>fence_id),
            FOREIGN KEY(tenant_id,resource) REFERENCES cp6_rfq_v1.records
        );
        CREATE TABLE cp6_rfq_v1.tax_receipts (
            tenant_id uuid NOT NULL, selection_id uuid NOT NULL, receipt_id uuid NOT NULL, subject bytea NOT NULL, receipt bytea NOT NULL,
            PRIMARY KEY(tenant_id,selection_id,receipt_id), FOREIGN KEY(tenant_id,selection_id) REFERENCES cp6_rfq_v1.records
        );
        CREATE TABLE cp6_rfq_v1.quote_families (
            tenant_id uuid NOT NULL, rfq_id uuid NOT NULL, supplier_id uuid NOT NULL, external_kind text NOT NULL,
            external_owner text NOT NULL, external_id text NOT NULL, family uuid NOT NULL,
            PRIMARY KEY(tenant_id,rfq_id,supplier_id,external_kind,external_owner,external_id),
            UNIQUE(tenant_id,family), FOREIGN KEY(tenant_id,rfq_id) REFERENCES cp6_rfq_v1.rfqs
        );
        CREATE TABLE cp6_rfq_v1.group_bindings (
            tenant_id uuid NOT NULL, selection_id uuid NOT NULL, group_key uuid NOT NULL, identity_body bytea NOT NULL,
            token bytea NOT NULL CHECK(octet_length(token)=8),
            identity_hash bytea GENERATED ALWAYS AS (sha256(identity_body)) STORED, PRIMARY KEY(tenant_id,group_key),
            UNIQUE(tenant_id,selection_id,identity_hash), FOREIGN KEY(tenant_id,selection_id) REFERENCES cp6_rfq_v1.records
        );
        CREATE TABLE cp6_rfq_v1.group_grants (
            tenant_id uuid NOT NULL, pr_id uuid NOT NULL, grant_id uuid NOT NULL, grant_version bigint NOT NULL,
            group_key uuid NOT NULL, PRIMARY KEY(tenant_id,pr_id,grant_id,grant_version),
            FOREIGN KEY(tenant_id,group_key) REFERENCES cp6_rfq_v1.group_bindings
        );
        CREATE TABLE cp6_rfq_v1.basis_groups (
            tenant_id uuid NOT NULL, basis_id uuid NOT NULL, group_key uuid NOT NULL,
            PRIMARY KEY(tenant_id,basis_id,group_key), FOREIGN KEY(tenant_id,basis_id) REFERENCES cp6_rfq_v1.records,
            FOREIGN KEY(tenant_id,group_key) REFERENCES cp6_rfq_v1.group_bindings
        );
        CREATE TABLE cp6_rfq_v1.claim_bindings (
            tenant_id uuid NOT NULL, group_key uuid NOT NULL, claim_record uuid NOT NULL,
            PRIMARY KEY(tenant_id,group_key), FOREIGN KEY(tenant_id,group_key) REFERENCES cp6_rfq_v1.group_bindings,
            FOREIGN KEY(tenant_id,claim_record) REFERENCES cp6_rfq_v1.records
        );
        CREATE TABLE cp6_rfq_v1.po_requests (
            tenant_id uuid NOT NULL, group_key uuid NOT NULL, command_id uuid NOT NULL, payload bytea NOT NULL,
            payload_hash bytea GENERATED ALWAYS AS (sha256(payload)) STORED, PRIMARY KEY(tenant_id,group_key),
            UNIQUE(tenant_id,command_id), FOREIGN KEY(tenant_id,group_key) REFERENCES cp6_rfq_v1.claim_bindings,
            FOREIGN KEY(tenant_id,command_id) REFERENCES cp6_rfq_v1.commands DEFERRABLE INITIALLY DEFERRED
        );
        CREATE TABLE cp6_rfq_v1.scope_bindings (
            tenant_id uuid NOT NULL, legal text NOT NULL, site text NOT NULL, scope_atom text NOT NULL, epoch text NOT NULL,
            revision bigint NOT NULL CHECK(revision>0), selection_id uuid NOT NULL,
            PRIMARY KEY(tenant_id,legal,site,scope_atom,epoch,revision),
            FOREIGN KEY(tenant_id,selection_id) REFERENCES cp6_rfq_v1.records
        );
        CREATE TABLE cp6_rfq_v1.issue_bindings (
            tenant_id uuid NOT NULL, legal text NOT NULL, site text NOT NULL, scope_atom text NOT NULL, epoch text NOT NULL,
            revision bigint NOT NULL CHECK(revision>0), document uuid NOT NULL, line_id uuid NOT NULL, grants text[] NOT NULL,
            PRIMARY KEY(tenant_id,legal,site,scope_atom,epoch,revision),
            FOREIGN KEY(tenant_id,document) REFERENCES cp6_rfq_v1.records
        );
        CREATE FUNCTION cp6_rfq_v1.managed(tenant uuid, business_key text, from_pr boolean) RETURNS boolean
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
              SELECT CASE WHEN from_pr THEN EXISTS(SELECT FROM cp6_main_owner_v1.pr_heads WHERE tenant_id=tenant AND pr_no=business_key)
                ELSE EXISTS(SELECT FROM cp6_rfq_v1.rfqs WHERE tenant_id=tenant AND number=business_key) END
            $$;
        CREATE TRIGGER rfq_site_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_rfq_v1.site_access
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER rfq_source_fence BEFORE INSERT ON cp6_rfq_v1.source_versions
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER rfq_disclosure_fence BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_rfq_v1.source_readers
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        DO $$
        DECLARE n text; direct_role record; grant_entry record;
        BEGIN
          FOREACH n IN ARRAY ARRAY['source_versions','rfqs','records','states','edits','links','commands','local_fences','tax_receipts','quote_families','group_bindings','group_grants','basis_groups','claim_bindings','po_requests','scope_bindings','issue_bindings'] LOOP
            EXECUTE format('CREATE TRIGGER rfq_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_rfq_v1.%I
                            FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',n);
          END LOOP;
          REVOKE ALL ON ALL TABLES IN SCHEMA cp6_rfq_v1 FROM PUBLIC;
          REVOKE ALL ON FUNCTION cp6_rfq_v1.managed(uuid,text,boolean) FROM PUBLIC;
          -- 清理安装角色的默认授权已经复制到本次新建 schema 的直接 ACL。
          FOR grant_entry IN SELECT DISTINCT p.rolname FROM pg_namespace s CROSS JOIN LATERAL aclexplode(s.nspacl) x
                 JOIN pg_roles p ON p.oid=x.grantee WHERE s.oid='cp6_rfq_v1'::regnamespace AND x.grantee<>s.nspowner LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_rfq_v1 FROM %I',grant_entry.rolname);
          END LOOP;
          FOR grant_entry IN SELECT DISTINCT c.relname,p.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) x
                 JOIN pg_roles p ON p.oid=x.grantee WHERE c.relnamespace='cp6_rfq_v1'::regnamespace AND x.grantee<>c.relowner LOOP
            EXECUTE format('REVOKE ALL ON cp6_rfq_v1.%I FROM %I',grant_entry.relname,grant_entry.rolname);
          END LOOP;
          FOR grant_entry IN SELECT DISTINCT p.rolname FROM pg_proc f CROSS JOIN LATERAL aclexplode(f.proacl) x
                 JOIN pg_roles p ON p.oid=x.grantee WHERE f.oid='cp6_rfq_v1.managed(uuid,text,boolean)'::regprocedure AND x.grantee<>f.proowner LOOP
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_rfq_v1.managed(uuid,text,boolean) FROM %I',grant_entry.rolname);
          END LOOP;
          FOR direct_role IN WITH direct_acl AS (
            SELECT x.grantee,array_agg(c.oid) FILTER(WHERE x.privilege_type='SELECT') AS reads,
              array_agg(c.oid) FILTER(WHERE x.privilege_type='INSERT') AS writes
            FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) x WHERE x.grantee<>0 GROUP BY x.grantee
          ), namespace_usage AS (
            SELECT s.oid AS namespace_id,x.grantee FROM pg_namespace s
            CROSS JOIN LATERAL aclexplode(coalesce(s.nspacl,acldefault('n',s.nspowner))) x
            WHERE s.oid IN ('public'::regnamespace,'cp6_main_owner_v1'::regnamespace) AND x.privilege_type='USAGE'
          )
            SELECT role.rolname, a.reads, a.writes,
              EXISTS(SELECT FROM namespace_usage n WHERE n.namespace_id='cp6_main_owner_v1'::regnamespace
                AND n.grantee=role.oid) AS journal_usage
            FROM direct_acl a JOIN pg_roles role ON role.oid=a.grantee
            WHERE 'public."Pur_Rfq"'::regclass=ANY(a.reads) AND role.oid<>current_user::regrole
              AND EXISTS(SELECT FROM namespace_usage n WHERE n.namespace_id='public'::regnamespace AND n.grantee IN (0,role.oid))
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_rfq_v1 TO %I',direct_role.rolname);
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_rfq_v1.managed(uuid,text,boolean) TO %I',direct_role.rolname);
            EXECUTE format('GRANT SELECT ON cp6_rfq_v1.rfqs TO %I',direct_role.rolname);
            IF direct_role.journal_usage AND
               ARRAY['public."Pur_RfqLine"'::regclass,'public."Pur_RfqQuote"'::regclass,'public."Pur_RfqSupplier"'::regclass,
                     'cp6_main_owner_v1.operations'::regclass]::oid[] <@ direct_role.reads THEN
              -- 这些表包含跨原件快照、采购选择、当前授权或原命令事实，必须同时持有完整业务与命令原件。
              EXECUTE format('GRANT SELECT ON cp6_rfq_v1.site_access,cp6_rfq_v1.source_versions,cp6_rfq_v1.source_readers,
                cp6_rfq_v1.records,cp6_rfq_v1.states,cp6_rfq_v1.edits,cp6_rfq_v1.links,cp6_rfq_v1.commands,
                cp6_rfq_v1.local_fences,cp6_rfq_v1.tax_receipts,cp6_rfq_v1.quote_families,cp6_rfq_v1.group_bindings,cp6_rfq_v1.group_grants,
                cp6_rfq_v1.basis_groups,cp6_rfq_v1.claim_bindings,cp6_rfq_v1.po_requests,cp6_rfq_v1.scope_bindings,
                cp6_rfq_v1.issue_bindings TO %I',direct_role.rolname);
              IF ARRAY['public."Pur_Rfq"'::regclass,'public."Pur_RfqQuote"'::regclass,
                       'public."Pur_RfqLine"'::regclass,'public."Pur_RfqSupplier"'::regclass,
                       'cp6_main_owner_v1.operations'::regclass]::oid[] <@ direct_role.writes THEN
                EXECUTE format('GRANT INSERT ON cp6_rfq_v1.rfqs,cp6_rfq_v1.records,cp6_rfq_v1.states,cp6_rfq_v1.edits,cp6_rfq_v1.links,cp6_rfq_v1.commands,
                  cp6_rfq_v1.local_fences,cp6_rfq_v1.tax_receipts,cp6_rfq_v1.quote_families,cp6_rfq_v1.group_bindings,cp6_rfq_v1.group_grants,cp6_rfq_v1.basis_groups,cp6_rfq_v1.claim_bindings,cp6_rfq_v1.po_requests,cp6_rfq_v1.scope_bindings,cp6_rfq_v1.issue_bindings TO %I',direct_role.rolname);
              END IF;
            END IF;
          END LOOP;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("询价、报价、选定依据和命令原件须保留，只支持前滚。");
}
