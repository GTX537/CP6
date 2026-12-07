using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261206230000_BudgetDraftV1")]
public sealed class BudgetDraftV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_fin_budget_v1;

        CREATE TABLE cp6_fin_budget_v1.roots (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL,
            calendar_id uuid NOT NULL, fiscal_year integer NOT NULL,
            name text NOT NULL CHECK (length(name) BETWEEN 1 AND 100),
            currency text NOT NULL CHECK (currency ~ '^[A-Z]{3}$'),
            last_version integer NOT NULL DEFAULT 0 CHECK (last_version >= 0),
            PRIMARY KEY (tenant_id,ledger_id,id),
            UNIQUE (tenant_id,ledger_id,calendar_id,fiscal_year),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers
        );
        CREATE TABLE cp6_fin_budget_v1.heads (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL,
            root_id uuid NOT NULL, version_no integer NOT NULL CHECK (version_no > 0),
            revision bigint NOT NULL CHECK (revision BETWEEN 1 AND 9007199254740991),
            PRIMARY KEY (tenant_id,ledger_id,id),
            UNIQUE (tenant_id,ledger_id,root_id,version_no),
            FOREIGN KEY (tenant_id,ledger_id,root_id) REFERENCES cp6_fin_budget_v1.roots
        );
        CREATE TABLE cp6_fin_budget_v1.revisions (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, version_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision BETWEEN 1 AND 9007199254740991), maker_id uuid NOT NULL,
            state text NOT NULL CHECK (state IN ('DRAFT','APPROVED','DISCARDED')),
            body jsonb NOT NULL CHECK (jsonb_typeof(body)='object'),
            PRIMARY KEY (tenant_id,ledger_id,version_id,revision),
            FOREIGN KEY (tenant_id,ledger_id,version_id) REFERENCES cp6_fin_budget_v1.heads
        );
        ALTER TABLE cp6_fin_budget_v1.heads ADD CONSTRAINT budget_current_revision
            FOREIGN KEY (tenant_id,ledger_id,id,revision) REFERENCES cp6_fin_budget_v1.revisions
            DEFERRABLE INITIALLY DEFERRED;
        CREATE TABLE cp6_fin_budget_v1.originals (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL,
            actor_id uuid NOT NULL, kind text NOT NULL CHECK (kind IN ('IMPORT','ACTUAL','MAPPING')),
            root_id uuid, version_id uuid,
            expires_at timestamptz, digest text NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
            body bytea NOT NULL CHECK (octet_length(body) BETWEEN 1 AND 16777216),
            PRIMARY KEY (tenant_id,ledger_id,id),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
            FOREIGN KEY (tenant_id,ledger_id,root_id) REFERENCES cp6_fin_budget_v1.roots,
            FOREIGN KEY (tenant_id,ledger_id,version_id) REFERENCES cp6_fin_budget_v1.heads,
            CHECK (
                (kind='ACTUAL' AND root_id IS NULL AND version_id IS NULL AND expires_at IS NULL) OR
                (kind='MAPPING' AND root_id IS NOT NULL AND version_id IS NULL AND expires_at IS NOT NULL) OR
                (kind='IMPORT' AND root_id IS NOT NULL AND version_id IS NOT NULL AND expires_at IS NOT NULL)
            )
        );

        CREATE TRIGGER budget_revisions_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
            ON cp6_fin_budget_v1.revisions FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
        CREATE TRIGGER budget_originals_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
            ON cp6_fin_budget_v1.originals FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();

        CREATE FUNCTION cp6_fin_budget_v1.runtime_tenant() RETURNS uuid
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,pg_temp
        AS $$ SELECT cp6_fin_ar_source_v1.runtime_tenant() $$;

        DO $acl$
        DECLARE target record; holder record;
        BEGIN
            REVOKE ALL ON SCHEMA cp6_fin_budget_v1 FROM PUBLIC;
            FOR holder IN
                SELECT DISTINCT r.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE n.oid='cp6_fin_budget_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_fin_budget_v1 FROM %I',holder.rolname);
            END LOOP;
            REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_budget_v1 FROM PUBLIC;
            FOR holder IN SELECT DISTINCT r.rolname FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE p.pronamespace='cp6_fin_budget_v1'::regnamespace AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_budget_v1 FROM %I',holder.rolname);
            END LOOP;
            FOR target IN SELECT * FROM (VALUES
                ('roots','public."Fin_Budget"',ARRAY['SELECT','INSERT','UPDATE'],false,'last_version'),
                ('heads','public."Fin_BudgetVersion"',ARRAY['SELECT','INSERT','UPDATE'],false,'revision'),
                ('revisions','public."Fin_BudgetLine"',ARRAY['SELECT','INSERT'],true,NULL),
                ('originals','cp6_main_owner_v1.operations',ARRAY['SELECT','INSERT'],true,NULL)
            ) AS targets(name,original,operations,requires_periods,mutable_column)
            LOOP
                EXECUTE format('REVOKE ALL ON cp6_fin_budget_v1.%I FROM PUBLIC',target.name);
                FOR holder IN SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.relnamespace='cp6_fin_budget_v1'::regnamespace AND c.relname=target.name AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_fin_budget_v1.%I FROM %I',target.name,holder.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE cp6_fin_budget_v1.%I ENABLE ROW LEVEL SECURITY',target.name);
                EXECUTE format('CREATE POLICY budget_tenant_scope ON cp6_fin_budget_v1.%I
                    USING (tenant_id=coalesce((SELECT cp6_fin_budget_v1.runtime_tenant()),tenant_id))',target.name);
                FOR holder IN SELECT r.rolname,a.privilege_type FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                    CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=target.original::regclass AND a.privilege_type=ANY(target.operations)
                    AND EXISTS (SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) usage
                        WHERE usage.privilege_type='USAGE' AND usage.grantee IN (0,a.grantee))
                    AND (NOT target.requires_periods OR EXISTS (
                        SELECT FROM pg_class p CROSS JOIN LATERAL aclexplode(p.relacl) pa
                        WHERE p.oid='public."Fin_BudgetLinePeriod"'::regclass
                            AND pa.grantee=a.grantee AND pa.privilege_type=a.privilege_type
                            AND EXISTS (SELECT FROM pg_namespace pn CROSS JOIN LATERAL
                                aclexplode(coalesce(pn.nspacl,acldefault('n',pn.nspowner))) pu
                                WHERE pn.oid=p.relnamespace AND pu.privilege_type='USAGE'
                                      AND pu.grantee IN (0,pa.grantee))
                    ))
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA cp6_fin_budget_v1 TO %I',holder.rolname);
                    EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_budget_v1.runtime_tenant() TO %I',holder.rolname);
                    IF holder.privilege_type='UPDATE' THEN
                        EXECUTE format('GRANT UPDATE (%I) ON cp6_fin_budget_v1.%I TO %I',target.mutable_column,target.name,holder.rolname);
                    ELSE
                        EXECUTE format('GRANT %s ON cp6_fin_budget_v1.%I TO %I',holder.privilege_type,target.name,holder.rolname);
                    END IF;
                END LOOP;
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("预算草稿、原始预览及修订只支持前向迁移。");
}
