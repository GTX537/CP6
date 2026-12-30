using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Space;

[DbContext(typeof(SpaceContext)), Migration("20270113100000_SpacePublicationActivationV1")]
public sealed class SpacePublicationActivationV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 封存 outbox 和历史 HOLD 均不改写。原尝试序号同时是首次排队观察的序号。
        CREATE TABLE cp6_space_publication_v1.delivery_activations(
            tenant_id uuid NOT NULL, delivery_id uuid NOT NULL, attempt_id uuid NOT NULL,
            attempt_revision bigint NOT NULL CHECK(attempt_revision>0),
            authorization_bytes bytea NOT NULL CHECK(octet_length(authorization_bytes)>0),
            authorization_sha text NOT NULL CHECK(authorization_sha=encode(sha256(authorization_bytes),'hex')),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,delivery_id), UNIQUE(tenant_id,attempt_id),
            UNIQUE(tenant_id,delivery_id,attempt_id,attempt_revision,recorded_xact),
            FOREIGN KEY(tenant_id,delivery_id) REFERENCES cp6_space_publication_v1.deliveries(tenant_id,delivery_id),
            FOREIGN KEY(tenant_id,attempt_id) REFERENCES cp6_space_publication_v1.delivery_attempts(tenant_id,attempt_id),
            FOREIGN KEY(tenant_id,delivery_id,attempt_revision)
                REFERENCES cp6_space_publication_v1.delivery_attempts(tenant_id,delivery_id,attempt_revision));

        CREATE TABLE cp6_space_publication_v1.delivery_observations(
            tenant_id uuid NOT NULL, delivery_id uuid NOT NULL, attempt_id uuid NOT NULL,
            attempt_revision bigint NOT NULL, transport_state text NOT NULL DEFAULT 'QUEUED' CHECK(transport_state='QUEUED'),
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(), recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,delivery_id,attempt_revision),
            FOREIGN KEY(tenant_id,delivery_id,attempt_id,attempt_revision,recorded_xact)
                REFERENCES cp6_space_publication_v1.delivery_activations(tenant_id,delivery_id,attempt_id,attempt_revision,recorded_xact));

        -- 新旧程序均不能在排队后用新的等待登记盖住正在处理的尝试。
        CREATE FUNCTION cp6_space_publication_v1.check_delivery_head() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $head$
        DECLARE root text:='space-delivery:'||NEW.tenant_id::text||':'||NEW.delivery_id::text;
        BEGIN
          IF current_setting('cp6.delivery_head',true) IS DISTINCT FROM root THEN
            PERFORM pg_advisory_xact_lock(hashtextextended(root,0));
          END IF;
          IF EXISTS(SELECT FROM cp6_space_publication_v1.delivery_activations
              WHERE tenant_id=NEW.tenant_id AND delivery_id=NEW.delivery_id) THEN
            RAISE EXCEPTION 'SOURCE_DELIVERY_PENDING' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $head$;
        CREATE TRIGGER check_head BEFORE INSERT ON cp6_space_publication_v1.delivery_attempts
          FOR EACH ROW EXECUTE FUNCTION cp6_space_publication_v1.check_delivery_head();

        -- 同时核对尝试号、序号、同一顶层事务及日志原件。提交前在外层权限等待之后再核两个截止时间。
        CREATE FUNCTION cp6_space_publication_v1.require_activation() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $check$
        DECLARE proof jsonb; instant timestamptz;
        BEGIN
          IF NEW.recorded_xact<>pg_current_xact_id() OR NOT EXISTS(
            SELECT FROM cp6_space_publication_v1.delivery_attempts a
            JOIN cp6_space_publication_v1.delivery_observations q
              USING(tenant_id,delivery_id,attempt_id,attempt_revision,recorded_xact)
            JOIN cp6_main_owner_v1.operations j ON j.tenant_id=a.tenant_id AND j.operation_id=a.attempt_id
            WHERE a.tenant_id=NEW.tenant_id AND a.delivery_id=NEW.delivery_id AND a.attempt_id=NEW.attempt_id
              AND a.attempt_revision=NEW.attempt_revision AND a.recorded_xact=NEW.recorded_xact
              AND j.owner='Main.Space.SourceDeliver.v1' AND j.state='COMMITTED' AND j.actor_id=a.actor_id
              AND j.xmin=pg_current_xact_id()::xid AND j.audit_json->>'TransportState'=q.transport_state
              AND j.audit_json->>'AuthorizationSha'=NEW.authorization_sha
              AND NOT EXISTS(SELECT FROM cp6_space_publication_v1.delivery_attempts later
                  WHERE later.tenant_id=a.tenant_id AND later.delivery_id=a.delivery_id
                    AND later.attempt_revision>a.attempt_revision)) THEN
            RAISE EXCEPTION 'SPACE_DELIVERY_ORIGINAL_UNAVAILABLE' USING ERRCODE='23514';
          END IF;
          proof:=convert_from(NEW.authorization_bytes,'UTF8')::jsonb;
          instant:=clock_timestamp();
          IF (instant >= (proof#>>'{Approval,Body,ValidFrom}')::timestamptz AND
              instant < (proof#>>'{Approval,Body,ExpiresAt}')::timestamptz AND
              instant < (proof#>>'{Fence,ExpiresAt}')::timestamptz) IS NOT TRUE THEN
            RAISE EXCEPTION 'SPACE_DELIVERY_APPROVAL_EXPIRED' USING ERRCODE='23514';
          END IF;
          RETURN NULL;
        END $check$;
        CREATE CONSTRAINT TRIGGER complete_activation AFTER INSERT ON cp6_space_publication_v1.delivery_activations
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_space_publication_v1.require_activation();

        -- 仅表示原件已排队。认领时仍须重核原决定、当前授权与围栏。
        CREATE VIEW cp6_space_publication_v1.delivery_queue WITH (security_invoker=true) AS
          SELECT d.tenant_id,d.publication_id,d.target_id,d.delivery_id,a.attempt_id,a.attempt_revision,
              q.transport_state,q.recorded_at,x.authorization_sha,d.consumer_operation_id,d.warehouse_id,
              d.precheck_id,d.consumer_alias,d.storage_locator,d.raw_sha,d.byte_length,d.intent_digest
          FROM cp6_space_publication_v1.deliveries d
          JOIN cp6_space_publication_v1.outbox o USING(tenant_id,publication_id,target_id,delivery_id)
          JOIN cp6_space_publication_v1.delivery_attempts a USING(tenant_id,publication_id,target_id,delivery_id)
          JOIN cp6_space_publication_v1.delivery_activations x ON x.tenant_id=a.tenant_id AND x.delivery_id=a.delivery_id
              AND x.attempt_id=a.attempt_id AND x.attempt_revision=a.attempt_revision AND x.recorded_xact=a.recorded_xact
          JOIN cp6_space_publication_v1.delivery_observations q ON q.tenant_id=x.tenant_id AND q.delivery_id=x.delivery_id
              AND q.attempt_id=x.attempt_id AND q.attempt_revision=x.attempt_revision AND q.recorded_xact=x.recorded_xact
          WHERE NOT o.sendable AND x.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned();

        DO $acl$
        DECLARE rel text; r record; recipient text; cols text;
        BEGIN
          FOR r IN SELECT DISTINCT p.oid::regprocedure AS fn,a.grantee FROM pg_proc p,
              LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
            WHERE p.oid IN ('cp6_space_publication_v1.check_delivery_head()'::regprocedure,
                'cp6_space_publication_v1.require_activation()'::regprocedure) AND a.grantee<>p.proowner
          LOOP
            recipient:=CASE WHEN r.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(r.grantee)) END;
            EXECUTE format('REVOKE ALL ON FUNCTION %s FROM %s',r.fn,recipient);
          END LOOP;
          FOREACH rel IN ARRAY ARRAY['delivery_activations','delivery_observations','delivery_queue'] LOOP
            IF rel<>'delivery_queue' THEN
              EXECUTE format('CREATE TRIGGER permanent BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_space_publication_v1.%I
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_gate_v1.immutable()',rel);
            END IF;
            FOR r IN SELECT DISTINCT a.grantee FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.oid=('cp6_space_publication_v1.'||rel)::regclass AND a.grantee<>c.relowner
            LOOP
              recipient:=CASE WHEN r.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(r.grantee)) END;
              EXECUTE format('REVOKE ALL ON cp6_space_publication_v1.%I FROM %s',rel,recipient);
            END LOOP;
            SELECT string_agg(quote_ident(attname),',' ORDER BY attnum) INTO cols FROM pg_attribute
              WHERE attrelid=('cp6_space_publication_v1.'||rel)::regclass AND attnum>0 AND NOT attisdropped
                AND attgenerated='' AND NOT atthasdef;
            FOR r IN
              WITH readers AS (
                SELECT a.grantee FROM pg_class c,LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_space_publication_v1'::regnamespace
                  AND c.relname IN ('commands','seals','outbox','targets','deliveries','delivery_attempts')
                  AND a.grantee NOT IN (0,c.relowner) AND a.privilege_type='SELECT'
                  AND EXISTS(SELECT FROM pg_namespace n,LATERAL aclexplode(n.nspacl) g
                    WHERE n.oid=c.relnamespace AND g.grantee=a.grantee AND g.privilege_type='USAGE')
                GROUP BY a.grantee HAVING count(DISTINCT c.oid)=6)
              SELECT grantee,NOT EXISTS(
                SELECT FROM pg_class c JOIN pg_attribute b ON b.attrelid=c.oid
                WHERE c.oid='cp6_space_publication_v1.delivery_attempts'::regclass AND b.attnum>0 AND NOT b.attisdropped
                  AND b.attgenerated='' AND NOT b.atthasdef
                  AND NOT EXISTS(SELECT FROM aclexplode(c.relacl) a WHERE a.grantee=readers.grantee AND a.privilege_type='INSERT')
                  AND NOT EXISTS(SELECT FROM aclexplode(b.attacl) a WHERE a.grantee=readers.grantee AND a.privilege_type='INSERT')
              ) AS writable FROM readers
            LOOP
              recipient:=quote_ident(pg_get_userbyid(r.grantee));
              EXECUTE format('GRANT SELECT ON cp6_space_publication_v1.%I TO %s',rel,recipient);
              IF r.writable AND rel<>'delivery_queue' THEN
                EXECUTE format('GRANT INSERT(%s) ON cp6_space_publication_v1.%I TO %s',cols,rel,recipient);
              END IF;
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("交付激活和排队观察仅支持前滚。");
}
