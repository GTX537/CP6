using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Space;

[DbContext(typeof(SpaceContext)), Migration("20270114100000_SpacePublicationTransportV1")]
public sealed class SpacePublicationTransportV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 只放开同一交付上已停止的尝试。保留旧激活、原排队观察及其五列外键，认领仍按整份交付唯一。
        ALTER TABLE cp6_space_publication_v1.delivery_activations
          DROP CONSTRAINT delivery_activations_pkey,
          ADD PRIMARY KEY(tenant_id,delivery_id,attempt_id);
        CREATE TABLE cp6_space_publication_v1.delivery_events(
          tenant_id uuid NOT NULL, delivery_id uuid NOT NULL, attempt_id uuid NOT NULL,
          revision bigint NOT NULL CHECK(revision>1), event_id uuid NOT NULL,
          kind text NOT NULL CHECK(kind IN ('PAUSE','RENEW','STOP','CLAIM','OBSERVE','UNAVAILABLE')),
          body bytea NOT NULL CHECK(octet_length(body)>0),
          recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
          recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(tenant_id,delivery_id,attempt_id,revision), UNIQUE(tenant_id,event_id),
          FOREIGN KEY(tenant_id,delivery_id,attempt_id) REFERENCES cp6_space_publication_v1.delivery_activations);
        CREATE UNIQUE INDEX single_claim ON cp6_space_publication_v1.delivery_events(tenant_id,delivery_id)
          WHERE kind='CLAIM';
        CREATE TRIGGER permanent BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_space_publication_v1.delivery_events
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_gate_v1.immutable();

        CREATE OR REPLACE FUNCTION cp6_space_publication_v1.check_delivery_head() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $head$
        DECLARE root text:='space-delivery:'||NEW.tenant_id::text||':'||NEW.delivery_id::text;
        BEGIN
          IF current_setting('cp6.delivery_head',true) IS DISTINCT FROM root THEN
            PERFORM pg_advisory_xact_lock(hashtextextended(root,0));
          END IF;
          IF EXISTS(SELECT FROM cp6_space_publication_v1.delivery_activations
              WHERE tenant_id=NEW.tenant_id AND delivery_id=NEW.delivery_id) THEN
            IF EXISTS(SELECT FROM cp6_space_publication_v1.delivery_activations a
                WHERE a.tenant_id=NEW.tenant_id AND a.delivery_id=NEW.delivery_id
                  AND NOT EXISTS(SELECT FROM cp6_space_publication_v1.delivery_events e
                    WHERE e.tenant_id=a.tenant_id AND e.delivery_id=a.delivery_id AND e.attempt_id=a.attempt_id
                      AND e.kind='STOP' AND e.recorded_xact<>pg_current_xact_id())) THEN
              RAISE EXCEPTION 'SOURCE_DELIVERY_PENDING' USING ERRCODE='23514';
            END IF;
          END IF;
          RETURN NEW;
        END $head$;

        CREATE FUNCTION cp6_space_publication_v1.require_transport() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $guard$
        DECLARE prior text; first_revision bigint; proof jsonb; instant timestamptz; requester uuid;
        BEGIN
          proof:=convert_from(NEW.body,'UTF8')::jsonb;
          SELECT a.attempt_revision,r.actor_id INTO first_revision,requester
            FROM cp6_space_publication_v1.delivery_activations a
            JOIN cp6_space_publication_v1.delivery_attempts r USING(tenant_id,delivery_id,attempt_id,attempt_revision,recorded_xact)
            WHERE a.tenant_id=NEW.tenant_id AND a.delivery_id=NEW.delivery_id AND a.attempt_id=NEW.attempt_id
              AND a.recorded_xact<>pg_current_xact_id();
          IF first_revision IS NULL OR NEW.revision<=first_revision OR NEW.recorded_xact<>pg_current_xact_id()
            OR NOT EXISTS(SELECT FROM cp6_main_owner_v1.operations j
              WHERE j.tenant_id=NEW.tenant_id AND j.owner='Main.Space.DeliveryEvent.v1' AND j.state='COMMITTED'
                AND j.operation_id=NEW.event_id AND j.object_ids=ARRAY[NEW.delivery_id,NEW.attempt_id]
                AND j.actor_id::text=proof->>'HandlerId' AND requester::text=proof->>'RequesterId'
                AND (NEW.kind NOT IN ('PAUSE','RENEW','CLAIM') OR j.actor_id=requester)
                AND j.input_bytes=NEW.body AND j.input_sha256=encode(sha256(NEW.body),'hex')
                AND j.xmin=pg_current_xact_id()::xid) THEN
            RAISE EXCEPTION 'SPACE_DELIVERY_ORIGINAL_UNAVAILABLE' USING ERRCODE='23514';
          END IF;
          IF NEW.revision=first_revision+1 THEN prior:='QUEUED';
          ELSE
            SELECT kind INTO prior FROM cp6_space_publication_v1.delivery_events
              WHERE tenant_id=NEW.tenant_id AND delivery_id=NEW.delivery_id AND attempt_id=NEW.attempt_id
                AND revision=NEW.revision-1 AND recorded_xact<>pg_current_xact_id();
          END IF;
          IF (proof->>'Kind'=NEW.kind AND proof->>'Revision'=NEW.revision::text
            AND proof->>'AttemptId'=NEW.attempt_id::text AND proof->>'DeliveryId'=NEW.delivery_id::text
            AND NOT coalesce((proof->'Result') ?| ARRAY['Command','Etag','Step'],false)
            AND CASE WHEN prior IN ('QUEUED','RENEW') THEN NEW.kind IN ('CLAIM','PAUSE','STOP')
                     WHEN prior='PAUSE' THEN NEW.kind IN ('RENEW','STOP')
                     WHEN prior IN ('CLAIM','OBSERVE','UNAVAILABLE') THEN NEW.kind IN ('OBSERVE','UNAVAILABLE')
                     ELSE false END) IS NOT TRUE THEN
            RAISE EXCEPTION 'RECOVERY_VERSION_STALE' USING ERRCODE='23514';
          END IF;
          IF NEW.kind IN ('RENEW','CLAIM') THEN
            instant:=clock_timestamp();
            IF (instant>=(proof#>>'{Authorization,Approval,Body,ValidFrom}')::timestamptz
                AND instant<(proof#>>'{Authorization,Approval,Body,ExpiresAt}')::timestamptz
                AND instant<(proof#>>'{Authorization,Fence,ExpiresAt}')::timestamptz) IS NOT TRUE THEN
              RAISE EXCEPTION 'SOURCE_DELIVERY_AUTHORIZATION_INVALID' USING ERRCODE='23514';
            END IF;
          END IF;
          RETURN NULL;
        END $guard$;
        CREATE CONSTRAINT TRIGGER complete_transport AFTER INSERT ON cp6_space_publication_v1.delivery_events
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_space_publication_v1.require_transport();

        -- 保持原列及权限。只有尚未认领的已提交激活或显式续批可供选择。
        CREATE OR REPLACE VIEW cp6_space_publication_v1.delivery_queue WITH (security_invoker=true) AS
          SELECT d.tenant_id,d.publication_id,d.target_id,d.delivery_id,a.attempt_id,
            coalesce(e.revision,a.attempt_revision) AS attempt_revision,q.transport_state,
            coalesce(e.recorded_at,q.recorded_at) AS recorded_at,
            coalesce(e.authorization_sha,x.authorization_sha) AS authorization_sha,d.consumer_operation_id,d.warehouse_id,
            d.precheck_id,d.consumer_alias,d.storage_locator,d.raw_sha,d.byte_length,d.intent_digest
          FROM cp6_space_publication_v1.deliveries d
          JOIN cp6_space_publication_v1.outbox o USING(tenant_id,publication_id,target_id,delivery_id)
          JOIN cp6_space_publication_v1.delivery_attempts a USING(tenant_id,publication_id,target_id,delivery_id)
          JOIN cp6_space_publication_v1.delivery_activations x ON x.tenant_id=a.tenant_id AND x.delivery_id=a.delivery_id
            AND x.attempt_id=a.attempt_id AND x.attempt_revision=a.attempt_revision AND x.recorded_xact=a.recorded_xact
          JOIN cp6_space_publication_v1.delivery_observations q ON q.tenant_id=x.tenant_id AND q.delivery_id=x.delivery_id
            AND q.attempt_id=x.attempt_id AND q.attempt_revision=x.attempt_revision AND q.recorded_xact=x.recorded_xact
          LEFT JOIN LATERAL (
            SELECT revision,kind,recorded_at,convert_from(body,'UTF8')::jsonb->>'AuthorizationSha' AS authorization_sha
            FROM cp6_space_publication_v1.delivery_events
            WHERE tenant_id=x.tenant_id AND delivery_id=x.delivery_id AND attempt_id=x.attempt_id
              AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY revision DESC LIMIT 1) e ON true
          WHERE NOT o.sendable AND x.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            AND (e.kind IS NULL OR e.kind='RENEW');

        DO $acl$
        DECLARE r record; recipient text;
        BEGIN
          FOR r IN SELECT DISTINCT a.grantee FROM pg_proc p,
            LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
            WHERE p.oid='cp6_space_publication_v1.require_transport()'::regprocedure AND a.grantee<>p.proowner
          LOOP
            recipient:=CASE WHEN r.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(r.grantee)) END;
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_space_publication_v1.require_transport() FROM %s',recipient);
          END LOOP;
          FOR r IN SELECT DISTINCT a.grantee FROM pg_class c,LATERAL aclexplode(c.relacl) a
            WHERE c.oid='cp6_space_publication_v1.delivery_events'::regclass AND a.grantee<>c.relowner
          LOOP
            recipient:=CASE WHEN r.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(r.grantee)) END;
            EXECUTE format('REVOKE ALL ON cp6_space_publication_v1.delivery_events FROM %s',recipient);
          END LOOP;
          FOR r IN
            WITH readers AS (
              SELECT a.grantee FROM pg_class c,LATERAL aclexplode(c.relacl) a
              WHERE c.relnamespace='cp6_space_publication_v1'::regnamespace
                AND c.relname IN ('commands','seals','outbox','targets','deliveries','delivery_attempts',
                                  'delivery_activations','delivery_observations')
                AND a.grantee NOT IN (0,c.relowner) AND a.privilege_type='SELECT'
                AND EXISTS(SELECT FROM pg_namespace n,LATERAL aclexplode(n.nspacl) g
                  WHERE n.oid=c.relnamespace AND g.grantee=a.grantee AND g.privilege_type='USAGE')
              GROUP BY a.grantee HAVING count(DISTINCT c.oid)=8)
            SELECT grantee,NOT EXISTS(
              SELECT FROM pg_class c JOIN pg_attribute b ON b.attrelid=c.oid
              WHERE c.oid IN ('cp6_space_publication_v1.delivery_activations'::regclass,
                              'cp6_space_publication_v1.delivery_observations'::regclass)
                AND b.attnum>0 AND NOT b.attisdropped AND b.attgenerated='' AND NOT b.atthasdef
                AND NOT EXISTS(SELECT FROM aclexplode(c.relacl) a WHERE a.grantee=readers.grantee AND a.privilege_type='INSERT')
                AND NOT EXISTS(SELECT FROM aclexplode(b.attacl) a WHERE a.grantee=readers.grantee AND a.privilege_type='INSERT')
            ) AS writable FROM readers
          LOOP
            recipient:=quote_ident(pg_get_userbyid(r.grantee));
            EXECUTE format('GRANT SELECT ON cp6_space_publication_v1.delivery_events TO %s',recipient);
            IF r.writable THEN
              EXECUTE format('GRANT INSERT(tenant_id,delivery_id,attempt_id,revision,event_id,kind,body)
                ON cp6_space_publication_v1.delivery_events TO %s',recipient);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("交付运输与原结果仅支持前滚。");
}
