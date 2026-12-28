using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Space;

[DbContext(typeof(SpaceContext)), Migration("20261225010000_SpacePublicationFreezeV1")]
public sealed class SpacePublicationFreezeV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_space_publication_v1;
        CREATE TABLE cp6_space_publication_v1.reservations(
            tenant_id uuid NOT NULL, model_id uuid NOT NULL, site_id uuid NOT NULL, version_id uuid NOT NULL,
            publication_id uuid NOT NULL, reservation_id uuid NOT NULL, actor_id uuid NOT NULL,
            publication_ref text GENERATED ALWAYS AS ('space:' || publication_id::text) STORED,
            publication_version bigint NOT NULL DEFAULT 1 CHECK(publication_version=1),
            content_revision bigint NOT NULL CHECK(content_revision>=0),
            preview_digest text NOT NULL CHECK(preview_digest ~ '^[0-9a-f]{64}$'),
            reserved_at timestamptz NOT NULL DEFAULT clock_timestamp(), abandoned_at timestamptz,
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,version_id), UNIQUE(tenant_id,publication_id),
            UNIQUE(tenant_id,publication_ref), UNIQUE(tenant_id,reservation_id));
        CREATE INDEX ON cp6_space_publication_v1.reservations(tenant_id,site_id,model_id);

        -- 预留永久占号。废弃事实随原版本的事务写入，版本物理清理也保留原号。
        CREATE FUNCTION cp6_space_publication_v1.abandon() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $abandon$
        BEGIN
          IF TG_OP='DELETE' OR NEW."Status"=9 OR NEW."IsDeleted" THEN
            UPDATE cp6_space_publication_v1.reservations SET abandoned_at=clock_timestamp()
              WHERE tenant_id=OLD."TenantId" AND version_id=OLD."Id" AND abandoned_at IS NULL;
          END IF;
          RETURN NULL;
        END $abandon$;
        CREATE TRIGGER publication_abandon AFTER UPDATE OF "Status","IsDeleted" OR DELETE
          ON public."Space_ModelVersion" FOR EACH ROW EXECUTE FUNCTION cp6_space_publication_v1.abandon();

        CREATE FUNCTION cp6_space_publication_v1.protect() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $protect$
        BEGIN
          IF TG_OP='UPDATE' AND pg_trigger_depth()>1 THEN
            IF OLD.abandoned_at IS NULL AND NEW.abandoned_at IS NOT NULL
                AND to_jsonb(OLD)-'abandoned_at'=to_jsonb(NEW)-'abandoned_at' THEN
              RETURN NEW;
            END IF;
          END IF;
          RAISE EXCEPTION 'SPACE_RESERVATION_PERMANENT' USING ERRCODE='23514';
        END $protect$;
        -- 生成列在行更新后才可比较。拒绝时连同触发更新的外层语句一起回滚。
        CREATE TRIGGER reservation_immutable AFTER UPDATE ON cp6_space_publication_v1.reservations
          FOR EACH ROW EXECUTE FUNCTION cp6_space_publication_v1.protect();
        CREATE TRIGGER reservation_permanent BEFORE DELETE OR TRUNCATE ON cp6_space_publication_v1.reservations
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_publication_v1.protect();

        -- 只跟随冻结业务原件的直接角色。清掉部署角色可能设置的默认授权，触发器函数不对外开放。
        DO $acl$
        DECLARE r record; recipient text;
        BEGIN
          FOR r IN
            SELECT a.grantee FROM pg_namespace n,LATERAL aclexplode(n.nspacl) a
              WHERE n.nspname='cp6_space_publication_v1' AND a.grantee<>n.nspowner
            UNION SELECT a.grantee FROM pg_class c,LATERAL aclexplode(c.relacl) a
              WHERE c.relnamespace='cp6_space_publication_v1'::regnamespace AND a.grantee<>c.relowner
            UNION SELECT a.grantee FROM pg_proc p,LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
              WHERE p.pronamespace='cp6_space_publication_v1'::regnamespace AND a.grantee<>p.proowner
          LOOP
            recipient:=CASE WHEN r.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(r.grantee)) END;
            EXECUTE 'REVOKE ALL ON SCHEMA cp6_space_publication_v1 FROM '||recipient;
            EXECUTE 'REVOKE ALL ON ALL TABLES IN SCHEMA cp6_space_publication_v1 FROM '||recipient;
            EXECUTE 'REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_space_publication_v1 FROM '||recipient;
          END LOOP;
          FOR r IN
            SELECT a.grantee,bool_or(a.privilege_type='INSERT') AS writable
              FROM pg_class c,LATERAL aclexplode(c.relacl) a
              WHERE c.oid='cp6_space_gate_v1.bindings'::regclass AND a.grantee NOT IN (0,c.relowner)
              AND EXISTS(SELECT FROM pg_namespace n,LATERAL aclexplode(n.nspacl) g
                WHERE n.oid=c.relnamespace AND g.grantee=a.grantee AND g.privilege_type='USAGE')
              GROUP BY a.grantee HAVING bool_or(a.privilege_type='SELECT')
          LOOP
            recipient:=quote_ident(pg_get_userbyid(r.grantee));
            EXECUTE 'GRANT USAGE ON SCHEMA cp6_space_publication_v1 TO '||recipient;
            EXECUTE 'GRANT SELECT ON cp6_space_publication_v1.reservations TO '||recipient;
            IF r.writable THEN
              EXECUTE 'GRANT INSERT(tenant_id,model_id,site_id,version_id,publication_id,reservation_id,actor_id,content_revision,preview_digest) ON cp6_space_publication_v1.reservations TO '||recipient;
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("发布预留与墓碑仅支持前滚。");
}
