using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261204211500_EstimateSheetPriceDraftCoverageV2")]
public sealed class EstimateSheetPriceDraftCoverageV2 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE cp6_estimate_price_v2.estimate_drafts (
          tenant_id uuid NOT NULL, estimate_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
          creator uuid NOT NULL, department_id uuid, body bytea NOT NULL,
          PRIMARY KEY(tenant_id,estimate_id,revision));

        -- 估算新版本和最终采用共用一把事务锁，保护当前版本的决定点。
        CREATE FUNCTION cp6_estimate_price_v2.append_estimate_draft() RETURNS trigger
          LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
        DECLARE lock_key bigint; prior cp6_estimate_price_v2.estimate_drafts%ROWTYPE;
        BEGIN
          lock_key := pg_catalog.hashtextextended(
              'cp6-sheet-price/v1/' || NEW.tenant_id::text || '/estimate-draft/' || NEW.estimate_id::text,0);
          IF NOT EXISTS (SELECT FROM pg_catalog.pg_locks l WHERE l.pid=pg_catalog.pg_backend_pid()
            AND l.granted AND l.locktype='advisory' AND l.mode='ExclusiveLock' AND l.objsubid=1
            AND l.database=(SELECT oid FROM pg_catalog.pg_database WHERE datname=pg_catalog.current_database())
            AND l.classid::bigint=(lock_key >> 32 & 4294967295) AND l.objid::bigint=(lock_key & 4294967295)) THEN
            PERFORM pg_catalog.pg_advisory_xact_lock(lock_key);
          END IF;
          SELECT * INTO prior FROM cp6_estimate_price_v2.estimate_drafts
            WHERE tenant_id=NEW.tenant_id AND estimate_id=NEW.estimate_id ORDER BY revision DESC LIMIT 1;
          IF NEW.revision<>coalesce(prior.revision,0)+1 OR
            (prior.revision IS NOT NULL AND
              (NEW.creator<>prior.creator OR NEW.department_id IS DISTINCT FROM prior.department_id)) THEN
            RAISE EXCEPTION 'EST_PRICE_DRAFT_REVISION_INVALID' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $guard$;
        CREATE TRIGGER estimate_draft_append BEFORE INSERT ON cp6_estimate_price_v2.estimate_drafts
          FOR EACH ROW EXECUTE FUNCTION cp6_estimate_price_v2.append_estimate_draft();
        CREATE TRIGGER estimate_draft_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_estimate_price_v2.estimate_drafts
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
        REVOKE ALL ON TABLE cp6_estimate_price_v2.estimate_drafts FROM PUBLIC;
        REVOKE ALL ON FUNCTION cp6_estimate_price_v2.append_estimate_draft() FROM PUBLIC;

        DO $catalog$
        DECLARE target record;
        BEGIN
          FOR target IN SELECT rolname FROM pg_catalog.pg_roles
            WHERE oid<>current_user::regrole AND rolname NOT LIKE 'pg\_%'
          LOOP
            EXECUTE format('REVOKE ALL ON TABLE cp6_estimate_price_v2.estimate_drafts FROM %I',target.rolname);
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_estimate_price_v2.append_estimate_draft() FROM %I',target.rolname);
          END LOOP;
          FOR target IN
            SELECT r.rolname, bool_or(a.privilege_type='INSERT') AS can_insert
            FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(c.relacl,pg_catalog.acldefault('r',c.relowner))) a
            JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE c.oid='public."T_EstimateCalc"'::regclass
              AND NOT r.rolsuper AND r.oid<>current_user::regrole AND r.rolname NOT LIKE 'pg\_%'
              AND EXISTS (SELECT FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) s
                WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
            GROUP BY r.rolname HAVING bool_or(a.privilege_type='SELECT')
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_estimate_price_v2 TO %I',target.rolname);
            EXECUTE format('GRANT SELECT ON TABLE cp6_estimate_price_v2.estimate_drafts TO %I',target.rolname);
            IF target.can_insert THEN
              EXECUTE format('GRANT INSERT ON TABLE cp6_estimate_price_v2.estimate_drafts TO %I',target.rolname);
            END IF;
          END LOOP;
        END $catalog$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("估算草稿覆盖原件只允许前滚。");
}
