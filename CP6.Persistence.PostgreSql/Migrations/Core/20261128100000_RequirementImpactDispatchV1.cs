using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)),Migration("20261128100000_RequirementImpactDispatchV1")]
public sealed class RequirementImpactDispatchV1 : Migration
{
    protected override void Up(MigrationBuilder migration)=>migration.Sql("""
        CREATE TABLE cp6_requirement_impact_v1.dispatches (
            tenant_id uuid NOT NULL, operation_id uuid NOT NULL, set_id uuid NOT NULL, revision bigint NOT NULL,
            sequence bigint GENERATED ALWAYS AS IDENTITY, body bytea NOT NULL, digest text NOT NULL,
            owner text NOT NULL DEFAULT 'Main.Plm.RequirementSet.v1' CHECK(owner='Main.Plm.RequirementSet.v1'),
            PRIMARY KEY(tenant_id,operation_id),
            CHECK(encode(sha256(body),'hex')=digest),
            FOREIGN KEY(tenant_id,set_id,revision) REFERENCES cp6_requirement_set_v1.versions,
            FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations(tenant_id,owner,operation_id)
                DEFERRABLE INITIALLY DEFERRED
        );
        CREATE INDEX requirement_impact_dispatches_by_version ON cp6_requirement_impact_v1.dispatches(tenant_id,set_id,revision,sequence);
        CREATE FUNCTION cp6_requirement_impact_v1.protect_dispatch() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN RAISE EXCEPTION 'REQUIREMENT_IMPACT_DISPATCH_IMMUTABLE'; END $$;
        CREATE TRIGGER immutable_dispatch BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_requirement_impact_v1.dispatches
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_requirement_impact_v1.protect_dispatch();
        CREATE TABLE cp6_engineering_iteration_v1.withdrawal_inbox (
            tenant_id uuid NOT NULL, iteration_id uuid NOT NULL, iteration_revision bigint NOT NULL,
            operation_id uuid NOT NULL, original bytea NOT NULL, digest text NOT NULL,
            PRIMARY KEY(tenant_id,iteration_id,operation_id),
            CHECK(encode(sha256(original),'hex')=digest),
            FOREIGN KEY(tenant_id,iteration_id,iteration_revision) REFERENCES cp6_engineering_iteration_v1.versions,
            FOREIGN KEY(tenant_id,operation_id) REFERENCES cp6_requirement_impact_v1.dispatches
                DEFERRABLE INITIALLY DEFERRED
        );
        CREATE TRIGGER immutable_withdrawal_inbox BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_engineering_iteration_v1.withdrawal_inbox
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_requirement_impact_v1.protect_dispatch();
        CREATE OR REPLACE FUNCTION cp6_requirement_impact_v1.complete() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
        DECLARE result jsonb=convert_from(NEW.result_bytes,'UTF8')::jsonb;entry text;
        BEGIN
          IF NEW.owner='Main.Plm.RequirementSet.v1' AND result->'Impact' IS NOT NULL AND result->'Impact'<>'null'::jsonb THEN
            IF coalesce((result#>>'{Impact,HasDispatch}')::boolean,false) IS DISTINCT FROM EXISTS(
                SELECT FROM cp6_requirement_impact_v1.dispatches d WHERE d.tenant_id=NEW.tenant_id AND d.operation_id=NEW.operation_id
                AND NEW.object_ids=ARRAY[d.set_id] AND d.set_id::text=result->>'ObjectId' AND d.revision::text=result->>'Version'
                AND d.operation_id::text=result#>>'{Impact,RequestId}' AND convert_from(d.body,'UTF8')::jsonb->>'action'=result#>>'{Impact,Action}')
              THEN RAISE EXCEPTION 'REQUIREMENT_IMPACT_DISPATCH_REQUIRED'; END IF;
            IF result#>>'{Impact,Action}'='PROPOSE_WITHDRAWAL' THEN
              IF result#>>'{Impact,HasDispatch}' IS DISTINCT FROM 'true' OR result#>'{Impact,CreatedCases}' IS DISTINCT FROM '[]'::jsonb
                THEN RAISE EXCEPTION 'REQUIREMENT_IMPACT_DISPATCH_REQUIRED'; END IF;
            ELSIF NOT EXISTS(SELECT FROM cp6_requirement_impact_v1.requests r WHERE r.tenant_id=NEW.tenant_id AND r.id=NEW.operation_id
                AND r.id::text=result#>>'{Impact,RequestId}' AND r.action=result#>>'{Impact,Action}') THEN RAISE EXCEPTION 'REQUIREMENT_IMPACT_EFFECT_REQUIRED';END IF;
            FOR entry IN SELECT jsonb_array_elements_text(result#>'{Impact,CreatedCases}') LOOP
              IF NOT EXISTS(SELECT FROM cp6_requirement_impact_v1.cases c WHERE c.tenant_id=NEW.tenant_id AND c.id::text=entry AND c.operation_id=NEW.operation_id AND c.journal=NEW.owner)
                THEN RAISE EXCEPTION 'REQUIREMENT_IMPACT_EFFECT_REQUIRED';END IF;
            END LOOP;
          ELSIF NEW.owner='Main.Plm.EngineeringIteration.v1' THEN
            IF result->>'ImpactAssessmentId' IS NOT NULL AND NOT EXISTS(SELECT FROM cp6_requirement_impact_v1.assessments a WHERE a.tenant_id=NEW.tenant_id
                AND a.id=NEW.operation_id AND a.id::text=result->>'ImpactAssessmentId') THEN RAISE EXCEPTION 'REQUIREMENT_IMPACT_EFFECT_REQUIRED';END IF;
            IF result->'ImpactCases' IS NOT NULL AND result->'ImpactCases'<>'null'::jsonb THEN
              FOR entry IN SELECT jsonb_array_elements_text(result->'ImpactCases') LOOP
                IF NOT EXISTS(SELECT FROM cp6_requirement_impact_v1.cases c WHERE c.tenant_id=NEW.tenant_id AND c.id::text=entry AND c.operation_id=NEW.operation_id AND c.journal=NEW.owner)
                  THEN RAISE EXCEPTION 'REQUIREMENT_IMPACT_EFFECT_REQUIRED';END IF;
              END LOOP;
            END IF;
          END IF;RETURN NULL;
        END $$;
        CREATE FUNCTION cp6_requirement_impact_v1.dispatch_provenance() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
        DECLARE receipt jsonb; intent jsonb; payload jsonb=convert_from(NEW.body,'UTF8')::jsonb;
        BEGIN
          SELECT convert_from(o.result_bytes,'UTF8')::jsonb INTO receipt FROM cp6_main_owner_v1.operations o
            WHERE o.tenant_id=NEW.tenant_id AND o.owner=NEW.owner AND o.operation_id=NEW.operation_id AND o.state='COMMITTED'
              AND o.contract='Main.Plm.RequirementSet.commands.v1' AND o.actor_id::text=payload->>'actor' AND o.object_ids=ARRAY[NEW.set_id];
          IF receipt#>>'{Impact,HasDispatch}' IS DISTINCT FROM 'true' OR receipt#>>'{Impact,RequestId}' IS DISTINCT FROM NEW.operation_id::text
             OR receipt#>>'{Impact,Action}' IS DISTINCT FROM payload->>'action' OR payload->>'operationId' IS DISTINCT FROM NEW.operation_id::text
             OR payload#>>'{candidate,id}' IS DISTINCT FROM NEW.set_id::text OR payload#>>'{candidate,version}' IS DISTINCT FROM NEW.revision::text
             OR payload#>>'{candidate,digest}' IS DISTINCT FROM receipt->>'Digest' OR payload#>>'{candidate,owner}' IS DISTINCT FROM NEW.owner
             OR jsonb_typeof(payload->'intents') IS DISTINCT FROM 'array'
            THEN RAISE EXCEPTION 'REQUIREMENT_IMPACT_DISPATCH_ORIGINAL_REQUIRED'; END IF;
          FOR intent IN SELECT jsonb_array_elements(payload->'intents') LOOP
            IF intent#>>'{adoption,consumer,owner}'='Main.Plm.EngineeringIteration.v1' AND NOT EXISTS(
                SELECT FROM cp6_engineering_iteration_v1.withdrawal_inbox i WHERE i.tenant_id=NEW.tenant_id AND i.operation_id=NEW.operation_id
                AND i.iteration_id::text=intent#>>'{adoption,consumer,id}' AND convert_from(i.original,'UTF8')::jsonb->'intent'=intent)
              THEN RAISE EXCEPTION 'ITERATION_WITHDRAWAL_RECEIPT_REQUIRED'; END IF;
          END LOOP;
          RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER dispatch_original AFTER INSERT ON cp6_requirement_impact_v1.dispatches
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_requirement_impact_v1.dispatch_provenance();
        CREATE FUNCTION cp6_engineering_iteration_v1.withdrawal_provenance() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
        DECLARE received jsonb=convert_from(NEW.original,'UTF8')::jsonb; intent jsonb=received->'intent'; source jsonb;
        BEGIN
          SELECT convert_from(d.body,'UTF8')::jsonb INTO source FROM cp6_requirement_impact_v1.dispatches d
            WHERE d.tenant_id=NEW.tenant_id AND d.operation_id=NEW.operation_id;
          IF source->>'action' IS DISTINCT FROM 'PROPOSE_WITHDRAWAL' OR received->>'actor' IS DISTINCT FROM source->>'actor'
             OR intent#>>'{adoption,consumer,owner}' IS DISTINCT FROM 'Main.Plm.EngineeringIteration.v1'
             OR intent#>>'{adoption,consumer,id}' IS DISTINCT FROM NEW.iteration_id::text
             OR intent#>>'{adoption,consumer,version}' IS DISTINCT FROM NEW.iteration_revision::text
             OR NOT EXISTS(SELECT FROM jsonb_array_elements(source->'intents') AS listed(item) WHERE listed.item=intent)
            THEN RAISE EXCEPTION 'ITERATION_WITHDRAWAL_SOURCE_REQUIRED'; END IF;
          RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER withdrawal_original AFTER INSERT ON cp6_engineering_iteration_v1.withdrawal_inbox
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_engineering_iteration_v1.withdrawal_provenance();
        """);
    protected override void Down(MigrationBuilder migration)=>throw new NotSupportedException("需求影响交接保留原件，仅允许前滚迁移。");
}
