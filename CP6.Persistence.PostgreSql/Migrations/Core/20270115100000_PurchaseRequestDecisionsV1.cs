using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270115100000_PurchaseRequestDecisionsV1")]
public sealed class PurchaseRequestDecisionsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE cp6_main_owner_v1.pr_changes DROP CONSTRAINT pr_changes_kind_check,
          ADD CONSTRAINT pr_changes_kind_check CHECK(kind IN ('REVISE','SUBMIT','WITHDRAW','VOID_ROUND'));

        -- 一轮只承认一个实例和决定。事件重发可以换事件号，不能更换已绑定的决定。
        CREATE TABLE cp6_main_owner_v1.pr_decision_streams (
          tenant_id uuid NOT NULL, pr_id uuid NOT NULL, submission_id uuid NOT NULL, instance_id uuid NOT NULL,
          decision_id uuid NOT NULL, stream_id uuid NOT NULL, revision bigint NOT NULL, application_unit text NOT NULL,
          PRIMARY KEY(tenant_id,stream_id), UNIQUE(tenant_id,submission_id), UNIQUE(tenant_id,decision_id),
          UNIQUE(tenant_id,instance_id,revision,application_unit),
          UNIQUE(tenant_id,pr_id,submission_id,instance_id,decision_id,stream_id),
          FOREIGN KEY(tenant_id,pr_id,submission_id) REFERENCES cp6_main_owner_v1.pr_submissions(tenant_id,pr_id,submission_id));
        CREATE TABLE cp6_main_owner_v1.pr_decision_inbox (
          tenant_id uuid NOT NULL, event_id uuid NOT NULL, pr_id uuid NOT NULL, submission_id uuid NOT NULL,
          instance_id uuid NOT NULL, decision_id uuid NOT NULL, seq bigint NOT NULL CHECK(seq>0),
          inbox_id uuid NOT NULL, stream_id uuid NOT NULL, original bytea NOT NULL, received_at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,event_id), UNIQUE(tenant_id,inbox_id),
          FOREIGN KEY(tenant_id,pr_id,submission_id,instance_id,decision_id,stream_id)
            REFERENCES cp6_main_owner_v1.pr_decision_streams(tenant_id,pr_id,submission_id,instance_id,decision_id,stream_id));
        CREATE INDEX pr_decision_sequence ON cp6_main_owner_v1.pr_decision_inbox(tenant_id,stream_id,seq,received_at,event_id);
        CREATE TABLE cp6_main_owner_v1.pr_approval_quarantine (
          tenant_id uuid NOT NULL, pr_id uuid NOT NULL, event_id uuid NOT NULL, reason text NOT NULL,
          original bytea NOT NULL, recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(tenant_id,pr_id,event_id,reason), FOREIGN KEY(tenant_id,pr_id) REFERENCES cp6_main_owner_v1.pr_heads);

        -- 连续头是不可变链唯一末项。前驱键同时绑定编号、版本、状态和正文摘要。
        CREATE TABLE cp6_main_owner_v1.pr_application_receipts (
          tenant_id uuid NOT NULL, stream_id uuid NOT NULL, receipt_revision bigint NOT NULL CHECK(receipt_revision>0),
          receipt_id uuid NOT NULL, event_id uuid NOT NULL, pr_id uuid NOT NULL, revision bigint NOT NULL,
          decision text NOT NULL CHECK(decision IN ('APPROVED','REJECTED','WITHDRAWN')),
          application text NOT NULL CHECK(application IN ('BLOCKED','STALE','APPLIED','CONFLICT')),
          original bytea NOT NULL, body_hash bytea GENERATED ALWAYS AS (sha256(original)) STORED,
          previous_id uuid, previous_hash bytea,
          previous_revision bigint GENERATED ALWAYS AS (receipt_revision-1) STORED,
          previous_state text GENERATED ALWAYS AS ('BLOCKED'::text) STORED,
          PRIMARY KEY(tenant_id,stream_id,receipt_revision), UNIQUE(tenant_id,receipt_id), UNIQUE(tenant_id,event_id),
          UNIQUE(tenant_id,stream_id,receipt_revision,receipt_id,body_hash,application),
          CHECK((receipt_revision=1)=(previous_id IS NULL) AND (previous_id IS NULL)=(previous_hash IS NULL)),
          FOREIGN KEY(tenant_id,stream_id,previous_revision,previous_id,previous_hash,previous_state)
            REFERENCES cp6_main_owner_v1.pr_application_receipts(tenant_id,stream_id,receipt_revision,receipt_id,body_hash,application),
          FOREIGN KEY(tenant_id,stream_id) REFERENCES cp6_main_owner_v1.pr_decision_streams,
          FOREIGN KEY(tenant_id,pr_id,revision) REFERENCES cp6_main_owner_v1.pr_revisions,
          FOREIGN KEY(tenant_id,event_id) REFERENCES cp6_main_owner_v1.pr_outbox);
        CREATE UNIQUE INDEX pr_one_authorization ON cp6_main_owner_v1.pr_application_receipts(tenant_id,pr_id,revision)
          WHERE application='APPLIED' AND decision='APPROVED';
        CREATE TABLE cp6_main_owner_v1.pr_withdrawals (
          tenant_id uuid NOT NULL, pr_id uuid NOT NULL, submission_id uuid NOT NULL, command_id uuid NOT NULL,
          event_id uuid NOT NULL, oa_version text NOT NULL, original bytea NOT NULL,
          PRIMARY KEY(tenant_id,command_id), UNIQUE(tenant_id,submission_id), UNIQUE(tenant_id,event_id),
          FOREIGN KEY(tenant_id,pr_id,submission_id) REFERENCES cp6_main_owner_v1.pr_submissions(tenant_id,pr_id,submission_id),
          FOREIGN KEY(tenant_id,command_id) REFERENCES cp6_main_owner_v1.pr_changes,
          FOREIGN KEY(tenant_id,event_id) REFERENCES cp6_main_owner_v1.pr_outbox);
        DO $grants$
        DECLARE recipient record; tab text;
        BEGIN
          FOREACH tab IN ARRAY ARRAY['pr_decision_streams','pr_decision_inbox','pr_approval_quarantine',
              'pr_application_receipts','pr_withdrawals'] LOOP
            EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_main_owner_v1.%I
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',tab);
            EXECUTE format('REVOKE ALL ON cp6_main_owner_v1.%I FROM PUBLIC',tab);
          END LOOP;
          FOR recipient IN
            SELECT r.rolname,a.privilege_type AS mode FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE n.nspname='cp6_main_owner_v1' AND c.relname IN ('pr_submissions','pr_changes','operations','pr_outbox')
              AND a.privilege_type IN ('SELECT','INSERT') AND a.grantee<>c.relowner AND NOT r.rolsuper
            GROUP BY r.rolname,a.privilege_type HAVING count(DISTINCT c.relname)=4
          LOOP
            EXECUTE format('GRANT %s ON cp6_main_owner_v1.pr_decision_streams,cp6_main_owner_v1.pr_decision_inbox,
              cp6_main_owner_v1.pr_approval_quarantine,cp6_main_owner_v1.pr_application_receipts,
              cp6_main_owner_v1.pr_withdrawals TO %I',recipient.mode,recipient.rolname);
          END LOOP;
        END $grants$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("审批决定、应用回执和撤回原件只允许前滚。");
}
