using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261216020000_EstimateVersionV2")]
public sealed class EstimateVersionV2 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE cp6_estimate_price_v2.seal_plans (
          tenant_id uuid NOT NULL, estimate_id uuid NOT NULL, plan_id uuid NOT NULL, run_id uuid NOT NULL,
          actor_id uuid NOT NULL, digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
          body bytea NOT NULL CHECK (octet_length(body)>0),
          PRIMARY KEY(tenant_id,estimate_id,plan_id),
          FOREIGN KEY(tenant_id,estimate_id,run_id) REFERENCES cp6_estimate_price_v2.calculation_runs);

        CREATE TABLE cp6_estimate_price_v2.versions (
          tenant_id uuid NOT NULL, estimate_id uuid NOT NULL, version_no bigint NOT NULL CHECK (version_no BETWEEN 1 AND 9007199254740991),
          run_id uuid NOT NULL, business_digest text COLLATE "C" NOT NULL CHECK (business_digest ~ '^[0-9a-f]{64}$'),
          digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
          body bytea NOT NULL CHECK (octet_length(body)>0),
          PRIMARY KEY(tenant_id,estimate_id,version_no), UNIQUE(tenant_id,estimate_id,business_digest),
          FOREIGN KEY(tenant_id,estimate_id,run_id) REFERENCES cp6_estimate_price_v2.calculation_runs);

        CREATE TABLE cp6_estimate_price_v2.version_bindings (
          tenant_id uuid NOT NULL, estimate_id uuid NOT NULL, version_no bigint NOT NULL, binding_id uuid NOT NULL,
          PRIMARY KEY(tenant_id,estimate_id,version_no,binding_id),
          FOREIGN KEY(tenant_id,estimate_id,version_no) REFERENCES cp6_estimate_price_v2.versions);
        CREATE INDEX estimate_binding_versions ON cp6_estimate_price_v2.version_bindings(tenant_id,binding_id);

        CREATE TABLE cp6_estimate_price_v2.controls (
          tenant_id uuid NOT NULL, estimate_id uuid NOT NULL, version_no bigint NOT NULL, revision bigint NOT NULL,
          actor_id uuid NOT NULL, command_key uuid NOT NULL, body bytea NOT NULL CHECK(octet_length(body)>0),
          prior bigint GENERATED ALWAYS AS (CASE WHEN revision=2 THEN 1 END) STORED,
          CHECK(revision IN (1,2)), PRIMARY KEY(tenant_id,estimate_id,version_no,revision),
          FOREIGN KEY(tenant_id,estimate_id,version_no) REFERENCES cp6_estimate_price_v2.versions,
          FOREIGN KEY(tenant_id,estimate_id,version_no,prior) REFERENCES cp6_estimate_price_v2.controls);

        CREATE TABLE cp6_estimate_price_v2.version_outbox (
          tenant_id uuid NOT NULL, estimate_id uuid NOT NULL, version_no bigint NOT NULL, revision bigint NOT NULL,
          aggregate_kind text NOT NULL, aggregate_version bigint NOT NULL, event_id uuid NOT NULL,
          body bytea NOT NULL CHECK (octet_length(body)>0), digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
          CHECK ((aggregate_kind='VERSION' AND aggregate_version=version_no AND revision=1)
              OR (aggregate_kind='CONTROL' AND aggregate_version=revision AND revision=2)),
          PRIMARY KEY(tenant_id,event_id), UNIQUE(tenant_id,estimate_id,version_no,aggregate_kind,aggregate_version),
          FOREIGN KEY(tenant_id,estimate_id,version_no,revision) REFERENCES cp6_estimate_price_v2.controls);

        CREATE TABLE cp6_estimate_price_v2.usages (
          tenant_id uuid NOT NULL, reference_id uuid NOT NULL, estimate_id uuid NOT NULL, version_no bigint NOT NULL,
          control_revision bigint NOT NULL CHECK(control_revision=1), consumer_owner text COLLATE "C" NOT NULL,
          consumer_id text COLLATE "C" NOT NULL, consumer_version text COLLATE "C" NOT NULL, purpose text NOT NULL,
          use_key uuid NOT NULL, body bytea NOT NULL CHECK (octet_length(body)>0),
          CHECK ((consumer_owner='Main.Product' AND purpose='PRODUCT_REFERENCE')
              OR (consumer_owner='Main.QTN' AND purpose='QUOTE_BASIS')),
          PRIMARY KEY(tenant_id,reference_id), UNIQUE(tenant_id,consumer_owner,use_key),
          UNIQUE(tenant_id,consumer_owner,consumer_id,consumer_version,purpose,estimate_id,version_no),
          FOREIGN KEY(tenant_id,estimate_id,version_no,control_revision) REFERENCES cp6_estimate_price_v2.controls);

        CREATE TABLE cp6_estimate_price_v2.usage_corrections (
          tenant_id uuid NOT NULL, reference_id uuid NOT NULL, correction_key uuid NOT NULL,
          consumer_owner text COLLATE "C" NOT NULL, body bytea NOT NULL CHECK (octet_length(body)>0),
          PRIMARY KEY(tenant_id,reference_id), UNIQUE(tenant_id,consumer_owner,correction_key),
          FOREIGN KEY(tenant_id,reference_id) REFERENCES cp6_estimate_price_v2.usages);

        CREATE TABLE cp6_estimate_price_v2.product_references (
          tenant_id uuid NOT NULL, product_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision BETWEEN 1 AND 9007199254740991),
          previous bigint GENERATED ALWAYS AS (CASE WHEN revision>1 THEN revision-1 END) STORED,
          command_key uuid NOT NULL, reference_id uuid, corrected_id uuid, body bytea NOT NULL CHECK(octet_length(body)>0),
          CHECK(reference_id IS NOT NULL OR corrected_id IS NOT NULL),
          PRIMARY KEY(tenant_id,product_id,revision), UNIQUE(tenant_id,command_key), UNIQUE(tenant_id,reference_id),
          FOREIGN KEY(tenant_id,product_id,previous) REFERENCES cp6_estimate_price_v2.product_references,
          FOREIGN KEY(tenant_id,reference_id) REFERENCES cp6_estimate_price_v2.usages,
          FOREIGN KEY(tenant_id,corrected_id) REFERENCES cp6_estimate_price_v2.usage_corrections);

        -- 只追加历史。先清除默认 ACL，再按同一直接角色的原件、命令与 schema 权限分别派生。
        DO $acl$
        DECLARE t text; grantee_role record;
        BEGIN
          FOREACH t IN ARRAY ARRAY['seal_plans','versions','controls','version_outbox','version_bindings',
                                  'usages','usage_corrections','product_references']
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_estimate_price_v2.%I FROM PUBLIC',t);
            FOR grantee_role IN
              SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.oid=format('cp6_estimate_price_v2.%I',t)::regclass AND a.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON cp6_estimate_price_v2.%I FROM %I',t,grantee_role.rolname);
            END LOOP;
            FOR grantee_role IN
              WITH direct AS (
                SELECT r.rolname,c.oid AS relation,a.privilege_type AS privilege
                FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE c.oid IN ('cp6_estimate_price_v2.calculation_runs'::regclass,'cp6_main_owner_v1.operations'::regclass,
                                'public."T_ProductMaster"'::regclass)
                  AND NOT r.rolsuper AND r.oid<>current_user::regrole AND r.rolname NOT LIKE 'pg\_%'
                  AND EXISTS (SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) s
                    WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
              )
              SELECT rolname,privilege FROM direct d
              WHERE privilege IN ('SELECT','INSERT') AND relation<>'public."T_ProductMaster"'::regclass
                AND (t NOT IN ('product_references','usages','usage_corrections') OR EXISTS (
                  SELECT FROM direct p WHERE p.rolname=d.rolname AND p.privilege='SELECT'
                    AND p.relation='public."T_ProductMaster"'::regclass))
              GROUP BY rolname,privilege HAVING count(DISTINCT relation)=2
            LOOP
              EXECUTE format('GRANT %s ON cp6_estimate_price_v2.%I TO %I',grantee_role.privilege,t,grantee_role.rolname);
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("估算版本与采用历史只允许前滚。");
}
