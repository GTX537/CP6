using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Space;

[DbContext(typeof(SpaceContext)), Migration("20261226010000_SpacePublicationSealV1")]
public sealed class SpacePublicationSealV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 每个模型只有一条连续、不可覆盖的源前驱链。旧 current 指针不参与递增。
        CREATE TABLE cp6_space_publication_v1.seals(
            tenant_id uuid NOT NULL, site_id uuid NOT NULL, model_id uuid NOT NULL, version_id uuid NOT NULL,
            publication_id uuid NOT NULL, binding_id uuid NOT NULL, operation_id uuid NOT NULL,
            source_revision bigint NOT NULL CHECK(source_revision>0), previous_publication_id uuid,
            previous_revision bigint GENERATED ALWAYS AS (source_revision-1) STORED,
            approval bytea NOT NULL, result bytea NOT NULL, intent bytea NOT NULL,
            intent_digest text NOT NULL CHECK(intent_digest=encode(sha256(intent),'hex')),
            decided_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,publication_id), UNIQUE(tenant_id,version_id), UNIQUE(tenant_id,operation_id),
            UNIQUE(tenant_id,model_id,source_revision), UNIQUE(tenant_id,model_id,source_revision,publication_id),
            CHECK((previous_publication_id IS NULL)=(source_revision=1)),
            FOREIGN KEY(tenant_id,model_id,previous_revision,previous_publication_id)
                REFERENCES cp6_space_publication_v1.seals(tenant_id,model_id,source_revision,publication_id),
            FOREIGN KEY(tenant_id,publication_id) REFERENCES cp6_space_publication_v1.reservations(tenant_id,publication_id),
            FOREIGN KEY(tenant_id,binding_id) REFERENCES cp6_space_gate_v1.bindings(tenant_id,binding_id));

        CREATE TABLE cp6_space_publication_v1.targets(
            tenant_id uuid NOT NULL, publication_id uuid NOT NULL, target_id uuid NOT NULL,
            snapshot bytea NOT NULL, raw bytea NOT NULL CHECK(octet_length(raw) BETWEEN 1 AND 2097152),
            raw_sha text NOT NULL CHECK(raw_sha=encode(sha256(raw),'hex')), metadata bytea NOT NULL,
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,publication_id,target_id),
            FOREIGN KEY(tenant_id,publication_id) REFERENCES cp6_space_publication_v1.seals);

        CREATE TABLE cp6_space_publication_v1.source_refs(
            tenant_id uuid NOT NULL, publication_id uuid NOT NULL, logical_id uuid NOT NULL,
            version_id uuid NOT NULL, content_revision bigint NOT NULL CHECK(content_revision>=0),
            original bytea NOT NULL CHECK(octet_length(original)>0),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,publication_id,logical_id), UNIQUE(tenant_id,version_id,content_revision,logical_id),
            FOREIGN KEY(tenant_id,publication_id) REFERENCES cp6_space_publication_v1.seals);

        CREATE TABLE cp6_space_publication_v1.commands(
            tenant_id uuid NOT NULL, version_id uuid NOT NULL, publication_id uuid NOT NULL,
            operation_kind text NOT NULL DEFAULT 'SOURCE_FREEZE' CHECK(operation_kind='SOURCE_FREEZE'),
            target_key text GENERATED ALWAYS AS ('source-version:' || version_id::text) STORED,
            operation_key text COLLATE "C" NOT NULL CHECK(char_length(operation_key) BETWEEN 1 AND 80),
            operation_id uuid NOT NULL, actor_id uuid NOT NULL, canonicalization_version text NOT NULL,
            request bytea NOT NULL, request_digest text NOT NULL CHECK(request_digest=encode(sha256(request),'hex')),
            intent_digest text NOT NULL CHECK(intent_digest ~ '^[0-9a-f]{64}$'),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,operation_kind,target_key,operation_key), UNIQUE(tenant_id,operation_id),
            FOREIGN KEY(tenant_id,publication_id) REFERENCES cp6_space_publication_v1.seals);
        CREATE INDEX ON cp6_space_publication_v1.commands(tenant_id,version_id,operation_key);

        CREATE TABLE cp6_space_publication_v1.outbox(
            tenant_id uuid NOT NULL, publication_id uuid NOT NULL, target_id uuid NOT NULL, delivery_id uuid NOT NULL,
            state text NOT NULL DEFAULT 'AWAITING_DELIVERY_AUTHORIZATION' CHECK(state='AWAITING_DELIVERY_AUTHORIZATION'),
            sendable boolean NOT NULL DEFAULT false CHECK(NOT sendable),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,publication_id,target_id), UNIQUE(tenant_id,delivery_id),
            FOREIGN KEY(tenant_id,publication_id,target_id) REFERENCES cp6_space_publication_v1.targets);

        -- 原件、目标和引用只能随决定一次写入。异键关联另写命令，不补写历史内容。
        CREATE FUNCTION cp6_space_publication_v1.require_seal_transaction() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $check$
        BEGIN
          IF NOT EXISTS(SELECT FROM cp6_space_publication_v1.seals
                WHERE tenant_id=NEW.tenant_id AND publication_id=NEW.publication_id
                  AND recorded_xact=pg_current_xact_id()) THEN
            RAISE EXCEPTION 'SPACE_SEAL_PERMANENT' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $check$;

        DO $acl$
        DECLARE rel text; r record; recipient text; cols text;
        BEGIN
          FOR r IN SELECT a.grantee FROM pg_proc p,LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
            WHERE p.oid='cp6_space_publication_v1.require_seal_transaction()'::regprocedure AND a.grantee<>p.proowner
          LOOP
            recipient:=CASE WHEN r.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(r.grantee)) END;
            EXECUTE 'REVOKE ALL ON FUNCTION cp6_space_publication_v1.require_seal_transaction() FROM '||recipient;
          END LOOP;
          FOREACH rel IN ARRAY ARRAY['seals','targets','source_refs','commands','outbox'] LOOP
            EXECUTE format('CREATE TRIGGER permanent BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_space_publication_v1.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_gate_v1.immutable()',rel);
            IF rel IN ('targets','source_refs','outbox') THEN
              EXECUTE format('CREATE TRIGGER same_seal BEFORE INSERT ON cp6_space_publication_v1.%I
                FOR EACH ROW EXECUTE FUNCTION cp6_space_publication_v1.require_seal_transaction()',rel);
            END IF;
            FOR r IN SELECT DISTINCT a.grantee FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.oid=('cp6_space_publication_v1.'||rel)::regclass AND a.grantee<>c.relowner
            LOOP
              recipient:=CASE WHEN r.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(r.grantee)) END;
              EXECUTE format('REVOKE ALL ON cp6_space_publication_v1.%I FROM %s',rel,recipient);
            END LOOP;
            SELECT string_agg(quote_ident(attname),',' ORDER BY attnum) INTO cols FROM pg_attribute
              WHERE attrelid=('cp6_space_publication_v1.'||rel)::regclass AND attnum>0 AND NOT attisdropped
                AND attgenerated='' AND attname NOT IN ('recorded_xact','decided_at','state','sendable','operation_kind');
            FOR r IN SELECT a.grantee,bool_or(a.privilege_type='INSERT') AS writable
                FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.oid='cp6_space_gate_v1.bindings'::regclass AND a.grantee NOT IN (0,c.relowner)
                  AND EXISTS(SELECT FROM pg_namespace n,LATERAL aclexplode(n.nspacl) g
                    WHERE n.oid=c.relnamespace AND g.grantee=a.grantee AND g.privilege_type='USAGE')
                GROUP BY a.grantee HAVING bool_or(a.privilege_type='SELECT')
            LOOP
              recipient:=quote_ident(pg_get_userbyid(r.grantee));
              EXECUTE 'GRANT USAGE ON SCHEMA cp6_space_publication_v1 TO '||recipient;
              EXECUTE format('GRANT SELECT ON cp6_space_publication_v1.%I TO %s',rel,recipient);
              IF r.writable THEN
                EXECUTE format('GRANT INSERT(%s) ON cp6_space_publication_v1.%I TO %s',cols,rel,recipient);
              END IF;
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("源封存、原键和永久绑定仅支持前滚。");
}
