using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261212015000_EstimateCalculationV2")]
public sealed class EstimateCalculationV2 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE cp6_estimate_price_v2.calculation_runs (
          tenant_id uuid NOT NULL,
          estimate_id uuid NOT NULL,
          run_id uuid NOT NULL,
          run_no bigint NOT NULL CHECK (run_no BETWEEN 1 AND 9007199254740991),
          draft_revision bigint NOT NULL CHECK (draft_revision BETWEEN 1 AND 9007199254740991),
          input_digest text COLLATE "C" NOT NULL CHECK (input_digest ~ '^[0-9a-f]{64}$'),
          formula_digest text COLLATE "C" NOT NULL CHECK (formula_digest ~ '^[0-9a-f]{64}$'),
          result_digest text COLLATE "C" NOT NULL CHECK (result_digest ~ '^[0-9a-f]{64}$'),
          body_digest text COLLATE "C" NOT NULL CHECK (body_digest ~ '^[0-9a-f]{64}$'),
          body bytea NOT NULL CHECK (octet_length(body)>0),
          PRIMARY KEY (tenant_id,estimate_id,run_id),
          UNIQUE (tenant_id,estimate_id,run_no),
          UNIQUE (tenant_id,estimate_id,draft_revision,input_digest,formula_digest),
          FOREIGN KEY (tenant_id,estimate_id,draft_revision)
            REFERENCES cp6_estimate_price_v2.estimate_drafts (tenant_id,estimate_id,revision));

        CREATE TRIGGER estimate_calc_run_immutable
          BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_estimate_price_v2.calculation_runs
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();

        REVOKE ALL ON TABLE cp6_estimate_price_v2.calculation_runs FROM PUBLIC;
        DO $acl$
        DECLARE role_rights record;
        BEGIN
          FOR role_rights IN
            SELECT DISTINCT r.rolname
            FROM pg_catalog.pg_class c
            CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
            JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE c.oid='cp6_estimate_price_v2.calculation_runs'::regclass AND a.grantee<>c.relowner
          LOOP
            EXECUTE pg_catalog.format('REVOKE ALL ON cp6_estimate_price_v2.calculation_runs FROM %I',role_rights.rolname);
          END LOOP;
          FOR role_rights IN
            WITH direct_rights AS (
              SELECT r.rolname,c.oid AS relation,a.privilege_type
              FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(c.relacl,pg_catalog.acldefault('r',c.relowner))) a
              JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
              WHERE c.oid IN ('cp6_estimate_price_v2.estimate_drafts'::regclass,'cp6_main_owner_v1.operations'::regclass)
                AND NOT r.rolsuper AND r.oid<>current_user::regrole AND r.rolname NOT LIKE 'pg\_%'
                AND EXISTS (SELECT FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) s
                  WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
            )
            SELECT rolname,
              count(DISTINCT relation) FILTER (WHERE privilege_type='SELECT')=2 AS reader,
              count(DISTINCT relation) FILTER (WHERE privilege_type='INSERT')=2 AS writer
              FROM direct_rights GROUP BY rolname
          LOOP
            IF role_rights.reader THEN
              EXECUTE pg_catalog.format('GRANT SELECT ON cp6_estimate_price_v2.calculation_runs TO %I',role_rights.rolname);
            END IF;
            IF role_rights.writer THEN
              EXECUTE pg_catalog.format('GRANT INSERT ON cp6_estimate_price_v2.calculation_runs TO %I',role_rights.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("计算运行原件只允许前滚。");
}
