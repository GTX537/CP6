using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261204195000_EstimateSheetPriceV2")]
public sealed class EstimateSheetPriceV2 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_estimate_price_v2;
        CREATE TABLE cp6_estimate_price_v2.coverage_policies (
          tenant_id uuid NOT NULL, policy_id uuid NOT NULL, revision bigint NOT NULL CHECK (revision>0),
          price_id uuid NOT NULL, version_no bigint NOT NULL, material_id uuid NOT NULL,
          body bytea NOT NULL, body_digest text COLLATE "C" NOT NULL CHECK(body_digest ~ '^[0-9a-f]{64}$'),
          PRIMARY KEY(tenant_id,policy_id,revision),
          FOREIGN KEY(tenant_id,price_id,version_no) REFERENCES cp6_sheet_price_v1.versions);
        CREATE INDEX est_price_coverage_source ON cp6_estimate_price_v2.coverage_policies
          (tenant_id,price_id,version_no,material_id,policy_id,revision DESC);
        CREATE TABLE cp6_estimate_price_v2.policy_outbox (
          tenant_id uuid NOT NULL, event_id uuid NOT NULL, price_id uuid NOT NULL,
          policy_id uuid NOT NULL, policy_revision bigint NOT NULL,
          body bytea NOT NULL, body_digest text COLLATE "C" NOT NULL CHECK(body_digest ~ '^[0-9a-f]{64}$'),
          PRIMARY KEY(tenant_id,event_id), UNIQUE(tenant_id,policy_id,policy_revision),
          FOREIGN KEY(tenant_id,policy_id,policy_revision) REFERENCES cp6_estimate_price_v2.coverage_policies,
          FOREIGN KEY(tenant_id,price_id) REFERENCES cp6_sheet_price_v1.identities);

        CREATE TABLE cp6_estimate_price_v2.source_bindings (
          tenant_id uuid NOT NULL, command_key uuid NOT NULL, binding_id uuid NOT NULL, actor_id uuid NOT NULL,
          source_owner text COLLATE "C" NOT NULL, source_id uuid NOT NULL, source_version text COLLATE "C" NOT NULL,
          source_digest text COLLATE "C" NOT NULL CHECK(source_digest ~ '^[0-9a-f]{64}$'),
          initial_generation bigint NOT NULL CHECK(initial_generation>=0),
          PRIMARY KEY(tenant_id,command_key,binding_id,source_owner,source_id,source_version,source_digest));
        CREATE INDEX est_price_reverse_source ON cp6_estimate_price_v2.source_bindings
          (tenant_id,source_owner,source_id,source_version,source_digest);

        CREATE TABLE cp6_estimate_price_v2.notices (
          tenant_id uuid NOT NULL, event_id uuid NOT NULL, body_digest text COLLATE "C" NOT NULL CHECK(body_digest ~ '^[0-9a-f]{64}$'),
          source_owner text COLLATE "C" NOT NULL, source_id uuid NOT NULL, source_version text COLLATE "C" NOT NULL,
          source_digest text COLLATE "C" NOT NULL CHECK(source_digest ~ '^[0-9a-f]{64}$'),
          body bytea NOT NULL, recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(tenant_id,event_id));
        CREATE INDEX est_price_notice_source ON cp6_estimate_price_v2.notices
          (tenant_id,source_owner,source_id,source_version,source_digest);
        CREATE TABLE cp6_estimate_price_v2.notice_conflicts (
          tenant_id uuid NOT NULL, event_id uuid NOT NULL,
          body_digest text COLLATE "C" NOT NULL CHECK(body_digest ~ '^[0-9a-f]{64}$'),
          body bytea NOT NULL, recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(tenant_id,event_id,body_digest));

        -- 政策写入与价格发布、停用和最终采用遵守同一租户价格身份锁。
        CREATE FUNCTION cp6_estimate_price_v2.lock_coverage() RETURNS trigger
          LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $guard$
        DECLARE key_digest text; lock_key bigint;
        BEGIN
          SELECT i.key_digest INTO STRICT key_digest FROM cp6_sheet_price_v1.identities i
            WHERE i.tenant_id=NEW.tenant_id AND i.id=NEW.price_id AND i.import_div=2;
          FOREACH lock_key IN ARRAY ARRAY[
            pg_catalog.hashtextextended('cp6-sheet-price/v1/' || NEW.tenant_id::text || '/coverage-policy/' || NEW.policy_id::text,0),
            pg_catalog.hashtextextended('cp6-sheet-price/v1/' || NEW.tenant_id::text || '/identity/' || key_digest,0)]
          LOOP
            IF NOT EXISTS (SELECT FROM pg_catalog.pg_locks l WHERE l.pid=pg_catalog.pg_backend_pid()
              AND l.granted AND l.locktype='advisory' AND l.mode='ExclusiveLock' AND l.objsubid=1 AND
              l.database=(SELECT oid FROM pg_catalog.pg_database WHERE datname=pg_catalog.current_database()) AND
              l.classid::bigint=(lock_key >> 32 & 4294967295) AND l.objid::bigint=(lock_key & 4294967295)) THEN
              PERFORM pg_catalog.pg_advisory_xact_lock(lock_key);
            END IF;
          END LOOP;
          IF EXISTS (SELECT FROM cp6_estimate_price_v2.coverage_policies p WHERE p.tenant_id=NEW.tenant_id
            AND p.policy_id=NEW.policy_id AND (p.price_id,p.version_no,p.material_id) <>
              (NEW.price_id,NEW.version_no,NEW.material_id)) THEN
            RAISE EXCEPTION 'EST_PRICE_POLICY_IDENTITY_IMMUTABLE' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $guard$;
        REVOKE ALL ON FUNCTION cp6_estimate_price_v2.lock_coverage() FROM PUBLIC;
        CREATE TRIGGER est_price_coverage_fence BEFORE INSERT ON cp6_estimate_price_v2.coverage_policies
          FOR EACH ROW EXECUTE FUNCTION cp6_estimate_price_v2.lock_coverage();

        REVOKE ALL ON SCHEMA cp6_estimate_price_v2 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_estimate_price_v2 FROM PUBLIC;
        DO $catalog$
        DECLARE target record; object_name text;
        BEGIN
          FOREACH object_name IN ARRAY ARRAY['coverage_policies','policy_outbox','source_bindings','notices','notice_conflicts'] LOOP
            EXECUTE format('CREATE TRIGGER estimate_price_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_estimate_price_v2.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',object_name);
          END LOOP;
          FOR target IN SELECT rolname FROM pg_catalog.pg_roles
            WHERE oid<>current_user::regrole AND rolname NOT LIKE 'pg\_%'
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_estimate_price_v2 FROM %I',target.rolname);
            EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA cp6_estimate_price_v2 FROM %I',target.rolname);
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_estimate_price_v2.lock_coverage() FROM %I',target.rolname);
          END LOOP;

          FOR target IN
            WITH direct_rights AS (
              SELECT r.rolname,c.oid AS relation,a.privilege_type
              FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(c.relacl,pg_catalog.acldefault('r',c.relowner))) a
              JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
              WHERE c.oid IN ('cp6_sheet_price_v1.versions'::regclass,'cp6_sheet_price_v1.controls'::regclass,
                  'cp6_main_owner_v1.operations'::regclass,'public."T_EstimateCalc"'::regclass)
                AND NOT r.rolsuper AND r.oid<>current_user::regrole AND r.rolname NOT LIKE 'pg\_%'
                AND EXISTS (SELECT FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) s
                  WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
            )
            SELECT rolname,
              bool_or(relation='cp6_sheet_price_v1.controls'::regclass AND privilege_type='INSERT') AS policy_writer,
              bool_or(relation='cp6_main_owner_v1.operations'::regclass AND privilege_type='SELECT') AND
                bool_or(relation='public."T_EstimateCalc"'::regclass AND privilege_type='SELECT') AS reader,
              bool_or(relation='cp6_main_owner_v1.operations'::regclass AND privilege_type='INSERT') AND
                bool_or(relation='public."T_EstimateCalc"'::regclass AND privilege_type='INSERT') AS writer
            FROM direct_rights GROUP BY rolname
            HAVING bool_or(relation='cp6_sheet_price_v1.versions'::regclass AND privilege_type='SELECT')
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_estimate_price_v2 TO %I',target.rolname);
            EXECUTE format('GRANT SELECT ON cp6_estimate_price_v2.coverage_policies TO %I',target.rolname);
            IF target.policy_writer THEN
              EXECUTE format('GRANT INSERT ON cp6_estimate_price_v2.coverage_policies,cp6_estimate_price_v2.policy_outbox TO %I',target.rolname);
            END IF;
            IF target.reader THEN
              EXECUTE format('GRANT SELECT ON cp6_estimate_price_v2.source_bindings,cp6_estimate_price_v2.notices TO %I',target.rolname);
            END IF;
            IF target.reader AND target.writer THEN
              EXECUTE format('GRANT SELECT ON cp6_sheet_price_v1.outbox TO %I',target.rolname);
              EXECUTE format('GRANT SELECT ON cp6_estimate_price_v2.policy_outbox TO %I',target.rolname);
              EXECUTE format('GRANT INSERT ON cp6_estimate_price_v2.source_bindings,cp6_estimate_price_v2.notices,
                cp6_estimate_price_v2.notice_conflicts TO %I',target.rolname);
            END IF;
          END LOOP;
        END $catalog$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("估算价格覆盖原件及通知只允许前滚。");
}
