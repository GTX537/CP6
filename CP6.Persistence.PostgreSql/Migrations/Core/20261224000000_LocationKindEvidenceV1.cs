using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261224000000_LocationKindEvidenceV1")]
public sealed class LocationKindEvidenceV1 : Migration
{
    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("库位类型版本和撤销原件只允许前滚。");

    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql("""
            CREATE SCHEMA cp6_location_kind_v1;
            CREATE TABLE cp6_location_kind_v1.versions(
              tenant_id uuid NOT NULL, environment_id uuid NOT NULL, sandbox_id uuid NOT NULL,
              location_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
              operation_id uuid NOT NULL, owner text COLLATE "C" NOT NULL DEFAULT 'Main.Wms.LocationKind.v1'
                CHECK(owner='Main.Wms.LocationKind.v1'),
              body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
              recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
              PRIMARY KEY(tenant_id,environment_id,sandbox_id,location_id,revision),
              UNIQUE(tenant_id,operation_id,location_id),
              FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations
                DEFERRABLE INITIALLY DEFERRED);
            CREATE TABLE cp6_location_kind_v1.heads(
              tenant_id uuid NOT NULL, environment_id uuid NOT NULL, sandbox_id uuid NOT NULL,
              location_id uuid NOT NULL, revision bigint NOT NULL,
              PRIMARY KEY(tenant_id,environment_id,sandbox_id,location_id),
              FOREIGN KEY(tenant_id,environment_id,sandbox_id,location_id,revision)
                REFERENCES cp6_location_kind_v1.versions);

            -- 普通读者无需表写权。固定对象、锁序和锁模式，无调用方提供的标识符或动态 SQL。
            CREATE FUNCTION cp6_location_kind_v1.lock_read() RETURNS void
            LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $lock$
            BEGIN
              LOCK TABLE cp6_location_kind_v1.heads,cp6_location_kind_v1.versions IN SHARE MODE;
            END $lock$;
            CREATE FUNCTION cp6_location_kind_v1.lock_write() RETURNS void
            LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $lock$
            BEGIN
              LOCK TABLE cp6_location_kind_v1.heads,cp6_location_kind_v1.versions IN SHARE ROW EXCLUSIVE MODE;
            END $lock$;

            CREATE FUNCTION cp6_location_kind_v1.advance() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $body$
            BEGIN
              IF TG_TABLE_NAME='heads' THEN
                IF pg_trigger_depth()<2 OR (TG_OP='UPDATE' AND (
                  (NEW.tenant_id,NEW.environment_id,NEW.sandbox_id,NEW.location_id) IS DISTINCT FROM
                  (OLD.tenant_id,OLD.environment_id,OLD.sandbox_id,OLD.location_id)
                  OR NEW.revision<>OLD.revision+1)) THEN
                  RAISE EXCEPTION 'LOCATION_KIND_HEAD_PROTECTED' USING ERRCODE='23514';
                END IF;
                RETURN NEW;
              END IF;
              IF NEW.recorded_xact<>pg_current_xact_id() THEN
                RAISE EXCEPTION 'LOCATION_KIND_WRITER_INVALID' USING ERRCODE='23514';
              END IF;
              IF NEW.revision=1 THEN
                INSERT INTO cp6_location_kind_v1.heads VALUES
                  (NEW.tenant_id,NEW.environment_id,NEW.sandbox_id,NEW.location_id,1);
              ELSE
                UPDATE cp6_location_kind_v1.heads SET revision=NEW.revision
                  WHERE tenant_id=NEW.tenant_id AND environment_id=NEW.environment_id AND sandbox_id=NEW.sandbox_id
                    AND location_id=NEW.location_id AND revision=NEW.revision-1;
                IF NOT FOUND THEN RAISE EXCEPTION 'LOCATION_KIND_PREDECESSOR_CHANGED' USING ERRCODE='23514'; END IF;
              END IF;
              RETURN NEW;
            END $body$;
            CREATE TRIGGER kind_advance AFTER INSERT ON cp6_location_kind_v1.versions
              FOR EACH ROW EXECUTE FUNCTION cp6_location_kind_v1.advance();
            CREATE TRIGGER kind_head_guard BEFORE INSERT OR UPDATE ON cp6_location_kind_v1.heads
              FOR EACH ROW EXECUTE FUNCTION cp6_location_kind_v1.advance();
            CREATE TRIGGER kind_head_permanent BEFORE DELETE OR TRUNCATE ON cp6_location_kind_v1.heads
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
            CREATE TRIGGER kind_versions_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_location_kind_v1.versions
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
            """);
        migration.Sql("""
            REVOKE ALL ON SCHEMA cp6_location_kind_v1 FROM PUBLIC;
            REVOKE ALL ON ALL TABLES IN SCHEMA cp6_location_kind_v1 FROM PUBLIC;
            REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_location_kind_v1 FROM PUBLIC;
            DO $acl$
            DECLARE r record; who name;
            BEGIN
              FOR who IN
                SELECT pg_get_userbyid(a.grantee) FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                  WHERE n.nspname='cp6_location_kind_v1' AND a.grantee NOT IN (0,n.nspowner)
                UNION SELECT pg_get_userbyid(a.grantee) FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                  WHERE c.relnamespace='cp6_location_kind_v1'::regnamespace AND a.grantee NOT IN (0,c.relowner)
                UNION SELECT pg_get_userbyid(a.grantee) FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                  WHERE p.pronamespace='cp6_location_kind_v1'::regnamespace AND a.grantee NOT IN (0,p.proowner)
              LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_location_kind_v1 FROM %I',who);
                EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA cp6_location_kind_v1 FROM %I',who);
                EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_location_kind_v1 FROM %I',who);
              END LOOP;
              -- 原文包含批准及操作信息，必须直接持有库位与原操作两份读权。
              FOR r IN
                SELECT a.grantee, bool_or(c.relname='operations' AND a.privilege_type='INSERT') AS writer
                FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.oid IN ('public."T_Location"'::regclass,'cp6_main_owner_v1.operations'::regclass)
                  AND a.grantee NOT IN (0,c.relowner)
                  AND (n.nspname='public' OR n.nspowner=a.grantee OR EXISTS(
                    SELECT FROM aclexplode(n.nspacl) u WHERE u.grantee=a.grantee AND u.privilege_type='USAGE'))
                GROUP BY a.grantee HAVING count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='SELECT')=2
              LOOP
                who:=pg_get_userbyid(r.grantee);
                EXECUTE format('GRANT USAGE ON SCHEMA cp6_location_kind_v1 TO %I',who);
                EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA cp6_location_kind_v1 TO %I',who);
                EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_location_kind_v1.lock_read() TO %I',who);
                IF r.writer THEN
                  EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_location_kind_v1.lock_write() TO %I',who);
                  EXECUTE format('GRANT INSERT ON cp6_location_kind_v1.versions TO %I',who);
                  EXECUTE format('GRANT INSERT,UPDATE ON cp6_location_kind_v1.heads TO %I',who);
                END IF;
              END LOOP;
            END $acl$;
            """);
    }
}
