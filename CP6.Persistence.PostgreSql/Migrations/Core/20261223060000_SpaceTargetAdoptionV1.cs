using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261223060000_SpaceTargetAdoptionV1")]
public sealed class SpaceTargetAdoptionV1 : Migration
{
    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("已接收的发布、原回执和封闭决定只允许前滚。");

    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql(Originals);
        migration.Sql(Fences);
        migration.Sql(Privileges);
    }

    private const string Originals = """
        CREATE SCHEMA cp6_wms_adoption_v1;
        REVOKE ALL ON SCHEMA cp6_wms_adoption_v1 FROM PUBLIC;
        CREATE TABLE cp6_wms_adoption_v1.intakes(
          tenant_id uuid NOT NULL, warehouse_id uuid NOT NULL, canonical_id uuid NOT NULL,
          slot text COLLATE "C" NOT NULL CHECK(slot ~ '^[0-9a-f]{64}$'),
          body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
          recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
          sequence bigint GENERATED ALWAYS AS IDENTITY,
          PRIMARY KEY(tenant_id,canonical_id), UNIQUE(tenant_id,slot));
        CREATE INDEX adoption_inbox ON cp6_wms_adoption_v1.intakes(tenant_id,warehouse_id,sequence);
        CREATE TABLE cp6_wms_adoption_v1.deliveries(
          tenant_id uuid NOT NULL, operation_id uuid NOT NULL, canonical_id uuid NOT NULL,
          raw bytea NOT NULL CHECK(octet_length(raw) BETWEEN 1 AND 2097152),
          digest text NOT NULL CHECK(digest=encode(sha256(raw),'hex')),
          part_sizes integer[] NOT NULL, alias text NOT NULL, precheck_id uuid NOT NULL,
          recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,operation_id), FOREIGN KEY(tenant_id,canonical_id) REFERENCES cp6_wms_adoption_v1.intakes);
        CREATE TABLE cp6_wms_adoption_v1.writers(
          tenant_id uuid NOT NULL, canonical_id uuid NOT NULL, execution_id uuid NOT NULL, target_id uuid NOT NULL,
          warehouse_id uuid NOT NULL, warehouse bpchar COLLATE "cp6_ci_as_provider_v1" NOT NULL,
          dependencies text[] NOT NULL, bin_ids uuid[] NOT NULL, codes text[] NOT NULL,
          binding jsonb NOT NULL, epoch bigint NOT NULL CHECK(epoch>0),
          recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,canonical_id), UNIQUE(tenant_id,execution_id),
          FOREIGN KEY(tenant_id,canonical_id) REFERENCES cp6_wms_adoption_v1.intakes,
          CHECK(cardinality(bin_ids) BETWEEN 1 AND 2000 AND cardinality(bin_ids)=cardinality(codes)));
        CREATE INDEX adoption_dependencies ON cp6_wms_adoption_v1.writers USING gin(dependencies);
        CREATE TABLE cp6_wms_adoption_v1.decisions(
          tenant_id uuid NOT NULL, canonical_id uuid NOT NULL, execution_id uuid NOT NULL, target_id uuid NOT NULL,
          receipt_id uuid NOT NULL, predecessor uuid, state text NOT NULL CHECK(state IN ('APPLIED','SEALED_NO_EFFECT')),
          body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
          recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
          sequence bigint GENERATED ALWAYS AS IDENTITY,
          PRIMARY KEY(tenant_id,canonical_id), UNIQUE(tenant_id,receipt_id), UNIQUE(tenant_id,execution_id),
          FOREIGN KEY(tenant_id,canonical_id) REFERENCES cp6_wms_adoption_v1.intakes);
        CREATE UNIQUE INDEX adoption_one_successor ON cp6_wms_adoption_v1.decisions(tenant_id,target_id,predecessor)
          NULLS NOT DISTINCT WHERE state='APPLIED';
        CREATE TABLE cp6_wms_adoption_v1.mappings(
          tenant_id uuid NOT NULL, canonical_id uuid NOT NULL, ordinal integer NOT NULL, bin_id uuid NOT NULL,
          location_id uuid NOT NULL, operation_id uuid NOT NULL, source_revision bigint NOT NULL, mapping jsonb NOT NULL,
          baseline jsonb NOT NULL, PRIMARY KEY(tenant_id,canonical_id,ordinal),
          UNIQUE(tenant_id,canonical_id,bin_id), UNIQUE(tenant_id,canonical_id,location_id),
          FOREIGN KEY(tenant_id,canonical_id) REFERENCES cp6_wms_adoption_v1.decisions DEFERRABLE INITIALLY DEFERRED);
        DO $body$ DECLARE rel text; BEGIN
          FOREACH rel IN ARRAY ARRAY['intakes','deliveries','writers','decisions','mappings'] LOOP
            EXECUTE format('CREATE TRIGGER adoption_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
              ON cp6_wms_adoption_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',rel);
          END LOOP;
        END $body$;
        -- 只向已有 B 的读者暴露在途身份，不交付执行原件。关闭后仍由永久决定阻断迟到的采用。
        CREATE VIEW cp6_wms_adoption_v1.reserved AS
          SELECT w.tenant_id, x.bin_id, w.warehouse, x.code::bpchar COLLATE "cp6_ci_as_provider_v1" AS code
          FROM cp6_wms_adoption_v1.writers w CROSS JOIN LATERAL unnest(w.bin_ids,w.codes) x(bin_id,code)
          WHERE NOT EXISTS (SELECT FROM cp6_wms_adoption_v1.decisions d
            WHERE (d.tenant_id,d.canonical_id)=(w.tenant_id,w.canonical_id));
        """;

    private const string Fences = """
        CREATE FUNCTION cp6_wms_adoption_v1.protect() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
          IF TG_OP<>'INSERT' AND EXISTS(SELECT FROM cp6_wms_adoption_v1.reserved r
            WHERE r.tenant_id=OLD."TenantId" AND (r.bin_id=OLD."Id" OR (r.warehouse,r.code)=(OLD."WarehouseCd",OLD."LocationCode")))
            AND NOT EXISTS(SELECT FROM cp6_space_bin_v1.permits p WHERE p.writer_xid=pg_current_xact_id()
              AND p.tenant_id=OLD."TenantId" AND p.bin_id=OLD."Id" AND p.action=TG_OP) THEN
            RAISE EXCEPTION 'SPACE_ADOPTION_RESERVED' USING ERRCODE='23514';
          END IF;
          IF TG_OP='DELETE' THEN RETURN OLD; END IF;
          IF EXISTS(SELECT FROM cp6_wms_adoption_v1.reserved r WHERE r.tenant_id=NEW."TenantId"
            AND (r.bin_id=NEW."Id" OR (r.warehouse,r.code)=(NEW."WarehouseCd",NEW."LocationCode")))
            AND NOT EXISTS(SELECT FROM cp6_space_bin_v1.permits p JOIN cp6_wms_adoption_v1.writers w
              USING(tenant_id,execution_id) WHERE p.writer_xid=pg_current_xact_id() AND p.tenant_id=NEW."TenantId"
                AND p.bin_id=NEW."Id" AND p.action=TG_OP AND p.bin_id=ANY(w.bin_ids)) THEN
            RAISE EXCEPTION 'SPACE_ADOPTION_RESERVED' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER adoption_reserved BEFORE INSERT OR UPDATE OR DELETE ON public."T_WmsBin"
          FOR EACH ROW EXECUTE FUNCTION cp6_wms_adoption_v1.protect();

        -- 参加者在原采用事务以外不能单独兑现已登记执行，封闭后也不例外。
        CREATE FUNCTION cp6_wms_adoption_v1.check_batch() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
          IF EXISTS(SELECT FROM cp6_space_bin_v1.sources s JOIN cp6_wms_adoption_v1.intakes i USING(tenant_id,canonical_id)
            WHERE s.tenant_id=NEW.tenant_id AND s.execution_id=NEW.execution_id)
            AND NOT EXISTS(SELECT FROM cp6_wms_adoption_v1.decisions d
              WHERE d.tenant_id=NEW.tenant_id AND d.execution_id=NEW.execution_id
                AND d.state='APPLIED' AND d.recorded_xact=NEW.writer_xid) THEN
            RAISE EXCEPTION 'SPACE_ADOPTION_DECISION_REQUIRED' USING ERRCODE='23514';
          END IF;
          RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER adoption_batch AFTER INSERT ON cp6_space_bin_v1.batches
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_wms_adoption_v1.check_batch();

        CREATE FUNCTION cp6_wms_adoption_v1.check_decision() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
        DECLARE actual integer;
        BEGIN
          IF NEW.recorded_xact<>pg_current_xact_id() OR NOT EXISTS(
            SELECT FROM cp6_execution_v1.intents i JOIN cp6_execution_v1.actions a
              USING(environment_id,sandbox_id,tenant_id,authority_key)
            WHERE i.tenant_id=NEW.tenant_id AND i.intent_id=NEW.execution_id AND i.state=NEW.state
              AND a.kind=CASE NEW.state WHEN 'APPLIED' THEN 'CONFIRM_COMMITTED' ELSE 'RELEASE_SEALED' END)
            OR NOT EXISTS (SELECT FROM cp6_main_owner_v1.operations j
              WHERE j.tenant_id=NEW.tenant_id AND j.owner='Main.Wms.SpaceAdoption.Decision.v1'
                AND j.operation_id=NEW.canonical_id AND j.result_bytes=NEW.body AND j.xmin=pg_current_xact_id()::xid) THEN
            RAISE EXCEPTION 'SPACE_ADOPTION_INCOMPLETE' USING ERRCODE='23514';
          END IF;
          SELECT count(*) INTO actual FROM cp6_wms_adoption_v1.mappings m
            WHERE m.tenant_id=NEW.tenant_id AND m.canonical_id=NEW.canonical_id;
          IF NEW.state='APPLIED' THEN
            IF NOT EXISTS(SELECT FROM cp6_wms_adoption_v1.writers w
                JOIN cp6_space_bin_v1.batches b USING(tenant_id,execution_id)
                WHERE w.tenant_id=NEW.tenant_id AND w.canonical_id=NEW.canonical_id
                  AND w.execution_id=NEW.execution_id AND b.writer_xid=NEW.recorded_xact
                  AND cardinality(w.bin_ids)=actual)
              OR actual<>jsonb_array_length(convert_from(NEW.body,'UTF8')::jsonb#>'{Receipt,WriteSet}')
              OR actual<>(SELECT count(*) FROM cp6_wms_adoption_v1.mappings m
                JOIN cp6_space_bin_v1.members a USING(tenant_id,ordinal,operation_id,bin_id)
                WHERE m.tenant_id=NEW.tenant_id AND m.canonical_id=NEW.canonical_id AND a.execution_id=NEW.execution_id
                  AND m.mapping=a.result->'Decision' AND m.location_id::text=a.result->>'LocationId'
                  AND m.baseline=a.actual AND m.source_revision=(a.actual->>'Version')::bigint) THEN
              RAISE EXCEPTION 'SPACE_ADOPTION_WRITESET_MISMATCH' USING ERRCODE='23514';
            END IF;
          ELSIF actual<>0 OR EXISTS(SELECT FROM cp6_space_bin_v1.batches b
              WHERE b.tenant_id=NEW.tenant_id AND b.execution_id=NEW.execution_id) THEN
            RAISE EXCEPTION 'SPACE_ADOPTION_ALREADY_APPLIED' USING ERRCODE='23514';
          END IF;
          RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER adoption_decision AFTER INSERT ON cp6_wms_adoption_v1.decisions
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_wms_adoption_v1.check_decision();
        """;

    private const string Privileges = """
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_wms_adoption_v1 FROM PUBLIC;
        REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_wms_adoption_v1 FROM PUBLIC;
        REVOKE ALL ON ALL SEQUENCES IN SCHEMA cp6_wms_adoption_v1 FROM PUBLIC;
        DO $acl$ DECLARE r record; who name;
        BEGIN
          FOR r IN
            SELECT a.grantee FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
              WHERE n.nspname='cp6_wms_adoption_v1' AND a.grantee NOT IN (0,n.nspowner)
            UNION SELECT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.relnamespace='cp6_wms_adoption_v1'::regnamespace AND a.grantee NOT IN (0,c.relowner)
            UNION SELECT a.grantee FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
              WHERE p.pronamespace='cp6_wms_adoption_v1'::regnamespace AND a.grantee NOT IN (0,p.proowner)
          LOOP
            who:=pg_get_userbyid(r.grantee);
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_wms_adoption_v1 FROM %I',who);
            EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA cp6_wms_adoption_v1 FROM %I',who);
            EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_wms_adoption_v1 FROM %I',who);
            EXECUTE format('REVOKE ALL ON ALL SEQUENCES IN SCHEMA cp6_wms_adoption_v1 FROM %I',who);
          END LOOP;
          FOR r IN
            SELECT a.grantee,
              bool_or(c.relname='T_WmsBin' AND a.privilege_type='SELECT') bins,
              count(*) FILTER(WHERE c.relname<>'T_WmsBin' AND a.privilege_type='SELECT')=3 originals,
              count(*) FILTER(WHERE c.relname<>'T_WmsBin' AND a.privilege_type='INSERT')=3 issuer
            FROM pg_class c JOIN pg_namespace n ON c.relnamespace=n.oid CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid IN ('cp6_main_owner_v1.operations'::regclass,'cp6_wms_space_target_v1.prechecks'::regclass,
              'cp6_space_bin_v1.sources'::regclass,'public."T_WmsBin"'::regclass) AND a.grantee NOT IN (0,c.relowner)
              AND (n.nspname='public' OR n.nspowner=a.grantee OR EXISTS(
                SELECT FROM aclexplode(n.nspacl) u WHERE u.grantee=a.grantee AND u.privilege_type='USAGE'))
            GROUP BY a.grantee
          LOOP
            who:=pg_get_userbyid(r.grantee);
            IF r.bins OR r.originals THEN EXECUTE format('GRANT USAGE ON SCHEMA cp6_wms_adoption_v1 TO %I',who); END IF;
            IF r.bins THEN EXECUTE format('GRANT SELECT ON cp6_wms_adoption_v1.reserved TO %I',who); END IF;
            IF r.originals THEN
              EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA cp6_wms_adoption_v1 TO %I',who);
              IF r.issuer THEN
                EXECUTE format('GRANT INSERT ON cp6_wms_adoption_v1.intakes,cp6_wms_adoption_v1.deliveries,
                  cp6_wms_adoption_v1.writers,cp6_wms_adoption_v1.decisions,cp6_wms_adoption_v1.mappings TO %I',who);
              END IF;
            END IF;
          END LOOP;
        END $acl$;
        """;
}
