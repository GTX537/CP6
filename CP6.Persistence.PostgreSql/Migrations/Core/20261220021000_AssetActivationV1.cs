using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220021000_AssetActivationV1")]
public sealed class AssetActivationV1 : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql(AssetPermissionSeedV1.Sql);
        migration.Sql(Assets);
        migration.Sql(OwnerTables);
        migration.Sql(OwnerAccess);
        migration.Sql(ReceiptOwners.Replace("'Finance GL'", "'Finance GL','Main Finance','Finance Asset'", StringComparison.Ordinal));
        migration.Sql(Route.Replace("'Main.Wms.LocationRuleProposal.v1'", "'Main.Wms.LocationRuleProposal.v1','Main Finance','Finance Asset'", StringComparison.Ordinal));
        const string marker = "    ELSE";
        migration.Sql(Complete.Insert(Complete.IndexOf(marker, StringComparison.Ordinal), BudgetSource + "\n" + AssetSource + "\n"));
    }

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("固定资产原件仅支持前滚。");

    private const string Assets = """
        CREATE SCHEMA cp6_fin_asset_v1;
        CREATE FUNCTION cp6_fin_asset_v1.runtime_tenant() RETURNS uuid
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,pg_temp
            AS $$ SELECT cp6_fin_ar_source_v1.runtime_tenant() $$;
        CREATE TABLE cp6_fin_asset_v1.writers (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, mode text NOT NULL CHECK(mode IN ('CONTROLLED','PAUSED')),
            revision uuid NOT NULL DEFAULT gen_random_uuid(),
            PRIMARY KEY (tenant_id,ledger_id), FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers
        );
        CREATE TRIGGER writer_gate BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_fin_asset_v1.writers
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TABLE cp6_fin_asset_v1.roots (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, kind text NOT NULL CHECK(kind IN ('category','card')),
            code text NOT NULL CHECK(length(btrim(code)) BETWEEN 1 AND 128), category_id uuid,
            CHECK ((kind='card')=(category_id IS NOT NULL)),
            PRIMARY KEY(tenant_id,ledger_id,id), UNIQUE(tenant_id,ledger_id,kind,code),
            FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_asset_v1.writers,
            FOREIGN KEY(tenant_id,ledger_id,category_id) REFERENCES cp6_fin_asset_v1.roots
        );
        CREATE TABLE cp6_fin_asset_v1.revisions (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, root_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
            maker_id uuid NOT NULL, rv uuid NOT NULL DEFAULT gen_random_uuid(), body text NOT NULL,
            state text NOT NULL CHECK (state IN ('DRAFT','SUBMITTED','PUBLISHED','RETIRED','IN_USE','FULLY_DEPRECIATED','REJECTED','WITHDRAWN','STALE')),
            submission_id uuid, receipt_id uuid, at_time timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,ledger_id,root_id,revision), UNIQUE(tenant_id,ledger_id,rv),
            FOREIGN KEY(tenant_id,ledger_id,root_id) REFERENCES cp6_fin_asset_v1.roots
        );
        CREATE TABLE cp6_fin_asset_v1.tree_versions (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, tree_revision bigint NOT NULL CHECK(tree_revision>0),
            root_id uuid NOT NULL, revision bigint NOT NULL, parent_id uuid, retired boolean NOT NULL,
            PRIMARY KEY(tenant_id,ledger_id,tree_revision), CHECK(parent_id IS DISTINCT FROM root_id),
            FOREIGN KEY(tenant_id,ledger_id,root_id,revision) REFERENCES cp6_fin_asset_v1.revisions,
            FOREIGN KEY(tenant_id,ledger_id,parent_id) REFERENCES cp6_fin_asset_v1.roots
        );
        -- 原始证据在原 Owner 日志中。仅由获授权的资料提供方维护当前头，资产服务无签发权。
        CREATE TABLE cp6_fin_asset_v1.source_heads (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, locator text NOT NULL, owner text NOT NULL,
            operation_id uuid NOT NULL, version bigint NOT NULL CHECK(version>0), digest text NOT NULL CHECK(digest ~ '^[0-9a-f]{64}$'),
            valid_dates daterange NOT NULL CHECK(NOT isempty(valid_dates)), expires_at timestamptz NOT NULL, enabled boolean NOT NULL,
            PRIMARY KEY(tenant_id,ledger_id,locator), FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_asset_v1.writers,
            FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations(tenant_id,owner,operation_id)
        );
        CREATE TRIGGER asset_basis_gate BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_fin_asset_v1.source_heads
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TABLE cp6_fin_asset_v1.activations (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, root_id uuid NOT NULL, revision bigint NOT NULL,
            id uuid NOT NULL, submission_id uuid NOT NULL, decision_id uuid NOT NULL, receipt_id uuid NOT NULL,
            registration text NOT NULL CHECK(registration IN ('NEW_REGISTER','OPENING_IMPORT')),
            start_period uuid NOT NULL, basis text NOT NULL, master_receipts text NOT NULL,
            PRIMARY KEY(tenant_id,ledger_id,root_id), UNIQUE(tenant_id,ledger_id,root_id,id), UNIQUE(tenant_id,ledger_id,receipt_id),
            FOREIGN KEY(tenant_id,ledger_id,root_id,revision) REFERENCES cp6_fin_asset_v1.revisions
        );
        CREATE TABLE cp6_fin_asset_v1.balance_facts (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, root_id uuid NOT NULL, activation_id uuid NOT NULL,
            sequence bigint NOT NULL CHECK(sequence=1), kind text NOT NULL CHECK(kind='OPENING'),
            currency text NOT NULL CHECK(currency ~ '^[A-Z]{3}$'), original numeric(28,8) NOT NULL CHECK(original>0),
            residual numeric(28,8) NOT NULL CHECK(residual>=0), accumulated numeric(28,8) NOT NULL CHECK(accumulated>=0),
            net numeric(28,8) GENERATED ALWAYS AS (original-accumulated) STORED,
            fulfilled integer NOT NULL CHECK(fulfilled>=0), last_period uuid, workload numeric(28,8) CHECK(workload>=0),
            CHECK(accumulated+residual<=original),
            PRIMARY KEY(tenant_id,ledger_id,root_id,sequence), UNIQUE(tenant_id,ledger_id,root_id,activation_id),
            FOREIGN KEY(tenant_id,ledger_id,root_id,activation_id) REFERENCES cp6_fin_asset_v1.activations(tenant_id,ledger_id,root_id,id)
        );
        ALTER TABLE cp6_fin_asset_v1.activations ADD FOREIGN KEY(tenant_id,ledger_id,root_id,id)
            REFERENCES cp6_fin_asset_v1.balance_facts(tenant_id,ledger_id,root_id,activation_id) DEFERRABLE INITIALLY DEFERRED;
        CREATE TABLE cp6_fin_asset_v1.outbox (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, root_id uuid NOT NULL, revision bigint NOT NULL,
            operation_id uuid NOT NULL, owner text NOT NULL, event_kind text NOT NULL, payload bytea NOT NULL,
            PRIMARY KEY(tenant_id,ledger_id,id), UNIQUE(tenant_id,owner,operation_id),
            FOREIGN KEY(tenant_id,ledger_id,root_id,revision) REFERENCES cp6_fin_asset_v1.revisions,
            FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations(tenant_id,owner,operation_id)
        );
        """;

    private const string ReceiptOwners = """
        ALTER TABLE cp6_approval_receipt_v2.registrations DROP CONSTRAINT registrations_owner_check;
        ALTER TABLE cp6_approval_receipt_v2.registrations ADD CONSTRAINT registrations_owner_check CHECK (owner IN
            ('Main.Wms.ToolDisposition.v1','Main.Plm.ControlledDocument.v1','Main.Plm.RequirementSet.v1',
             'Main.Plm.EngineeringIteration.v1','Main.Wms.LocationRuleProposal.v1','Finance GL'));
        ALTER TABLE cp6_approval_receipt_v2.subject_grants DROP CONSTRAINT subject_grants_owner_check;
        ALTER TABLE cp6_approval_receipt_v2.subject_grants ADD CONSTRAINT subject_grants_owner_check CHECK (owner IN
            ('Main.Wms.ToolDisposition.v1','Main.Plm.ControlledDocument.v1','Main.Plm.RequirementSet.v1',
             'Main.Plm.EngineeringIteration.v1','Main.Wms.LocationRuleProposal.v1','Finance GL'));
        """;

    private const string Route = """
        CREATE OR REPLACE FUNCTION cp6_approval_delivery_v2.validate() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
        DECLARE r jsonb; BEGIN
          r=NEW.route_json::jsonb;
          IF (r->>'environment') IS DISTINCT FROM NEW.environment_id::text OR (r->>'tenant') IS DISTINCT FROM NEW.tenant_id::text
            OR coalesce(r->>'consumerOwner','') NOT IN ('Main.Wms.ToolDisposition.v1','Main.Plm.ControlledDocument.v1','Main.Plm.RequirementSet.v1','Main.Plm.EngineeringIteration.v1','Main.Wms.LocationRuleProposal.v1')
            OR NOT EXISTS(SELECT FROM cp6_approval_decision_v2.outbox o WHERE o.environment_id=NEW.environment_id
              AND o.tenant_id=NEW.tenant_id AND o.id=NEW.outbox_id AND o.consumer_owner=r->>'consumerOwner')
            OR NEW.route_hash<>encode(sha256(convert_to(NEW.route_json,'UTF8')),'hex') THEN
            RAISE EXCEPTION 'DECISION_DELIVERY_ROUTE_INVALID'; END IF;
          IF TG_OP='INSERT' THEN
            IF NEW.epoch<>1 OR NEW.state<>'OUTCOME_UNKNOWN' THEN RAISE EXCEPTION 'DECISION_DELIVERY_CLAIM_REQUIRED'; END IF;
          ELSE
            IF (NEW.environment_id,NEW.tenant_id,NEW.outbox_id) IS DISTINCT FROM (OLD.environment_id,OLD.tenant_id,OLD.outbox_id)
              OR OLD.state IN('RECEIVED','CONFLICT') THEN RAISE EXCEPTION 'DECISION_DELIVERY_ORIGINAL_IMMUTABLE'; END IF;
            IF (NEW.route_json::jsonb-'version') IS DISTINCT FROM (OLD.route_json::jsonb-'version') THEN
              RAISE EXCEPTION 'DECISION_DELIVERY_ROUTE_IDENTITY_CHANGED'; END IF;
            IF NEW.epoch<>OLD.epoch THEN
              IF NEW.epoch<>OLD.epoch+1 OR NEW.state<>'OUTCOME_UNKNOWN' OR OLD.lease_until>clock_timestamp() OR NEW.lease_token=OLD.lease_token THEN
                RAISE EXCEPTION 'DECISION_DELIVERY_LEASE_INVALID'; END IF;
            ELSIF NEW.lease_token<>OLD.lease_token OR NEW.route_json<>OLD.route_json OR NEW.registration_revision<>OLD.registration_revision OR NEW.subject_revision<>OLD.subject_revision THEN
              RAISE EXCEPTION 'DECISION_DELIVERY_LEASE_INVALID';
            END IF;
          END IF; RETURN NEW;
        END $$;
        """;

    private const string BudgetSource = """
            ELSIF s.owner='Main Finance' THEN
              SELECT EXISTS(SELECT FROM cp6_budget_approval_application_v1.receipts g JOIN cp6_budget_approval_fact_v1.facts f
                     USING (environment_id,tenant_id,stream_id,submission_id)
                WHERE g.environment_id=i.environment_id AND g.tenant_id=i.tenant_id
                  AND g.id=i.receipt_id AND g.event_id=i.event_id AND g.stream_id=i.stream_id AND g.revision=i.revision
                  AND g.previous_id IS NOT DISTINCT FROM i.previous_id AND g.submission_id=i.submission_id
                  AND f.decision_id=s.decision_id AND g.payload=i.payload AND g.payload_hash=i.payload_hash
                  AND cp6_budget_approval_v1.is_committed(f.xmin) AND cp6_budget_approval_v1.is_committed(g.xmin)) INTO native_source;
        """;

    private const string Complete = """
        CREATE OR REPLACE FUNCTION cp6_approval_receipt_v2.complete() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
        DECLARE s cp6_approval_receipt_v2.streams; i cp6_approval_receipt_v2.inbox;p jsonb;sid uuid; native_source boolean; BEGIN
          IF TG_TABLE_NAME='streams' THEN sid=NEW.id; ELSE sid=NEW.stream_id; END IF;
          SELECT * INTO s FROM cp6_approval_receipt_v2.streams WHERE environment_id=NEW.environment_id AND tenant_id=NEW.tenant_id AND id=sid;
          IF s.id IS NULL OR s.highest_revision<>(SELECT coalesce(max(revision),0) FROM cp6_approval_receipt_v2.history WHERE environment_id=s.environment_id AND tenant_id=s.tenant_id AND stream_id=s.id)
            OR (s.highest_revision>0 AND NOT EXISTS(SELECT FROM cp6_approval_receipt_v2.history WHERE environment_id=s.environment_id AND tenant_id=s.tenant_id AND stream_id=s.id AND revision=s.highest_revision AND receipt_id=s.latest_receipt_id)) THEN
            RAISE EXCEPTION 'RECEIPT_PROJECTION_INCOMPLETE'; END IF;
          -- 每次只检查本次插入的原件。
          IF TG_TABLE_NAME='inbox' THEN
            SELECT * INTO i FROM cp6_approval_receipt_v2.inbox WHERE environment_id=s.environment_id AND tenant_id=s.tenant_id AND event_id=NEW.event_id;
            p=convert_from(i.payload,'UTF8')::jsonb;
            IF s.owner='Finance GL' THEN
              SELECT EXISTS(SELECT FROM cp6_gl_approval_application_v1.receipts g JOIN cp6_gl_approval_fact_v1.facts f
                     USING (environment_id,tenant_id,stream_id,submission_id)
                WHERE g.environment_id=i.environment_id AND g.tenant_id=i.tenant_id
                  AND g.id=i.receipt_id AND g.event_id=i.event_id AND g.stream_id=i.stream_id AND g.revision=i.revision
                  AND g.previous_id IS NOT DISTINCT FROM i.previous_id AND g.submission_id=i.submission_id
                  AND f.decision_id=s.decision_id AND g.payload=i.payload AND g.payload_hash=i.payload_hash
                  AND cp6_gl_approval_v1.is_committed(g.xmin)) INTO native_source;
            ELSE
              SELECT EXISTS(SELECT FROM (
                SELECT environment_id,tenant_id,id,event_id,stream_id,revision,previous_id,submission_id,decision_id,payload,payload_hash
                  FROM cp6_tool_application_v2.receipts WHERE s.owner='Main.Wms.ToolDisposition.v1'
                UNION ALL
                SELECT environment_id,tenant_id,id,event_id,stream_id,revision,previous_id,submission_id,decision_id,payload,payload_hash
                  FROM cp6_document_review_application_v1.receipts WHERE s.owner='Main.Plm.ControlledDocument.v1'
                UNION ALL
                SELECT environment_id,tenant_id,id,event_id,stream_id,revision,previous_id,submission_id,decision_id,payload,payload_hash
                  FROM cp6_requirement_set_review_application_v1.receipts WHERE s.owner='Main.Plm.RequirementSet.v1'
                UNION ALL
                SELECT environment_id,tenant_id,id,event_id,stream_id,revision,previous_id,submission_id,decision_id,payload,payload_hash
                  FROM cp6_iteration_review_application_v1.receipts WHERE s.owner='Main.Plm.EngineeringIteration.v1'
                UNION ALL
                SELECT environment_id,tenant_id,id,event_id,stream_id,revision,previous_id,submission_id,decision_id,payload,payload_hash
                  FROM cp6_location_rule_review_application_v1.receipts WHERE s.owner='Main.Wms.LocationRuleProposal.v1'
              ) r WHERE r.environment_id=i.environment_id AND r.tenant_id=i.tenant_id
              AND r.id=i.receipt_id AND r.event_id=i.event_id AND r.stream_id=i.stream_id AND r.revision=i.revision AND r.previous_id IS NOT DISTINCT FROM i.previous_id
              AND r.submission_id=i.submission_id AND r.decision_id=s.decision_id AND r.payload=i.payload AND r.payload_hash=i.payload_hash) INTO native_source;
            END IF;
            IF NOT native_source
              OR p->>'instanceId' IS DISTINCT FROM s.instance_id::text OR p->>'producerOwner' IS DISTINCT FROM s.owner
              OR p->'subject'->>'businessRevision' IS DISTINCT FROM s.subject_revision
              OR (CASE s.owner WHEN 'Finance GL' THEN p->>'action' WHEN 'Main.Plm.EngineeringIteration.v1' THEN 'PLM_ITER_REVIEW_DECISION'
                  ELSE p->'subject'->>'subjectId' END) IS DISTINCT FROM s.application_unit_id
              OR i.submission_id<>s.submission_id THEN RAISE EXCEPTION 'RECEIPT_NATIVE_SOURCE_REQUIRED'; END IF;
            IF i.revision<=s.highest_revision THEN
              IF NOT EXISTS(SELECT FROM cp6_approval_receipt_v2.history h WHERE h.environment_id=i.environment_id AND h.tenant_id=i.tenant_id
                AND h.stream_id=i.stream_id AND h.revision=i.revision AND h.receipt_id=i.receipt_id AND h.event_id=i.event_id) THEN RAISE EXCEPTION 'RECEIPT_HISTORY_REQUIRED'; END IF;
            ELSIF NOT EXISTS(SELECT FROM cp6_approval_receipt_v2.gaps g WHERE g.environment_id=i.environment_id AND g.tenant_id=i.tenant_id
              AND g.stream_id=i.stream_id AND NOT g.completed AND g.target_revision>=i.revision) THEN RAISE EXCEPTION 'RECEIPT_GAP_WORK_REQUIRED'; END IF;
          END IF;
          IF EXISTS(SELECT FROM cp6_approval_receipt_v2.gaps g WHERE g.environment_id=s.environment_id AND g.tenant_id=s.tenant_id AND g.stream_id=s.id
            AND g.completed IS DISTINCT FROM (g.target_revision<=s.highest_revision)) THEN RAISE EXCEPTION 'RECEIPT_GAP_STATE_INVALID'; END IF;
          RETURN NULL;
        END $$;
        """;

    private const string AssetSource = """
            ELSIF s.owner='Finance Asset' THEN
              SELECT EXISTS(SELECT FROM cp6_asset_approval_application_v1.receipts g JOIN cp6_asset_approval_fact_v1.facts f
                     USING (environment_id,tenant_id,stream_id,submission_id)
                WHERE g.environment_id=i.environment_id AND g.tenant_id=i.tenant_id
                  AND g.id=i.receipt_id AND g.event_id=i.event_id AND g.stream_id=i.stream_id AND g.revision=i.revision
                  AND g.previous_id IS NOT DISTINCT FROM i.previous_id AND g.submission_id=i.submission_id
                  AND f.decision_id=s.decision_id AND g.payload=i.payload AND g.payload_hash=i.payload_hash
                  AND cp6_asset_approval_v1.is_committed(f.xmin) AND cp6_asset_approval_v1.is_committed(g.xmin)) INTO native_source;
        """;

    private const string OwnerTables = """
        CREATE SCHEMA cp6_asset_approval_v1;
        CREATE SCHEMA cp6_asset_approval_fact_v1;
        CREATE SCHEMA cp6_asset_approval_application_v1;
        CREATE SCHEMA cp6_asset_approval_receipt_delivery_v1;
        CREATE SCHEMA cp6_asset_approval_withdraw_delivery_v1;

        CREATE TABLE cp6_asset_approval_v1.policies (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, ledger_id uuid NOT NULL,
            subject_kind text NOT NULL CHECK (subject_kind IN ('CATEGORY_RELEASE','ACTIVATE')),
            id text NOT NULL, version text NOT NULL, owner text NOT NULL DEFAULT 'FinancePolicy', payload bytea NOT NULL, digest text NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,ledger_id,subject_kind,id,version),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
            CHECK (digest=encode(sha256(payload),'hex'))
        );
        CREATE TABLE cp6_asset_approval_v1.policy_heads (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, ledger_id uuid NOT NULL,
            subject_kind text NOT NULL, id text NOT NULL, version text NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,ledger_id,subject_kind),
            FOREIGN KEY (environment_id,tenant_id,ledger_id,subject_kind,id,version) REFERENCES cp6_asset_approval_v1.policies
        );
        CREATE TABLE cp6_asset_approval_v1.submissions (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, id uuid NOT NULL,
            ledger_id uuid NOT NULL, root_id uuid NOT NULL, version_id uuid NOT NULL, revision bigint NOT NULL,
            subject_kind text NOT NULL, policy_id text NOT NULL, policy_version text NOT NULL,
            mode text NOT NULL CHECK (mode IN ('REAL','DEMO')),
            payload bytea NOT NULL, payload_digest text NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,id), UNIQUE (tenant_id,ledger_id,version_id,revision),
            UNIQUE (tenant_id,ledger_id,root_id,id), CHECK (version_id=root_id),
            FOREIGN KEY (tenant_id,ledger_id,version_id,revision) REFERENCES cp6_fin_asset_v1.revisions,
            FOREIGN KEY (tenant_id,ledger_id,root_id) REFERENCES cp6_fin_asset_v1.roots,
            FOREIGN KEY (environment_id,tenant_id,ledger_id,subject_kind,policy_id,policy_version) REFERENCES cp6_asset_approval_v1.policies,
            CHECK (payload_digest=encode(sha256(payload),'hex'))
        );
        ALTER TABLE cp6_fin_asset_v1.revisions ADD FOREIGN KEY (tenant_id,ledger_id,root_id,submission_id)
            REFERENCES cp6_asset_approval_v1.submissions(tenant_id,ledger_id,root_id,id) DEFERRABLE INITIALLY DEFERRED;
        CREATE TABLE cp6_asset_approval_v1.outbox (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, id uuid NOT NULL,
            submission_id uuid NOT NULL, subject_kind text NOT NULL,
            payload bytea NOT NULL, payload_digest text NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,id), UNIQUE (environment_id,tenant_id,submission_id),
            FOREIGN KEY (environment_id,tenant_id,submission_id) REFERENCES cp6_asset_approval_v1.submissions,
            CHECK (subject_kind IN ('CATEGORY_RELEASE','ACTIVATE')),
            CHECK (payload_digest=encode(sha256(payload),'hex'))
        );
        CREATE TABLE cp6_asset_approval_v1.delivery (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, outbox_id uuid NOT NULL,
            state text NOT NULL CHECK (state IN ('OUTCOME_UNKNOWN','BLOCKED','CONFLICT','RECEIVED','DUPLICATE_OF')),
            epoch bigint NOT NULL CHECK (epoch>0), lease_token uuid NOT NULL, lease_until timestamptz NOT NULL,
            next_attempt timestamptz NOT NULL, route_hash text NOT NULL, route_json text NOT NULL,
            registration_revision uuid NOT NULL, error_code text, ack_json text,
            PRIMARY KEY (environment_id,tenant_id,outbox_id),
            FOREIGN KEY (environment_id,tenant_id,outbox_id) REFERENCES cp6_asset_approval_v1.outbox,
            CHECK ((state IN ('RECEIVED','DUPLICATE_OF'))=(ack_json IS NOT NULL))
        );
        CREATE TABLE cp6_asset_approval_v1.delivery_attempts (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, outbox_id uuid NOT NULL, epoch bigint NOT NULL,
            lease_token uuid NOT NULL, route_json text NOT NULL, registration_revision uuid NOT NULL, started_at timestamptz NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,outbox_id,epoch),
            UNIQUE (environment_id,tenant_id,outbox_id,epoch,lease_token),
            FOREIGN KEY (environment_id,tenant_id,outbox_id) REFERENCES cp6_asset_approval_v1.delivery
        );
        ALTER TABLE cp6_asset_approval_v1.delivery ADD FOREIGN KEY (environment_id,tenant_id,outbox_id,epoch,lease_token)
            REFERENCES cp6_asset_approval_v1.delivery_attempts (environment_id,tenant_id,outbox_id,epoch,lease_token)
            DEFERRABLE INITIALLY DEFERRED;
        CREATE TABLE cp6_asset_approval_v1.delivery_results (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, outbox_id uuid NOT NULL, epoch bigint NOT NULL,
            lease_token uuid NOT NULL, state text NOT NULL, error_code text, ack_json text, recorded_at timestamptz NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,outbox_id,epoch),
            FOREIGN KEY (environment_id,tenant_id,outbox_id,epoch,lease_token)
                REFERENCES cp6_asset_approval_v1.delivery_attempts (environment_id,tenant_id,outbox_id,epoch,lease_token)
        );

        CREATE TABLE cp6_asset_approval_v1.withdrawals (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, submission_id uuid NOT NULL,
            command_id uuid NOT NULL, previous_command_id uuid, actor_id uuid NOT NULL,
            payload bytea NOT NULL, digest text NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,command_id), UNIQUE (environment_id,tenant_id,submission_id),
            FOREIGN KEY (environment_id,tenant_id,submission_id) REFERENCES cp6_asset_approval_v1.submissions,
            CHECK (previous_command_id IS NULL), CHECK (digest=encode(sha256(payload),'hex'))
        );
        CREATE TABLE cp6_asset_approval_v1.withdraw_outbox (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, id uuid NOT NULL, command_id uuid NOT NULL,
            submission_id uuid NOT NULL, payload bytea NOT NULL, digest text NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,id), UNIQUE (environment_id,tenant_id,command_id),
            FOREIGN KEY (environment_id,tenant_id,command_id) REFERENCES cp6_asset_approval_v1.withdrawals,
            CHECK (digest=encode(sha256(payload),'hex'))
        );
        CREATE TABLE cp6_asset_approval_withdraw_delivery_v1.delivery (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, outbox_id uuid NOT NULL,
            state text NOT NULL CHECK (state IN ('OUTCOME_UNKNOWN','BLOCKED','CONFLICT','WITHDRAWN','TERMINAL_CONFLICT')),
            epoch bigint NOT NULL CHECK(epoch>0), lease_token uuid NOT NULL, lease_until timestamptz NOT NULL,
            next_attempt timestamptz NOT NULL, route_hash text NOT NULL, route_json text NOT NULL,
            registration_revision uuid NOT NULL, subject_revision uuid NOT NULL, error_code text, ack_json text,
            PRIMARY KEY (environment_id,tenant_id,outbox_id),
            FOREIGN KEY (environment_id,tenant_id,outbox_id) REFERENCES cp6_asset_approval_v1.withdraw_outbox
        );
        CREATE TABLE cp6_asset_approval_withdraw_delivery_v1.attempts (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, outbox_id uuid NOT NULL, epoch bigint NOT NULL,
            lease_token uuid NOT NULL, route_json text NOT NULL, registration_revision uuid NOT NULL, subject_revision uuid NOT NULL,
            authority_json text NOT NULL, started_at timestamptz NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,outbox_id,epoch), UNIQUE (environment_id,tenant_id,outbox_id,epoch,lease_token),
            FOREIGN KEY (environment_id,tenant_id,outbox_id) REFERENCES cp6_asset_approval_withdraw_delivery_v1.delivery
        );
        ALTER TABLE cp6_asset_approval_withdraw_delivery_v1.delivery ADD FOREIGN KEY (environment_id,tenant_id,outbox_id,epoch,lease_token)
            REFERENCES cp6_asset_approval_withdraw_delivery_v1.attempts(environment_id,tenant_id,outbox_id,epoch,lease_token) DEFERRABLE INITIALLY DEFERRED;
        CREATE TABLE cp6_asset_approval_withdraw_delivery_v1.results (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, outbox_id uuid NOT NULL, epoch bigint NOT NULL,
            lease_token uuid NOT NULL, state text NOT NULL, error_code text, ack_json text, recorded_at timestamptz NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,outbox_id,epoch),
            FOREIGN KEY (environment_id,tenant_id,outbox_id,epoch,lease_token)
                REFERENCES cp6_asset_approval_withdraw_delivery_v1.attempts(environment_id,tenant_id,outbox_id,epoch,lease_token)
        );

        CREATE TABLE cp6_asset_approval_fact_v1.registrations (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, principal_id uuid NOT NULL, revision uuid NOT NULL,
            enabled boolean NOT NULL, can_receive boolean NOT NULL, can_query boolean NOT NULL,
            evidence_mode text NOT NULL CHECK (evidence_mode IN ('REAL','DEMO')),
            PRIMARY KEY (environment_id,tenant_id,principal_id)
        );
        CREATE TABLE cp6_asset_approval_fact_v1.subject_grants (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, principal_id uuid NOT NULL, submission_id uuid NOT NULL,
            revision uuid NOT NULL, enabled boolean NOT NULL, can_receive boolean NOT NULL, can_query boolean NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,principal_id,submission_id),
            FOREIGN KEY (environment_id,tenant_id,principal_id) REFERENCES cp6_asset_approval_fact_v1.registrations,
            FOREIGN KEY (environment_id,tenant_id,submission_id) REFERENCES cp6_asset_approval_v1.submissions
        );
        CREATE TABLE cp6_asset_approval_fact_v1.inbox (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, event_id uuid NOT NULL, id uuid NOT NULL,
            submission_id uuid NOT NULL, principal_id uuid NOT NULL,
            raw bytea NOT NULL, raw_hash text NOT NULL, audit_json text NOT NULL, received_at timestamptz NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,event_id), UNIQUE (environment_id,tenant_id,id),
            FOREIGN KEY (environment_id,tenant_id,submission_id) REFERENCES cp6_asset_approval_v1.submissions,
            CHECK (raw_hash=encode(sha256(raw),'hex'))
        );
        CREATE TABLE cp6_asset_approval_fact_v1.facts (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, decision_id uuid NOT NULL,
            instance_id uuid NOT NULL, submission_id uuid NOT NULL, source_event_id uuid NOT NULL, stream_id uuid NOT NULL,
            payload bytea NOT NULL, payload_hash text NOT NULL, core_hash text NOT NULL, source_evidence_hash text NOT NULL,
            disposition text NOT NULL CHECK (disposition IN ('RECORDED','STALE')),
            PRIMARY KEY (environment_id,tenant_id,decision_id), UNIQUE (environment_id,tenant_id,instance_id),
            UNIQUE (environment_id,tenant_id,submission_id), UNIQUE (environment_id,tenant_id,stream_id),
            UNIQUE (environment_id,tenant_id,stream_id,submission_id),
            FOREIGN KEY (environment_id,tenant_id,submission_id) REFERENCES cp6_asset_approval_v1.submissions,
            CHECK (payload_hash=encode(sha256(payload),'hex')), CHECK (source_evidence_hash ~ '^[0-9a-f]{64}$')
        );
        CREATE TABLE cp6_asset_approval_fact_v1.acknowledgements (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, event_id uuid NOT NULL,
            status int NOT NULL CHECK (status IN (200,202,409)), body text NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,event_id),
            FOREIGN KEY (environment_id,tenant_id,event_id) REFERENCES cp6_asset_approval_fact_v1.inbox
        );
        CREATE TABLE cp6_asset_approval_fact_v1.conflicts (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, event_id uuid NOT NULL,
            submission_id uuid NOT NULL, raw bytea NOT NULL, raw_hash text NOT NULL, code text NOT NULL,
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (environment_id,tenant_id,event_id,raw_hash),
            FOREIGN KEY (environment_id,tenant_id,submission_id) REFERENCES cp6_asset_approval_v1.submissions,
            CHECK (raw_hash=encode(sha256(raw),'hex'))
        );
        CREATE TABLE cp6_asset_approval_application_v1.receipts (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, id uuid NOT NULL, event_id uuid NOT NULL,
            submission_id uuid NOT NULL, stream_id uuid NOT NULL, revision bigint NOT NULL CHECK (revision>0), previous_id uuid,
            previous_revision bigint GENERATED ALWAYS AS (CASE WHEN revision>1 THEN revision-1 ELSE NULL END) STORED,
            payload bytea NOT NULL, payload_hash text NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,id), UNIQUE (environment_id,tenant_id,event_id),
            UNIQUE (environment_id,tenant_id,id,event_id),
            UNIQUE (environment_id,tenant_id,stream_id,revision), UNIQUE (environment_id,tenant_id,stream_id,revision,id),
            FOREIGN KEY (environment_id,tenant_id,stream_id,submission_id)
                REFERENCES cp6_asset_approval_fact_v1.facts(environment_id,tenant_id,stream_id,submission_id),
            FOREIGN KEY (environment_id,tenant_id,stream_id,previous_revision,previous_id)
                REFERENCES cp6_asset_approval_application_v1.receipts(environment_id,tenant_id,stream_id,revision,id),
            CHECK ((revision=1)=(previous_id IS NULL)), CHECK (payload_hash=encode(sha256(payload),'hex'))
        );
        CREATE TABLE cp6_asset_approval_application_v1.outbox (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, event_id uuid NOT NULL, receipt_id uuid NOT NULL,
            payload bytea NOT NULL, payload_hash text NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,event_id),
            FOREIGN KEY (environment_id,tenant_id,receipt_id,event_id)
                REFERENCES cp6_asset_approval_application_v1.receipts(environment_id,tenant_id,id,event_id),
            CHECK (payload_hash=encode(sha256(payload),'hex'))
        );

        CREATE TABLE cp6_asset_approval_receipt_delivery_v1.delivery (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, outbox_id uuid NOT NULL,
            state text NOT NULL CHECK (state IN ('OUTCOME_UNKNOWN','PENDING_GAP','BLOCKED','CONFLICT','RECORDED')),
            epoch bigint NOT NULL CHECK(epoch>0), lease_token uuid NOT NULL, lease_until timestamptz NOT NULL,
            next_attempt timestamptz NOT NULL, route_hash text NOT NULL, route_json text NOT NULL,
            registration_revision uuid NOT NULL, subject_revision uuid NOT NULL, error_code text, ack_json text,
            PRIMARY KEY (environment_id,tenant_id,outbox_id),
            FOREIGN KEY (environment_id,tenant_id,outbox_id) REFERENCES cp6_asset_approval_application_v1.outbox,
            CHECK (state NOT IN ('RECORDED','PENDING_GAP') OR ack_json IS NOT NULL)
        );
        CREATE TABLE cp6_asset_approval_receipt_delivery_v1.attempts (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, outbox_id uuid NOT NULL, epoch bigint NOT NULL,
            lease_token uuid NOT NULL, route_json text NOT NULL, registration_revision uuid NOT NULL, subject_revision uuid NOT NULL,
            authority_json text NOT NULL, started_at timestamptz NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,outbox_id,epoch), UNIQUE (environment_id,tenant_id,outbox_id,epoch,lease_token),
            FOREIGN KEY (environment_id,tenant_id,outbox_id) REFERENCES cp6_asset_approval_receipt_delivery_v1.delivery
        );
        ALTER TABLE cp6_asset_approval_receipt_delivery_v1.delivery ADD FOREIGN KEY (environment_id,tenant_id,outbox_id,epoch,lease_token)
            REFERENCES cp6_asset_approval_receipt_delivery_v1.attempts(environment_id,tenant_id,outbox_id,epoch,lease_token) DEFERRABLE INITIALLY DEFERRED;
        CREATE TABLE cp6_asset_approval_receipt_delivery_v1.results (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, outbox_id uuid NOT NULL, epoch bigint NOT NULL,
            lease_token uuid NOT NULL, state text NOT NULL, error_code text, ack_json text, recorded_at timestamptz NOT NULL,
            PRIMARY KEY (environment_id,tenant_id,outbox_id,epoch),
            FOREIGN KEY (environment_id,tenant_id,outbox_id,epoch,lease_token)
                REFERENCES cp6_asset_approval_receipt_delivery_v1.attempts(environment_id,tenant_id,outbox_id,epoch,lease_token)
        );

        CREATE FUNCTION cp6_fin_asset_v1.pin_writer(t uuid, l uuid) RETURNS uuid
            LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
            DECLARE stamp uuid;
            BEGIN
                IF t IS DISTINCT FROM coalesce(cp6_fin_asset_v1.runtime_tenant(),t) THEN RETURN NULL; END IF;
                SELECT revision INTO stamp FROM cp6_fin_asset_v1.writers
                  WHERE tenant_id=t AND ledger_id=l AND mode='CONTROLLED' FOR UPDATE;
                RETURN stamp;
            END $$;
        CREATE FUNCTION cp6_asset_approval_v1.registered(requested uuid) RETURNS boolean
        LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $registered$
        BEGIN
            IF requested IS NULL OR requested <> coalesce(cp6_fin_asset_v1.runtime_tenant(),requested) THEN
                RAISE EXCEPTION 'ASSET_SCOPE_UNPROVEN';
            END IF;
            LOCK TABLE cp6_fin_asset_v1.writers IN SHARE MODE;
            RETURN EXISTS(SELECT FROM cp6_fin_asset_v1.writers WHERE tenant_id=requested)
                OR EXISTS(SELECT FROM cp6_fin_asset_v1.roots WHERE tenant_id=requested);
        END $registered$;
        CREATE FUNCTION cp6_asset_approval_v1.delivery_ready() RETURNS boolean LANGUAGE sql STABLE
          SET search_path=pg_catalog,pg_temp AS $$
            SELECT pg_catalog.to_regclass('cp6_asset_approval_v1.delivery_results') IS NOT NULL
        $$;
        CREATE FUNCTION cp6_asset_approval_v1.is_committed(row_xid xid) RETURNS boolean LANGUAGE sql STABLE
          SET search_path=pg_catalog,pg_temp AS $$
            SELECT CASE WHEN root IS NULL OR row_xid::text::bigint<3 THEN true ELSE
                pg_xact_status(greatest(3,root + mod(row_xid::text::bigint - mod(root,4294967296) + 6442450944,4294967296)
                  - 2147483648)::text::xid8) IS DISTINCT FROM 'in progress' END
            FROM (SELECT pg_current_xact_id_if_assigned()::text::bigint AS root) ids
        $$;
        CREATE FUNCTION cp6_asset_approval_application_v1.ready() RETURNS boolean LANGUAGE sql STABLE
          SET search_path=pg_catalog,pg_temp AS $$
            SELECT pg_catalog.to_regclass('cp6_asset_approval_application_v1.receipts') IS NOT NULL
        $$;
        CREATE FUNCTION cp6_asset_approval_receipt_delivery_v1.ready() RETURNS boolean LANGUAGE sql STABLE
          SET search_path=pg_catalog,pg_temp AS $$
            SELECT pg_catalog.to_regclass('cp6_asset_approval_receipt_delivery_v1.results') IS NOT NULL
        $$;
        CREATE FUNCTION cp6_asset_approval_withdraw_delivery_v1.ready() RETURNS boolean LANGUAGE sql STABLE
          SET search_path=pg_catalog,pg_temp AS $$
            SELECT pg_catalog.to_regclass('cp6_asset_approval_withdraw_delivery_v1.results') IS NOT NULL
        $$;

        """;

    private const string OwnerAccess = """
        DO $acl$
        DECLARE target record; holder record;
        BEGIN
            FOR target IN SELECT oid,nspname,nspowner,nspacl FROM pg_namespace WHERE nspname IN
                ('cp6_fin_asset_v1','cp6_asset_approval_v1','cp6_asset_approval_fact_v1','cp6_asset_approval_application_v1',
                 'cp6_asset_approval_receipt_delivery_v1','cp6_asset_approval_withdraw_delivery_v1')
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA %I FROM PUBLIC',target.nspname);
                FOR holder IN SELECT DISTINCT r.rolname FROM aclexplode(target.nspacl) a JOIN pg_roles r ON r.oid=a.grantee
                              WHERE a.grantee<>target.nspowner
                LOOP
                    EXECUTE format('REVOKE ALL ON SCHEMA %I FROM %I',target.nspname,holder.rolname);
                END LOOP;
            END LOOP;
            FOR target IN SELECT * FROM (VALUES
                ('cp6_fin_asset_v1','writers','cp6_main_owner_v1.operations',false),
                ('cp6_fin_asset_v1','roots','cp6_main_owner_v1.operations',false),
                ('cp6_fin_asset_v1','revisions','cp6_main_owner_v1.operations',false),
                ('cp6_fin_asset_v1','tree_versions','cp6_main_owner_v1.operations',false),
                ('cp6_fin_asset_v1','source_heads','cp6_main_owner_v1.operations',false),
                ('cp6_fin_asset_v1','activations','cp6_main_owner_v1.operations',false),
                ('cp6_fin_asset_v1','balance_facts','cp6_main_owner_v1.operations',false),
                ('cp6_fin_asset_v1','outbox','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_v1','policies','cp6_approval_binding_v2.registrations',false),
                ('cp6_asset_approval_v1','policy_heads','cp6_approval_binding_v2.registrations',true),
                ('cp6_asset_approval_v1','submissions','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_v1','outbox','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_v1','delivery','cp6_tool_approval_v1.delivery',true),
                ('cp6_asset_approval_v1','delivery_attempts','cp6_approval_intake_v2.commands',false),
                ('cp6_asset_approval_v1','delivery_results','cp6_approval_intake_v2.commands',false),
                ('cp6_asset_approval_v1','withdrawals','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_v1','withdraw_outbox','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_withdraw_delivery_v1','delivery','cp6_tool_withdrawal_delivery_v1.delivery',true),
                ('cp6_asset_approval_withdraw_delivery_v1','attempts','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_withdraw_delivery_v1','results','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_fact_v1','registrations','cp6_approval_receipt_v2.registrations',true),
                ('cp6_asset_approval_fact_v1','subject_grants','cp6_approval_receipt_v2.subject_grants',true),
                ('cp6_asset_approval_fact_v1','inbox','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_fact_v1','facts','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_fact_v1','acknowledgements','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_fact_v1','conflicts','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_application_v1','receipts','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_application_v1','outbox','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_receipt_delivery_v1','delivery','cp6_tool_application_delivery_v2.delivery',true),
                ('cp6_asset_approval_receipt_delivery_v1','attempts','cp6_main_owner_v1.operations',false),
                ('cp6_asset_approval_receipt_delivery_v1','results','cp6_main_owner_v1.operations',false)
            ) AS t(ns,name,original,mutable)
            LOOP
                EXECUTE format('REVOKE ALL ON %I.%I FROM PUBLIC',target.ns,target.name);
                FOR holder IN SELECT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee WHERE c.oid=format('%I.%I',target.ns,target.name)::regclass AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON %I.%I FROM %I',target.ns,target.name,holder.rolname);
                END LOOP;
                FOR holder IN SELECT r.rolname,a.privilege_type FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                    CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=target.original::regclass AND (a.privilege_type='SELECT' OR
                        (a.privilege_type='INSERT' OR target.mutable AND a.privilege_type='UPDATE') AND target.name NOT IN ('writers','source_heads'))
                      AND NOT EXISTS (
                          SELECT FROM unnest(ARRAY['public."Fin_AssetCategory"'::regclass,'cp6_main_owner_v1.operations'::regclass]) needed
                          WHERE NOT EXISTS (SELECT FROM pg_class x JOIN pg_namespace xn ON xn.oid=x.relnamespace
                            CROSS JOIN LATERAL aclexplode(x.relacl) xa
                            WHERE x.oid=needed AND xa.grantee=a.grantee AND xa.privilege_type='SELECT'
                              AND EXISTS (SELECT FROM aclexplode(coalesce(xn.nspacl,acldefault('n',xn.nspowner))) xu
                                  WHERE xu.grantee IN (0,a.grantee) AND xu.privilege_type='USAGE')))
                      AND EXISTS (SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) u
                                  WHERE u.grantee IN (0,a.grantee) AND u.privilege_type='USAGE')
                      AND EXISTS (SELECT FROM pg_class v JOIN pg_namespace vn ON vn.oid=v.relnamespace
                          CROSS JOIN LATERAL aclexplode(coalesce(v.relacl,acldefault('r',v.relowner))) va
                          WHERE v.oid='public."Fin_AssetCard"'::regclass AND va.grantee=a.grantee AND va.privilege_type='SELECT'
                            AND EXISTS (SELECT FROM aclexplode(coalesce(vn.nspacl,acldefault('n',vn.nspowner))) vu
                                        WHERE vu.grantee IN (0,a.grantee) AND vu.privilege_type='USAGE'))
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA %I TO %I',target.ns,holder.rolname);
                    EXECUTE format('GRANT %s ON %I.%I TO %I',holder.privilege_type,target.ns,target.name,holder.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE %I.%I ENABLE ROW LEVEL SECURITY',target.ns,target.name);
                EXECUTE format('CREATE POLICY asset_tenant_scope ON %I.%I
                    USING (tenant_id=coalesce((SELECT cp6_fin_asset_v1.runtime_tenant()),tenant_id))',target.ns,target.name);
            END LOOP;
            FOR target IN SELECT * FROM (VALUES ('cp6_fin_asset_v1','runtime_tenant','','roots'),
                                               ('cp6_fin_asset_v1','pin_writer','uuid,uuid','writers'),
                                               ('cp6_asset_approval_v1','delivery_ready','','delivery_results'),
                                               ('cp6_asset_approval_v1','is_committed','xid','submissions'),
                                               ('cp6_asset_approval_application_v1','ready','','receipts'),
                                               ('cp6_asset_approval_receipt_delivery_v1','ready','','results'),
                                               ('cp6_asset_approval_withdraw_delivery_v1','ready','','results')) AS t(ns,fn,args,original)
            LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION %I.%I(%s) FROM PUBLIC',target.ns,target.fn,target.args);
                FOR holder IN SELECT DISTINCT r.rolname FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                    JOIN pg_roles r ON r.oid=a.grantee WHERE p.oid=to_regprocedure(format('%I.%I(%s)',target.ns,target.fn,target.args)) AND a.grantee<>p.proowner
                LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION %I.%I(%s) FROM %I',target.ns,target.fn,target.args,holder.rolname);
                END LOOP;
                FOR holder IN SELECT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee WHERE c.oid=to_regclass(format('%I.%I',target.ns,target.original))
                    AND a.privilege_type='SELECT'
                LOOP
                    EXECUTE format('GRANT EXECUTE ON FUNCTION %I.%I(%s) TO %I',target.ns,target.fn,target.args,holder.rolname);
                END LOOP;
            END LOOP;
            REVOKE ALL ON FUNCTION cp6_asset_approval_v1.registered(uuid) FROM PUBLIC;
            FOR holder IN SELECT DISTINCT r.rolname FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE p.oid='cp6_asset_approval_v1.registered(uuid)'::regprocedure
                AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION cp6_asset_approval_v1.registered(uuid) FROM %I',holder.rolname);
            END LOOP;
            FOR holder IN SELECT DISTINCT r.rolname FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
                WHERE c.oid IN ('public."Fin_AssetCategory"'::regclass,'public."Fin_AssetCard"'::regclass)
                  AND a.privilege_type='SELECT'
                  AND EXISTS (SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) u
                              WHERE u.grantee IN (0,a.grantee) AND u.privilege_type='USAGE')
            LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA cp6_asset_approval_v1 TO %I',holder.rolname);
                EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_asset_approval_v1.registered(uuid) TO %I',holder.rolname);
            END LOOP;
        END $acl$;
        """;
}
