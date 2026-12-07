using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261207071000_CreditExposureDirectoryV1")]
public sealed class CreditExposureDirectoryV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_fin_credit_v1.exposure_directories (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, partner_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision > 0), as_of date NOT NULL,
            body bytea NOT NULL CHECK (octet_length(body) > 0 AND octet_length(body) <= 16777216),
            digest bytea NOT NULL CHECK (digest=sha256(body)),
            sales_proof bytea NOT NULL CHECK (octet_length(sales_proof) > 0),
            credit_proof bytea NOT NULL CHECK (octet_length(credit_proof) > 0),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id,ledger_id,partner_id,revision),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_credit_v1.scope_roots
        );

        -- 沿用原信用根的独占发布门，核对完整后继并以实际事务身份写入。
        CREATE FUNCTION cp6_fin_credit_v1.capture_exposure_directory() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $body$
        DECLARE current_revision bigint; current_day date;
        BEGIN
            PERFORM cp6_fin_credit_v1.hold(NEW.tenant_id,NEW.ledger_id,true);
            UPDATE cp6_fin_credit_v1.scope_roots SET write_epoch=write_epoch+1
              WHERE (tenant_id,ledger_id)=(NEW.tenant_id,NEW.ledger_id);
            SELECT revision,as_of INTO current_revision,current_day
            FROM cp6_fin_credit_v1.exposure_directories d
            WHERE (d.tenant_id,d.ledger_id,d.partner_id)=(NEW.tenant_id,NEW.ledger_id,NEW.partner_id)
            ORDER BY revision DESC LIMIT 1;
            IF NEW.revision<>coalesce(current_revision,0)+1 OR NEW.as_of<current_day THEN
                RAISE EXCEPTION 'CREDIT_EXPOSURE_DIRECTORY_PREDECESSOR_INVALID' USING ERRCODE='23514';
            END IF;
            NEW.recorded_xact := pg_current_xact_id();
            RETURN NEW;
        END $body$;
        CREATE TRIGGER credit_exposure_capture BEFORE INSERT ON cp6_fin_credit_v1.exposure_directories
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.capture_exposure_directory();
        CREATE TRIGGER credit_exposure_original BEFORE UPDATE OR DELETE OR TRUNCATE
            ON cp6_fin_credit_v1.exposure_directories
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();

        ALTER TABLE cp6_fin_credit_v1.exposure_directories ENABLE ROW LEVEL SECURITY;
        CREATE POLICY credit_exposure_tenant ON cp6_fin_credit_v1.exposure_directories
            USING (tenant_id=coalesce((SELECT cp6_fin_credit_v1.runtime_tenant()),tenant_id));
        REVOKE ALL ON cp6_fin_credit_v1.exposure_directories FROM PUBLIC;
        REVOKE ALL ON FUNCTION cp6_fin_credit_v1.capture_exposure_directory() FROM PUBLIC;
        DO $acl$
        DECLARE holder record;
        BEGIN
            FOR holder IN
                SELECT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE c.oid='cp6_fin_credit_v1.exposure_directories'::regclass AND r.oid<>c.relowner
            LOOP
                EXECUTE format('REVOKE ALL ON cp6_fin_credit_v1.exposure_directories FROM %I',holder.rolname);
            END LOOP;
            FOR holder IN
                SELECT r.rolname FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE p.oid='cp6_fin_credit_v1.capture_exposure_directory()'::regprocedure AND r.oid<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION cp6_fin_credit_v1.capture_exposure_directory() FROM %I',holder.rolname);
            END LOOP;
            FOR holder IN
                WITH originals(rel) AS (VALUES ('cp6_fin_credit_v1.authority_evidence'),
                    ('cp6_sales_order_source_v1.confirmed_scopes'),('cp6_fin_ar_source_v1.facts'),
                    ('cp6_main_owner_v1.operations'))
                SELECT r.rolname FROM originals o JOIN pg_class c ON c.oid=o.rel::regclass
                JOIN pg_namespace n ON n.oid=c.relnamespace CROSS JOIN LATERAL aclexplode(c.relacl) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE a.privilege_type='SELECT'
                    AND EXISTS (SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) s
                        WHERE s.privilege_type='USAGE' AND s.grantee IN (0,a.grantee))
                GROUP BY r.oid,r.rolname HAVING count(DISTINCT c.oid)=4
            LOOP
                EXECUTE format('GRANT SELECT ON cp6_fin_credit_v1.exposure_directories TO %I',holder.rolname);
            END LOOP;
        END $acl$;

        INSERT INTO public."Sys_MenuAction" ("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",action.code,action.label,0,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('credit-exposure-read','读取信用敞口'),('credit-evaluate','观察信用评估'),
            ('credit-result-read','读取原信用评估')) action(code,label)
        WHERE m."MenuKey"='fin-cost'
        ON CONFLICT ("TenantId","MenuId","ActionCode") DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("信用敞口目录只支持前向迁移。");
}
