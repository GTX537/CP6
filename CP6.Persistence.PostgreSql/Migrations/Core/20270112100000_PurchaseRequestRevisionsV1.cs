using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270112100000_PurchaseRequestRevisionsV1")]
public sealed class PurchaseRequestRevisionsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE cp6_main_owner_v1.pr_heads
          ADD COLUMN control_version bigint NOT NULL DEFAULT 1 CHECK(control_version>0),
          ADD COLUMN approval_round bigint NOT NULL DEFAULT 0 CHECK(approval_round>=0),
          ADD COLUMN last_submission uuid;

        CREATE TABLE cp6_main_owner_v1.pr_changes (
          tenant_id uuid NOT NULL, command_id uuid NOT NULL, subject uuid NOT NULL, pr_id uuid NOT NULL,
          revision bigint NOT NULL, kind text NOT NULL CHECK(kind IN ('REVISE','SUBMIT')),
          request_bytes bytea NOT NULL, recorded_at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,command_id), UNIQUE(tenant_id,pr_id,revision,command_id),
          FOREIGN KEY(tenant_id,pr_id,revision) REFERENCES cp6_main_owner_v1.pr_revisions);
        CREATE UNIQUE INDEX pr_revision_origin ON cp6_main_owner_v1.pr_changes(tenant_id,pr_id,revision) WHERE kind='REVISE';

        -- 活动轮只有头上 SUBMITTED 所指的一份，旧轮与原文始终不可改。
        CREATE TABLE cp6_main_owner_v1.pr_submissions (
          tenant_id uuid NOT NULL, pr_id uuid NOT NULL, revision bigint NOT NULL, round_no bigint NOT NULL CHECK(round_no>0),
          submission_id uuid NOT NULL, replaces uuid, command_id uuid NOT NULL, event_id uuid NOT NULL,
          original bytea NOT NULL, eligibility bytea NOT NULL, application_unit text NOT NULL, action text NOT NULL,
          PRIMARY KEY(tenant_id,submission_id), UNIQUE(tenant_id,pr_id,submission_id),
          UNIQUE(tenant_id,pr_id,round_no), UNIQUE(tenant_id,command_id), UNIQUE(tenant_id,event_id),
          CHECK ((round_no=1)=(replaces IS NULL) AND replaces IS DISTINCT FROM submission_id),
          FOREIGN KEY(tenant_id,pr_id,replaces) REFERENCES cp6_main_owner_v1.pr_submissions(tenant_id,pr_id,submission_id),
          FOREIGN KEY(tenant_id,pr_id,revision,command_id) REFERENCES cp6_main_owner_v1.pr_changes(tenant_id,pr_id,revision,command_id),
          FOREIGN KEY(tenant_id,event_id) REFERENCES cp6_main_owner_v1.pr_outbox);
        ALTER TABLE cp6_main_owner_v1.pr_heads ADD CONSTRAINT pr_last_submission
          FOREIGN KEY(tenant_id,pr_id,last_submission) REFERENCES cp6_main_owner_v1.pr_submissions(tenant_id,pr_id,submission_id);
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_main_owner_v1.pr_changes
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_main_owner_v1.pr_submissions
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
        REVOKE ALL ON cp6_main_owner_v1.pr_changes,cp6_main_owner_v1.pr_submissions FROM PUBLIC;

        DO $grants$
        DECLARE recipient record;
        BEGIN
          FOR recipient IN
            SELECT r.rolname, a.privilege_type AS mode,
              bool_or(c.relname='pr_outbox') AS delivery
            FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE n.nspname='cp6_main_owner_v1' AND c.relname IN ('pr_slots','operations','pr_heads','pr_revisions','pr_outbox')
              AND a.privilege_type IN ('SELECT','INSERT') AND a.grantee<>c.relowner AND NOT r.rolsuper
            GROUP BY r.rolname,a.privilege_type
            HAVING count(DISTINCT c.relname) FILTER (WHERE c.relname<>'pr_outbox')=4
          LOOP
            EXECUTE format('GRANT %s ON cp6_main_owner_v1.pr_changes TO %I',recipient.mode,recipient.rolname);
            IF recipient.delivery THEN
              EXECUTE format('GRANT %s ON cp6_main_owner_v1.pr_submissions TO %I',recipient.mode,recipient.rolname);
            END IF;
            IF recipient.mode='INSERT' THEN
              -- 根不可变，列授权只用于 FOR UPDATE。不可变触发器仍拒绝实际更新。
              EXECUTE format('GRANT UPDATE(root_id) ON cp6_main_owner_v1.pr_roots TO %I',recipient.rolname);
              EXECUTE format('GRANT UPDATE(version) ON cp6_main_owner_v1.pr_shares TO %I',recipient.rolname);
              EXECUTE format('GRANT UPDATE(business_revision,control_version,approval,document_state) ON cp6_main_owner_v1.pr_heads TO %I',recipient.rolname);
              IF recipient.delivery THEN
                EXECUTE format('GRANT UPDATE(approval_round,last_submission) ON cp6_main_owner_v1.pr_heads TO %I',recipient.rolname);
              END IF;
            END IF;
          END LOOP;
        END $grants$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("采购修订、审批提交及命令原件只允许前滚。");
}
