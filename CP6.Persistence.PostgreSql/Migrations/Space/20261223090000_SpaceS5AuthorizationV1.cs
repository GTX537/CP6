using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Space;

[DbContext(typeof(SpaceContext)), Migration("20261223090000_SpaceS5AuthorizationV1")]
public sealed class SpaceS5AuthorizationV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_space_s5_v1;
        CREATE TABLE cp6_space_s5_v1.roots(
            tenant_id uuid NOT NULL, kind text NOT NULL, id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision > 0), PRIMARY KEY(tenant_id,kind,id));
        CREATE TABLE cp6_space_s5_v1.bindings(
            tenant_id uuid NOT NULL, binding_id uuid NOT NULL, actor_id uuid NOT NULL,
            organization_id uuid NOT NULL, membership_id uuid NOT NULL, site_id uuid NOT NULL,
            resource text NOT NULL CHECK (resource IN ('PublishedScene','Stock','Task')),
            purpose text NOT NULL CHECK (purpose IN ('Read','Export')),
            content_digest bytea NOT NULL CHECK (octet_length(content_digest)=32),
            valid_until timestamptz NOT NULL,
            original text NOT NULL, recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,binding_id), UNIQUE(tenant_id,content_digest),
            CHECK ((original::jsonb->>'validUntilUtc')::timestamptz IS NOT DISTINCT FROM valid_until),
            CHECK (original::jsonb->>'schema' = 'SPACE-S5-AUTHORIZATION/1'
                AND original::jsonb->'externalWriteAllowed' = 'false'::jsonb));
        CREATE INDEX ON cp6_space_s5_v1.bindings(tenant_id,valid_until,binding_id);
        -- 引用与审计在同一事务追加。保留要求独立于授权有效期，禁止级联清理引用。
        CREATE TABLE cp6_space_s5_v1.binding_references(
            tenant_id uuid NOT NULL, binding_id uuid NOT NULL, reference_id uuid NOT NULL,
            PRIMARY KEY(tenant_id,binding_id,reference_id),
            FOREIGN KEY(tenant_id,binding_id) REFERENCES cp6_space_s5_v1.bindings ON DELETE RESTRICT);
        CREATE INDEX ON cp6_space_s5_v1.binding_references(tenant_id,reference_id);
        CREATE FUNCTION cp6_space_s5_v1.immutable() RETURNS trigger LANGUAGE plpgsql
        SET search_path=pg_catalog AS $body$
        BEGIN
            RAISE EXCEPTION 'SPACE_S5_IMMUTABLE' USING ERRCODE='23514';
        END $body$;
        CREATE TRIGGER s5_immutable BEFORE UPDATE OR TRUNCATE ON cp6_space_s5_v1.bindings
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_s5_v1.immutable();
        CREATE FUNCTION cp6_space_s5_v1.expired_only() RETURNS trigger LANGUAGE plpgsql
        SET search_path=pg_catalog AS $body$
        BEGIN
            IF OLD.valid_until>statement_timestamp() OR
               current_user<>(SELECT pg_get_userbyid(relowner) FROM pg_class WHERE oid=TG_RELID) THEN
                RAISE EXCEPTION 'SPACE_S5_IMMUTABLE' USING ERRCODE='23514';
            END IF;
            RETURN OLD;
        END $body$;
        CREATE TRIGGER s5_expired_only BEFORE DELETE ON cp6_space_s5_v1.bindings
            FOR EACH ROW EXECUTE FUNCTION cp6_space_s5_v1.expired_only();

        -- 仅表所有者按租户分批维护。跳过占用行，新到的保留引用由外键兜底。
        CREATE FUNCTION cp6_space_s5_v1.prune(t uuid,batch_size integer) RETURNS integer
        LANGUAGE plpgsql SECURITY INVOKER SET search_path=pg_catalog AS $body$
        DECLARE affected integer;
        BEGIN
            IF t IS NULL OR batch_size IS NULL OR batch_size NOT BETWEEN 1 AND 100 THEN
                RAISE EXCEPTION 'SPACE_S5_INVALID_BATCH' USING ERRCODE='22023';
            END IF;
            WITH expired AS (
                SELECT b.binding_id FROM cp6_space_s5_v1.bindings b
                WHERE b.tenant_id=t AND b.valid_until<=statement_timestamp()
                    AND NOT EXISTS (SELECT 1 FROM cp6_space_s5_v1.binding_references r
                        WHERE r.tenant_id=t AND r.binding_id=b.binding_id)
                ORDER BY b.valid_until,b.binding_id LIMIT batch_size FOR UPDATE SKIP LOCKED
            )
            DELETE FROM cp6_space_s5_v1.bindings b USING expired e
                WHERE b.tenant_id=t AND b.binding_id=e.binding_id;
            GET DIAGNOSTICS affected = ROW_COUNT;
            RETURN affected;
        END $body$;

        -- 所有原写者和普通 SQL 都推进相应根。保留已删除对象的根，避免删后重建复用旧版本。
        CREATE FUNCTION cp6_space_s5_v1.advance() RETURNS trigger LANGUAGE plpgsql
        SECURITY DEFINER SET search_path=pg_catalog AS $body$
        BEGIN
            INSERT INTO cp6_space_s5_v1.roots(tenant_id,kind,id,revision)
            SELECT DISTINCT (r->>'TenantId')::uuid, v.kind, (r->>v.key)::uuid, 1
            FROM (VALUES (to_jsonb(OLD)),(to_jsonb(NEW))) AS rows(r)
            CROSS JOIN (VALUES (TG_ARGV[0],TG_ARGV[1]),(TG_ARGV[2],TG_ARGV[3])) AS v(kind,key)
            WHERE r IS NOT NULL AND v.kind IS NOT NULL ORDER BY 1,2,3
            ON CONFLICT (tenant_id,kind,id) DO UPDATE SET revision=cp6_space_s5_v1.roots.revision+1;
            RETURN NULL;
        END $body$;
        DO $install$
        DECLARE entry record;
        BEGIN
            FOR entry IN SELECT * FROM (VALUES
                ('ExternalOrganization','organization','Id'), ('ExternalMembership','organization','OrganizationId'),
                ('ExternalGrant','organization','OrganizationId'), ('ExternalGrantFloor','grant','GrantId'),
                ('ExternalGrantZone','grant','GrantId'), ('ExternalGrantOwner','grant','GrantId'),
                ('ExternalGrantObject','grant','GrantId'), ('FieldPolicy','policy','Id'),
                ('FieldPolicyField','policy','PolicyId')) AS names(suffix,kind,key)
            LOOP
                EXECUTE format('CREATE TRIGGER space_s5_advance AFTER INSERT OR UPDATE OR DELETE ON public.%I
                    FOR EACH ROW EXECUTE FUNCTION cp6_space_s5_v1.advance(%L,%L%s)',
                    'Space_'||entry.suffix,entry.kind,entry.key,
                    CASE WHEN entry.suffix='ExternalGrant' THEN ',''grant'',''Id''' ELSE '' END);
                EXECUTE format('CREATE TRIGGER space_s5_no_truncate BEFORE TRUNCATE ON public.%I
                    FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_s5_v1.immutable()', 'Space_'||entry.suffix);
            END LOOP;
        END $install$;
        INSERT INTO cp6_space_s5_v1.roots
            SELECT "TenantId",'organization',"Id",1 FROM public."Space_ExternalOrganization"
            UNION ALL SELECT "TenantId",'grant',"Id",1 FROM public."Space_ExternalGrant"
            UNION ALL SELECT "TenantId",'policy',"Id",1 FROM public."Space_FieldPolicy";

        -- 先锁组织全集，再定位其全部授权和共享策略。调用方在下一条语句重读事实。
        CREATE FUNCTION cp6_space_s5_v1.hold(t uuid,o uuid)
        RETURNS TABLE(kind text,id uuid,revision bigint) LANGUAGE plpgsql
        SECURITY DEFINER SET search_path=pg_catalog AS $body$
        BEGIN
            IF 9<>(SELECT count(*) FROM pg_trigger g JOIN pg_class c ON g.tgrelid=c.oid
                WHERE c.relnamespace='public'::regnamespace AND c.relname IN
                 ('Space_ExternalOrganization','Space_ExternalMembership','Space_ExternalGrant',
                  'Space_ExternalGrantFloor','Space_ExternalGrantZone','Space_ExternalGrantOwner',
                  'Space_ExternalGrantObject','Space_FieldPolicy','Space_FieldPolicyField')
                AND g.tgname='space_s5_advance' AND g.tgenabled IN ('O','A') AND g.tgtype=29
                AND g.tgfoid='cp6_space_s5_v1.advance()'::regprocedure AND g.tgqual IS NULL
                AND g.tgattr=''::int2vector) THEN RETURN; END IF;
            RETURN QUERY SELECT r.kind,r.id,r.revision FROM cp6_space_s5_v1.roots r
                WHERE r.tenant_id=t AND r.kind='organization' AND r.id=o FOR SHARE;
            IF NOT FOUND THEN RETURN; END IF;
            RETURN QUERY SELECT r.kind,r.id,r.revision FROM cp6_space_s5_v1.roots r
                WHERE r.tenant_id=t AND (r.kind,r.id) IN (
                    SELECT 'grant',g."Id" FROM public."Space_ExternalGrant" g
                        WHERE g."TenantId"=t AND g."OrganizationId"=o
                    UNION SELECT 'policy',g."FieldPolicyId" FROM public."Space_ExternalGrant" g
                        WHERE g."TenantId"=t AND g."OrganizationId"=o)
                ORDER BY r.kind,r.id FOR SHARE;
        END $body$;

        -- 只给已能直接读模型及版本的业务角色共享锁入口，不为锁定读取增加业务表写权。
        CREATE FUNCTION cp6_space_s5_v1.hold_published(t uuid,sites uuid[])
        RETURNS TABLE(site_id uuid,version_id uuid) LANGUAGE sql
        SECURITY DEFINER SET search_path=pg_catalog AS $body$
            SELECT m."SiteId",v."Id" FROM public."Space_Model" m
            JOIN public."Space_ModelVersion" v ON v."TenantId"=m."TenantId" AND v."ModelId"=m."Id"
                AND v."Id"=m."CurrentPublishedVersionId"
            WHERE m."TenantId"=t AND m."SiteId"=ANY(sites) AND v."Status"=4
            ORDER BY m."SiteId" FOR SHARE OF m,v
        $body$;

        DO $acl$
        DECLARE a record; role_name text;
        BEGIN
            FOR a IN
                SELECT p.grantee FROM pg_namespace n, LATERAL aclexplode(n.nspacl) p
                    WHERE n.nspname='cp6_space_s5_v1' AND p.grantee<>n.nspowner
                UNION SELECT p.grantee FROM pg_class c, LATERAL aclexplode(c.relacl) p
                    WHERE c.relnamespace='cp6_space_s5_v1'::regnamespace AND p.grantee<>c.relowner
                UNION SELECT p.grantee FROM pg_proc f, LATERAL aclexplode(f.proacl) p
                    WHERE f.pronamespace='cp6_space_s5_v1'::regnamespace AND p.grantee<>f.proowner
                UNION SELECT 0::oid
            LOOP
                role_name:=CASE WHEN a.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(a.grantee)) END;
                EXECUTE 'REVOKE ALL ON SCHEMA cp6_space_s5_v1 FROM '||role_name;
                EXECUTE 'REVOKE ALL ON ALL TABLES IN SCHEMA cp6_space_s5_v1 FROM '||role_name;
                EXECUTE 'REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_space_s5_v1 FROM '||role_name;
            END LOOP;
            -- 只认九张业务原表的同一直接读者，不展开成员继承。仅授权原写者可追加绑定。
            FOR a IN SELECT p.grantee, bool_or(c.relname='Space_ExternalGrant' AND p.privilege_type='INSERT') AS append
                FROM pg_class c, LATERAL aclexplode(c.relacl) p
                WHERE c.relnamespace='public'::regnamespace AND p.grantee NOT IN (0,c.relowner)
                  AND c.relname IN ('Space_ExternalOrganization','Space_ExternalMembership','Space_ExternalGrant',
                    'Space_ExternalGrantFloor','Space_ExternalGrantZone','Space_ExternalGrantOwner',
                    'Space_ExternalGrantObject','Space_FieldPolicy','Space_FieldPolicyField')
                GROUP BY p.grantee HAVING count(DISTINCT c.oid) FILTER(WHERE p.privilege_type='SELECT')=9
            LOOP
                role_name:=quote_ident(pg_get_userbyid(a.grantee));
                EXECUTE 'GRANT USAGE ON SCHEMA cp6_space_s5_v1 TO '||role_name;
                EXECUTE 'GRANT EXECUTE ON FUNCTION cp6_space_s5_v1.hold(uuid,uuid) TO '||role_name;
                EXECUTE 'GRANT SELECT ON cp6_space_s5_v1.bindings TO '||role_name;
                IF (SELECT count(DISTINCT c.oid) FROM pg_class c, LATERAL aclexplode(c.relacl) p
                    WHERE c.relnamespace='public'::regnamespace AND c.relname IN ('Space_Model','Space_ModelVersion')
                        AND p.grantee=a.grantee AND p.privilege_type='SELECT')=2 THEN
                    EXECUTE 'GRANT EXECUTE ON FUNCTION cp6_space_s5_v1.hold_published(uuid,uuid[]) TO '||role_name;
                END IF;
                IF a.append THEN
                    EXECUTE 'GRANT INSERT(tenant_id,binding_id,actor_id,organization_id,membership_id,site_id,resource,purpose,
                        original,content_digest,valid_until)
                        ON cp6_space_s5_v1.bindings TO '||role_name;
                    EXECUTE 'GRANT INSERT(tenant_id,binding_id,reference_id)
                        ON cp6_space_s5_v1.binding_references TO '||role_name;
                END IF;
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("门户授权原件仅支持前滚。");
}
