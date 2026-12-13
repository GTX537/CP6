using CP6.Core.Services.ErpIntegration;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.ErpIntegration;

[DbContext(typeof(ErpIntegrationContext))]
[Migration("20261212224500_CommercialIntakeV1")]
public sealed class CommercialIntakeV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE erp_integration.ic_generation_v1 (
            tenant_id uuid PRIMARY KEY, generation bigint NOT NULL CHECK(generation>0)
        );
        -- CRM_HO 是本表固定来源，法人只参与绑定，不参与根的唯一域。
        CREATE TABLE erp_integration.ic_handoff_v1 (
            tenant_id uuid NOT NULL, h uuid NOT NULL, authority text NOT NULL,
            legal text COLLATE "C" NOT NULL, account_id uuid NOT NULL, opportunity_id uuid NOT NULL,
            processing text NOT NULL CHECK(processing='ESTIMATE_AND_QUOTE'),
            first_digest text NOT NULL, binding_digest text NOT NULL, created_at timestamptz NOT NULL,
            PRIMARY KEY(tenant_id,h), UNIQUE(tenant_id,h,legal), UNIQUE(tenant_id,h,legal,binding_digest)
        );
        CREATE TABLE erp_integration.ic_inbox_v1 (
            tenant_id uuid NOT NULL, event_id uuid NOT NULL, h uuid NOT NULL, v bigint NOT NULL CHECK(v>0),
            route_version text COLLATE "C" NOT NULL, producer text NOT NULL CHECK(producer='CRM_HO'),
            contract text NOT NULL CHECK(contract='CRM-HO-OPP/1'), epoch text COLLATE "C" NOT NULL,
            legal text COLLATE "C" NOT NULL, body_hash text NOT NULL, intent_digest text NOT NULL,
            intent_id uuid NOT NULL, bound_digest text,
            FOREIGN KEY(tenant_id,h,legal,bound_digest) REFERENCES erp_integration.ic_handoff_v1(tenant_id,h,legal,binding_digest)
                DEFERRABLE INITIALLY DEFERRED,
            received_at timestamptz NOT NULL, original_cipher bytea NOT NULL,
            state text NOT NULL CHECK(state IN ('RECEIVED','WAITING_PREDECESSOR','DECIDED','CONFLICT','DEAD')),
            safe_code text, attempts integer NOT NULL DEFAULT 0 CHECK(attempts BETWEEN 0 AND 20),
            missing_from bigint, missing_to bigint, next_attempt timestamptz, lease_until timestamptz, lease_token uuid,
            CHECK((lease_token IS NULL)=(lease_until IS NULL)),
            CHECK((state IN ('CONFLICT','DEAD'))=(safe_code IS NOT NULL)),
            CHECK(CASE WHEN state IN ('WAITING_PREDECESSOR','DEAD') THEN
                v>1 AND missing_from IS NOT NULL AND missing_from BETWEEN 1 AND v-1
                AND missing_to IS NOT NULL AND missing_to=v-1
                AND CASE WHEN state='DEAD' THEN attempts=20 AND safe_code='PREDECESSOR_REVIEW_REQUIRED'
                        AND lease_until IS NULL AND next_attempt IS NULL
                    ELSE next_attempt IS NOT NULL AND (attempts<20 OR lease_until IS NOT NULL) END
                ELSE missing_from IS NULL AND missing_to IS NULL AND next_attempt IS NULL AND lease_until IS NULL END),
            -- 已核绑定的唯一原件同时供候选和详情使用。无根投递、运输别名和异义隔离不占原件位。
            candidate_state text GENERATED ALWAYS AS (CASE WHEN bound_digest IS NOT NULL THEN
                CASE WHEN state IN ('WAITING_PREDECESSOR','DEAD') THEN 'WAITING' ELSE state END END) STORED,
            CHECK(bound_digest IS NULL OR state<>'CONFLICT' OR safe_code='PREDECESSOR_CONFLICT'),
            PRIMARY KEY(tenant_id,route_version,producer,contract,epoch,event_id),
            -- HO Outbox 的原事件只能对应一条冻结路由。其他投递在隔离表按完整运输键留证。
            UNIQUE(tenant_id,event_id), UNIQUE(tenant_id,h,v,legal,event_id)
        );
        CREATE UNIQUE INDEX ic_bound_request_v1 ON erp_integration.ic_inbox_v1(tenant_id,h,v) WHERE bound_digest IS NOT NULL;
        CREATE UNIQUE INDEX ic_bound_intent_v1 ON erp_integration.ic_inbox_v1(tenant_id,intent_id) WHERE bound_digest IS NOT NULL;
        CREATE INDEX ic_inbox_work_v1 ON erp_integration.ic_inbox_v1(tenant_id,state,received_at,event_id);
        CREATE TABLE erp_integration.ic_quarantine_v1 (
            tenant_id uuid NOT NULL, event_id uuid NOT NULL, body_hash text NOT NULL, original_cipher bytea NOT NULL,
            code text NOT NULL, recorded_at timestamptz NOT NULL,
            route_version text COLLATE "C" NOT NULL, producer text NOT NULL CHECK(producer='CRM_HO'),
            contract text NOT NULL CHECK(contract='CRM-HO-OPP/1'), epoch text COLLATE "C" NOT NULL,
            h uuid NOT NULL, v bigint NOT NULL, legal text COLLATE "C" NOT NULL, intent_digest text NOT NULL,
            PRIMARY KEY(tenant_id,route_version,producer,contract,epoch,event_id,body_hash)
        );
        CREATE INDEX ic_quarantine_event_v1 ON erp_integration.ic_quarantine_v1(tenant_id,event_id);
        CREATE INDEX ic_quarantine_request_v1 ON erp_integration.ic_quarantine_v1(tenant_id,h,v,legal,intent_digest);
        CREATE TABLE erp_integration.ic_request_v1 (
            tenant_id uuid NOT NULL, h uuid NOT NULL, v bigint NOT NULL CHECK(v>0), legal text COLLATE "C" NOT NULL,
            event_id uuid NOT NULL, intent_id uuid NOT NULL, intent_digest text NOT NULL, semantic_digest text NOT NULL,
            received_at timestamptz NOT NULL, generation bigint NOT NULL CHECK(generation>0),
            PRIMARY KEY(tenant_id,h,v), UNIQUE(tenant_id,intent_id),
            FOREIGN KEY(tenant_id,h,legal) REFERENCES erp_integration.ic_handoff_v1(tenant_id,h,legal),
            FOREIGN KEY(tenant_id,h,v,legal,event_id) REFERENCES erp_integration.ic_inbox_v1(tenant_id,h,v,legal,event_id)
        );
        CREATE INDEX ic_candidate_v1 ON erp_integration.ic_inbox_v1(tenant_id,received_at DESC,h,v DESC)
            WHERE bound_digest IS NOT NULL;
        CREATE TABLE erp_integration.ic_slot_v1 (
            tenant_id uuid NOT NULL, h uuid NOT NULL, current_v bigint NOT NULL, slot_version bigint NOT NULL CHECK(slot_version>0),
            PRIMARY KEY(tenant_id,h),
            FOREIGN KEY(tenant_id,h,current_v) REFERENCES erp_integration.ic_request_v1(tenant_id,h,v)
        );
        CREATE TABLE erp_integration.ic_read_v1 (
            tenant_id uuid NOT NULL, read_id uuid NOT NULL, actor uuid NOT NULL, kind text NOT NULL CHECK(kind IN ('detail','context','cursor','cut')),
            expires_at timestamptz NOT NULL, full_cipher bytea NOT NULL, PRIMARY KEY(tenant_id,read_id)
        );
        CREATE TABLE erp_integration.ic_command_v1 (
            tenant_id uuid NOT NULL, operation_id uuid NOT NULL, actor uuid NOT NULL, h uuid NOT NULL, v bigint NOT NULL,
            -- 本域仅接受 USER 的 intake.decide，两个常量不另开可变列。
            execution_id uuid NOT NULL, key_version uuid NOT NULL, mac_cipher bytea NOT NULL,
            fingerprint text NOT NULL CHECK(fingerprint ~ '^[0-9a-f]{64}$'), execution_cipher bytea NOT NULL, started_at timestamptz NOT NULL,
            state text NOT NULL CHECK(state IN ('PREPARING','COMMITTED','ABORTED')), receipt_cipher bytea,
            CHECK((state='COMMITTED')=(receipt_cipher IS NOT NULL)),
            PRIMARY KEY(tenant_id,actor,operation_id), UNIQUE(tenant_id,h,v,actor,operation_id),
            UNIQUE(tenant_id,execution_id), UNIQUE(tenant_id,key_version),
            FOREIGN KEY(tenant_id,h,v) REFERENCES erp_integration.ic_request_v1
        );
        CREATE TABLE erp_integration.ic_decision_v1 (
            tenant_id uuid NOT NULL, h uuid NOT NULL, v bigint NOT NULL, operation_id uuid NOT NULL,
            outcome text NOT NULL CHECK(outcome IN ('ACCEPTED','NEEDS_INFO','REJECTED_FINAL')),
            receipt_id text NOT NULL, business_digest text NOT NULL, evidence_cipher bytea NOT NULL, recorded_at timestamptz NOT NULL, actor uuid NOT NULL,
            PRIMARY KEY(tenant_id,h,v), UNIQUE(tenant_id,receipt_id), UNIQUE(tenant_id,h,v,outcome),
            FOREIGN KEY(tenant_id,h,v,actor,operation_id) REFERENCES erp_integration.ic_command_v1(tenant_id,h,v,actor,operation_id)
        );
        CREATE TABLE erp_integration.ic_intake_v1 (
            tenant_id uuid NOT NULL, h uuid NOT NULL, v bigint NOT NULL, intake_id text NOT NULL, responsibility_group uuid NOT NULL,
            outcome text NOT NULL DEFAULT 'ACCEPTED' CHECK(outcome='ACCEPTED'), requirement_cipher bytea NOT NULL,
            PRIMARY KEY(tenant_id,h,v), UNIQUE(tenant_id,intake_id), UNIQUE(tenant_id,responsibility_group),
            FOREIGN KEY(tenant_id,h,v,outcome) REFERENCES erp_integration.ic_decision_v1(tenant_id,h,v,outcome)
        );
        -- 不可变的原结果同时是待投递原件，投递状态不得覆盖此历史。
        CREATE TABLE erp_integration.ic_result_v1 (
            tenant_id uuid NOT NULL, h uuid NOT NULL, v bigint NOT NULL, contract text COLLATE "C" NOT NULL
                CHECK(contract IN ('OPP-INTAKE/1','OPP-QUOTE/1','OPP-COMMERCIAL/1')),
            producer text COLLATE "C" NOT NULL, epoch text COLLATE "C" NOT NULL, business_key text COLLATE "C" NOT NULL,
            ordinal bigint NOT NULL CHECK(ordinal>0), event_id text COLLATE "C" NOT NULL,
            body_hash text NOT NULL, business_digest text NOT NULL, original_cipher bytea NOT NULL,
            PRIMARY KEY(tenant_id,producer,contract,epoch,event_id),
            UNIQUE(tenant_id,h,v,contract,business_key,producer,epoch,ordinal),
            UNIQUE(tenant_id,h,v,producer,contract,epoch,event_id),
            FOREIGN KEY(tenant_id,h,v) REFERENCES erp_integration.ic_decision_v1
        );
        CREATE UNIQUE INDEX ic_intake_stream_v1 ON erp_integration.ic_result_v1(tenant_id,h,v,ordinal) WHERE contract='OPP-INTAKE/1';
        CREATE TABLE erp_integration.ic_outbox_v1 (
            tenant_id uuid NOT NULL, h uuid NOT NULL, v bigint NOT NULL, producer text NOT NULL, contract text NOT NULL
                CHECK(contract='OPP-INTAKE/1'), epoch text NOT NULL, event_id text NOT NULL,
            created_at timestamptz NOT NULL, dispatched_at timestamptz, PRIMARY KEY(tenant_id,h,v),
            FOREIGN KEY(tenant_id,h,v,producer,contract,epoch,event_id) REFERENCES erp_integration.ic_result_v1(tenant_id,h,v,producer,contract,epoch,event_id)
        );
        -- 只允许向前记录处理进展，禁止借状态更新改写原请求或换绑原回执。
        CREATE FUNCTION erp_integration.ic_progress_v1() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF TG_OP='UPDATE' THEN
                IF TG_TABLE_NAME='ic_inbox_v1' THEN
                    IF (to_jsonb(NEW)-ARRAY['state','safe_code','attempts','missing_from','missing_to','next_attempt','lease_until','lease_token','bound_digest','candidate_state'])
                      =(to_jsonb(OLD)-ARRAY['state','safe_code','attempts','missing_from','missing_to','next_attempt','lease_until','lease_token','bound_digest','candidate_state'])
                        AND (NEW.bound_digest IS NOT DISTINCT FROM OLD.bound_digest OR
                            (OLD.bound_digest IS NULL AND OLD.state='WAITING_PREDECESSOR'
                             AND OLD.lease_token IS NOT NULL AND NEW.lease_token IS NULL))
                        AND ((OLD.state='RECEIVED' AND NEW.state='DECIDED' AND NEW.attempts=OLD.attempts)
                            OR (OLD.state='WAITING_PREDECESSOR' AND (
                                (NEW.state='WAITING_PREDECESSOR' AND NEW.attempts=OLD.attempts+1
                                  AND NEW.lease_token IS NOT NULL AND NEW.lease_token IS DISTINCT FROM OLD.lease_token
                                  AND NEW.next_attempt>=OLD.next_attempt AND NEW.missing_from=OLD.missing_from)
                                OR (OLD.lease_token IS NOT NULL AND NEW.lease_token IS NULL AND NEW.attempts=OLD.attempts
                                  AND (NEW.state IN ('RECEIVED','CONFLICT','DECIDED')
                                    OR (NEW.state IN ('WAITING_PREDECESSOR','DEAD') AND NEW.missing_from>=OLD.missing_from)))
                            )))
                    THEN RETURN NEW; END IF;
                ELSIF TG_TABLE_NAME='ic_command_v1' THEN
                    IF (to_jsonb(NEW)-'state'-'receipt_cipher')=(to_jsonb(OLD)-'state'-'receipt_cipher')
                        AND OLD.state='PREPARING' AND NEW.state IN ('ABORTED','COMMITTED')
                    THEN RETURN NEW; END IF;
                ELSIF TG_TABLE_NAME='ic_outbox_v1' THEN
                    IF (to_jsonb(NEW)-'dispatched_at')=(to_jsonb(OLD)-'dispatched_at')
                        AND OLD.dispatched_at IS NULL AND NEW.dispatched_at>=OLD.created_at
                    THEN RETURN NEW; END IF;
                ELSIF TG_TABLE_NAME='ic_slot_v1' THEN
                    IF NEW.tenant_id=OLD.tenant_id AND NEW.h=OLD.h AND NEW.current_v=OLD.current_v+1
                        AND NEW.slot_version=OLD.slot_version+1
                    THEN RETURN NEW; END IF;
                END IF;
            END IF;
            RAISE EXCEPTION 'IC_PROGRESS_INVALID' USING ERRCODE='23514';
        END $$;
        CREATE TRIGGER inbox_progress BEFORE UPDATE OR DELETE ON erp_integration.ic_inbox_v1
            FOR EACH ROW EXECUTE FUNCTION erp_integration.ic_progress_v1();
        CREATE TRIGGER command_progress BEFORE UPDATE OR DELETE ON erp_integration.ic_command_v1
            FOR EACH ROW EXECUTE FUNCTION erp_integration.ic_progress_v1();
        CREATE TRIGGER dispatch_progress BEFORE UPDATE OR DELETE ON erp_integration.ic_outbox_v1
            FOR EACH ROW EXECUTE FUNCTION erp_integration.ic_progress_v1();
        CREATE TRIGGER slot_progress BEFORE UPDATE OR DELETE ON erp_integration.ic_slot_v1
            FOR EACH ROW EXECUTE FUNCTION erp_integration.ic_progress_v1();
        CREATE FUNCTION erp_integration.ic_immutable_v1() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'IC_ORIGINAL_IMMUTABLE' USING ERRCODE='23514';
        END $$;
        DO $$
        DECLARE item text;
        BEGIN
          FOREACH item IN ARRAY ARRAY['ic_handoff_v1','ic_request_v1','ic_decision_v1','ic_intake_v1','ic_result_v1','ic_quarantine_v1']
          LOOP
            EXECUTE format('CREATE TRIGGER original_guard BEFORE UPDATE OR DELETE ON erp_integration.%I
              FOR EACH ROW EXECUTE FUNCTION erp_integration.ic_immutable_v1()',item);
          END LOOP;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("商业受理原件仅允许前滚迁移。");
}
