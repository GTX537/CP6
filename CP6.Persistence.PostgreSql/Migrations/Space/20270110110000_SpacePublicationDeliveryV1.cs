using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Space;

[DbContext(typeof(SpaceContext)), Migration("20270110110000_SpacePublicationDeliveryV1")]
public sealed class SpacePublicationDeliveryV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 原 outbox 保留封存编号和不可发送约束。每个完整目标仅保存一份交付原件。
        CREATE TABLE cp6_space_publication_v1.deliveries(
            tenant_id uuid NOT NULL, publication_id uuid NOT NULL, target_id uuid NOT NULL, delivery_id uuid NOT NULL,
            consumer_operation_id uuid NOT NULL CHECK(consumer_operation_id<>'00000000-0000-0000-0000-000000000000'),
            warehouse_id uuid NOT NULL, precheck_id uuid NOT NULL, consumer_alias text NOT NULL,
            raw bytea NOT NULL CHECK(octet_length(raw) BETWEEN 1 AND 2097152),
            raw_sha text NOT NULL CHECK(raw_sha=encode(sha256(raw),'hex')),
            byte_length integer GENERATED ALWAYS AS (octet_length(raw)) STORED,
            storage_locator text GENERATED ALWAYS AS
                ('cp6_space_publication_v1.deliveries/'||tenant_id::text||'/'||delivery_id::text) STORED,
            content_digest text NOT NULL CHECK(content_digest ~ '^[0-9a-f]{64}$'),
            semantic_digest text NOT NULL CHECK(semantic_digest ~ '^[0-9a-f]{64}$'),
            semantic_version text NOT NULL DEFAULT 'wms-intent-v1' CHECK(semantic_version='wms-intent-v1'),
            intent_digest text NOT NULL CHECK(intent_digest ~ '^[0-9a-f]{64}$'),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,publication_id,target_id), UNIQUE(tenant_id,delivery_id),
            UNIQUE(tenant_id,consumer_operation_id), UNIQUE(tenant_id,publication_id,target_id,delivery_id),
            FOREIGN KEY(tenant_id,publication_id,target_id) REFERENCES cp6_space_publication_v1.outbox,
            FOREIGN KEY(tenant_id,delivery_id) REFERENCES cp6_space_publication_v1.outbox(tenant_id,delivery_id));

        -- 尝试只能沿原编号递增。一次新登记不代表已经发送，也不裁决此前未知的结果。
        CREATE TABLE cp6_space_publication_v1.delivery_attempts(
            tenant_id uuid NOT NULL, publication_id uuid NOT NULL, target_id uuid NOT NULL, delivery_id uuid NOT NULL,
            operation_kind text NOT NULL DEFAULT 'SOURCE_DELIVER' CHECK(operation_kind='SOURCE_DELIVER'),
            target_key text GENERATED ALWAYS AS ('source-delivery:'||publication_id::text||':'||target_id::text) STORED,
            operation_key text COLLATE "C" NOT NULL CHECK(char_length(operation_key) BETWEEN 1 AND 80),
            attempt_id uuid NOT NULL, actor_id uuid NOT NULL, attempt_revision bigint NOT NULL CHECK(attempt_revision>0),
            previous_revision bigint GENERATED ALWAYS AS (nullif(attempt_revision-1,0)) STORED,
            canonicalization_version text NOT NULL DEFAULT 'space-source-deliver-request-v1'
                CHECK(canonicalization_version='space-source-deliver-request-v1'),
            request bytea NOT NULL CHECK(octet_length(request)>0),
            request_digest text NOT NULL CHECK(request_digest=encode(sha256(request),'hex')),
            transport_state text NOT NULL DEFAULT 'HOLD_OWNER_GATE' CHECK(transport_state='HOLD_OWNER_GATE'),
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,operation_kind,target_key,operation_key),
            UNIQUE(tenant_id,attempt_id), UNIQUE(tenant_id,delivery_id,attempt_revision),
            FOREIGN KEY(tenant_id,publication_id,target_id,delivery_id)
                REFERENCES cp6_space_publication_v1.deliveries(tenant_id,publication_id,target_id,delivery_id),
            FOREIGN KEY(tenant_id,delivery_id,previous_revision)
                REFERENCES cp6_space_publication_v1.delivery_attempts(tenant_id,delivery_id,attempt_revision));

        CREATE FUNCTION cp6_space_publication_v1.require_delivery() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $check$
        BEGIN
          IF NOT EXISTS(
              SELECT FROM cp6_space_publication_v1.outbox o
              JOIN cp6_space_publication_v1.targets t USING(tenant_id,publication_id,target_id,recorded_xact)
              JOIN cp6_space_publication_v1.delivery_attempts a USING(tenant_id,publication_id,target_id,delivery_id)
              WHERE o.tenant_id=NEW.tenant_id AND o.publication_id=NEW.publication_id AND o.target_id=NEW.target_id
                AND o.delivery_id=NEW.delivery_id AND NOT o.sendable AND o.recorded_xact<>pg_current_xact_id()
                AND t.raw=NEW.raw AND t.raw_sha=NEW.raw_sha
                AND a.attempt_revision=1 AND a.recorded_xact=NEW.recorded_xact) THEN
            RAISE EXCEPTION 'SPACE_DELIVERY_ORIGINAL_UNAVAILABLE' USING ERRCODE='23514';
          END IF;
          RETURN NULL;
        END $check$;
        CREATE CONSTRAINT TRIGGER complete_delivery AFTER INSERT ON cp6_space_publication_v1.deliveries
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_space_publication_v1.require_delivery();

        DO $acl$
        DECLARE rel text; r record; recipient text; cols text;
        BEGIN
          -- 归档缺行时没有尝试号可查。只索引交付日志的租户、发布与目标，兼容单独安装 Space 的库。
          IF to_regclass('cp6_main_owner_v1.operations') IS NOT NULL THEN
            CREATE INDEX space_delivery_history ON cp6_main_owner_v1.operations
                (tenant_id,(object_ids[4]),(object_ids[5])) WHERE owner='Main.Space.SourceDeliver.v1';
          END IF;
          FOR r IN SELECT DISTINCT a.grantee FROM pg_proc p,LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
            WHERE p.oid='cp6_space_publication_v1.require_delivery()'::regprocedure AND a.grantee<>p.proowner
          LOOP
            recipient:=CASE WHEN r.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(r.grantee)) END;
            EXECUTE 'REVOKE ALL ON FUNCTION cp6_space_publication_v1.require_delivery() FROM '||recipient;
          END LOOP;
          FOREACH rel IN ARRAY ARRAY['deliveries','delivery_attempts'] LOOP
            EXECUTE format('CREATE TRIGGER permanent BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_space_publication_v1.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_gate_v1.immutable()',rel);
            FOR r IN SELECT DISTINCT a.grantee FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.oid=('cp6_space_publication_v1.'||rel)::regclass AND a.grantee<>c.relowner
            LOOP
              recipient:=CASE WHEN r.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(r.grantee)) END;
              EXECUTE format('REVOKE ALL ON cp6_space_publication_v1.%I FROM %s',rel,recipient);
            END LOOP;
            SELECT string_agg(quote_ident(attname),',' ORDER BY attnum) INTO cols FROM pg_attribute
              WHERE attrelid=('cp6_space_publication_v1.'||rel)::regclass AND attnum>0 AND NOT attisdropped
                AND attgenerated='' AND NOT atthasdef;
            -- 要求直接持有四类原件读权和模式使用权。原命令是按列授权，不能按登录成员的有效权限展开。
            FOR r IN
              WITH readers AS (
                SELECT a.grantee FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_space_publication_v1'::regnamespace
                  AND c.relname IN ('commands','seals','outbox','targets') AND a.grantee NOT IN (0,c.relowner)
                  AND a.privilege_type='SELECT' AND EXISTS(SELECT FROM pg_namespace n,LATERAL aclexplode(n.nspacl) g
                    WHERE n.oid=c.relnamespace AND g.grantee=a.grantee AND g.privilege_type='USAGE')
                GROUP BY a.grantee HAVING count(DISTINCT c.oid)=4)
              SELECT grantee,NOT EXISTS(
                SELECT FROM pg_class c JOIN pg_attribute b ON b.attrelid=c.oid
                WHERE c.oid='cp6_space_publication_v1.commands'::regclass AND b.attnum>0 AND NOT b.attisdropped
                  AND b.attgenerated='' AND NOT b.atthasdef
                  AND NOT EXISTS(SELECT FROM aclexplode(c.relacl) a WHERE a.grantee=readers.grantee AND a.privilege_type='INSERT')
                  AND NOT EXISTS(SELECT FROM aclexplode(b.attacl) a WHERE a.grantee=readers.grantee AND a.privilege_type='INSERT')
              ) AS writable FROM readers
            LOOP
              recipient:=quote_ident(pg_get_userbyid(r.grantee));
              EXECUTE format('GRANT SELECT ON cp6_space_publication_v1.%I TO %s',rel,recipient);
              IF r.writable THEN
                EXECUTE format('GRANT INSERT(%s) ON cp6_space_publication_v1.%I TO %s',cols,rel,recipient);
              END IF;
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("交付原件和尝试历史仅支持前滚。");
}
