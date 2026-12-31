using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270119100000_PurchaseRequestMovementsV1")]
public sealed class PurchaseRequestMovementsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL search_path=cp6_main_owner_v1,pg_catalog;
        ALTER TABLE pr_changes DROP CONSTRAINT pr_changes_kind_check,
          ADD CONSTRAINT pr_changes_kind_check CHECK(kind IN ('REVISE','SUBMIT','WITHDRAW','VOID_ROUND','RESTRUCTURE','CANCEL','CANCEL_LINE'));
        -- 旧分配不动。被替代的父只作历史，普通读取无需获得命令原文权限。
        ALTER TABLE pr_shares DROP CONSTRAINT pr_shares_state_check,
          ADD CONSTRAINT pr_shares_state_check CHECK(state IN ('FREE','PROTECTED','EXECUTED','UNKNOWN','RETURNED','BLOCKED','SUPERSEDED')),
          ADD UNIQUE(tenant_id,root_id,grant_id);
        CREATE TABLE pr_previews (
          tenant_id uuid NOT NULL, environment_id text NOT NULL, preview_id uuid NOT NULL, subject uuid NOT NULL,
          pr_id uuid NOT NULL, authorization_revision text NOT NULL, input_bytes bytea NOT NULL, output_bytes bytea NOT NULL,
          intent_digest jsonb NOT NULL, created_at timestamptz NOT NULL, expires_at timestamptz NOT NULL CHECK(expires_at>created_at),
          PRIMARY KEY(tenant_id,preview_id), FOREIGN KEY(tenant_id,environment_id) REFERENCES pr_installations(tenant_id,environment_id),
          FOREIGN KEY(tenant_id,pr_id) REFERENCES pr_heads);
        CREATE TABLE pr_preview_control (
          tenant_id uuid NOT NULL, preview_id uuid NOT NULL, consumed_by uuid,
          PRIMARY KEY(tenant_id,preview_id), UNIQUE(tenant_id,consumed_by),
          FOREIGN KEY(tenant_id,preview_id) REFERENCES pr_previews,
          FOREIGN KEY(tenant_id,consumed_by) REFERENCES pr_changes DEFERRABLE INITIALLY DEFERRED);
        CREATE TABLE pr_movement_heads (
          tenant_id uuid NOT NULL, command_id uuid NOT NULL, pr_id uuid NOT NULL, revision bigint NOT NULL,
          prior_revision bigint, prior_approval text, target_key text COLLATE "C", result jsonb, event_id uuid NOT NULL,
          PRIMARY KEY(tenant_id,command_id,pr_id), UNIQUE(tenant_id,command_id,target_key),
          FOREIGN KEY(tenant_id,command_id) REFERENCES pr_changes, FOREIGN KEY(tenant_id,event_id) REFERENCES pr_outbox,
          FOREIGN KEY(tenant_id,pr_id,revision) REFERENCES pr_revisions,
          FOREIGN KEY(tenant_id,pr_id,prior_revision) REFERENCES pr_revisions,
          CHECK((prior_revision IS NULL)=(prior_approval IS NULL)), CHECK((target_key IS NULL)=(result IS NULL)));
        CREATE UNIQUE INDEX pr_movement_revision ON pr_movement_heads(tenant_id,pr_id,revision)
          WHERE prior_revision IS NULL OR revision<>prior_revision;
        CREATE TABLE pr_lineage_edges (
          tenant_id uuid NOT NULL, command_id uuid NOT NULL, root_id uuid NOT NULL, parent_id uuid NOT NULL,
          child_id uuid NOT NULL CHECK(child_id<>parent_id), source_pr uuid NOT NULL, source_revision bigint NOT NULL,
          source_line uuid NOT NULL, target_pr uuid NOT NULL, target_revision bigint NOT NULL, target_line uuid NOT NULL,
          PRIMARY KEY(tenant_id,child_id), UNIQUE(tenant_id,command_id,parent_id,target_pr,target_line),
          FOREIGN KEY(tenant_id,root_id,parent_id) REFERENCES pr_shares(tenant_id,root_id,grant_id),
          FOREIGN KEY(tenant_id,root_id,child_id) REFERENCES pr_shares(tenant_id,root_id,grant_id),
          FOREIGN KEY(tenant_id,command_id,source_pr) REFERENCES pr_movement_heads,
          FOREIGN KEY(tenant_id,command_id,target_pr) REFERENCES pr_movement_heads,
          FOREIGN KEY(tenant_id,source_pr,source_revision,source_line,parent_id) REFERENCES pr_assignments,
          FOREIGN KEY(tenant_id,target_pr,target_revision,target_line,child_id) REFERENCES pr_assignments);
        CREATE INDEX pr_lineage_root ON pr_lineage_edges(tenant_id,root_id,parent_id);
        CREATE TABLE pr_cancel_work (
          tenant_id uuid NOT NULL, command_id uuid NOT NULL, pr_id uuid NOT NULL, revision bigint NOT NULL,
          prior_state text NOT NULL, prior_approval text NOT NULL, control_version bigint NOT NULL,
          plan_bytes bytea NOT NULL, PRIMARY KEY(tenant_id,command_id),
          FOREIGN KEY(tenant_id,pr_id,revision,command_id) REFERENCES pr_changes(tenant_id,pr_id,revision,command_id));
        CREATE TABLE pr_cancel_results (
          tenant_id uuid NOT NULL, command_id uuid NOT NULL, pr_id uuid NOT NULL, revision bigint NOT NULL,
          proof_bytes bytea NOT NULL, event_id uuid NOT NULL, PRIMARY KEY(tenant_id,command_id),
          FOREIGN KEY(tenant_id,command_id) REFERENCES pr_cancel_work, FOREIGN KEY(tenant_id,pr_id,revision) REFERENCES pr_revisions,
          FOREIGN KEY(tenant_id,event_id) REFERENCES pr_outbox);
        CREATE TABLE pr_returns (
          tenant_id uuid NOT NULL, grant_id uuid NOT NULL, command_id uuid NOT NULL, pr_id uuid NOT NULL,
          revision bigint NOT NULL, line_id uuid NOT NULL, evidence bytea NOT NULL,
          PRIMARY KEY(tenant_id,grant_id), FOREIGN KEY(tenant_id,command_id) REFERENCES pr_changes,
          FOREIGN KEY(tenant_id,pr_id,revision,line_id,grant_id) REFERENCES pr_assignments);
        DO $grants$
        DECLARE tab text; entry record; who record;
        BEGIN
          FOREACH tab IN ARRAY ARRAY['pr_previews','pr_preview_control','pr_movement_heads','pr_lineage_edges',
              'pr_cancel_work','pr_cancel_results','pr_returns'] LOOP
            IF tab<>'pr_preview_control' THEN
              EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_main_owner_v1.%I
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',tab);
            END IF;
            FOR who IN SELECT DISTINCT a.grantee,r.rolname FROM pg_class c
              CROSS JOIN LATERAL aclexplode(c.relacl) a LEFT JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.relnamespace='cp6_main_owner_v1'::regnamespace AND c.relname=tab AND a.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON cp6_main_owner_v1.%I FROM %s',tab,
                CASE WHEN who.grantee=0 THEN 'PUBLIC' ELSE quote_ident(who.rolname) END);
            END LOOP;
            FOR entry IN SELECT r.rolname,a.privilege_type AS mode FROM pg_class c
              CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.relnamespace='cp6_main_owner_v1'::regnamespace AND a.grantee<>c.relowner AND NOT r.rolsuper
                AND c.relname IN ('pr_changes','pr_shares','pr_assignments','pr_outbox','operations')
                AND a.privilege_type IN ('SELECT','INSERT')
              GROUP BY r.rolname,a.privilege_type HAVING count(DISTINCT c.relname)=5
            LOOP
              EXECUTE format('GRANT %s ON cp6_main_owner_v1.%I TO %I',entry.mode,tab,entry.rolname);
              IF tab='pr_preview_control' AND entry.mode='INSERT' THEN
                EXECUTE format('GRANT UPDATE(consumed_by) ON cp6_main_owner_v1.pr_preview_control TO %I',entry.rolname);
              END IF;
            END LOOP;
          END LOOP;
          -- 普通来源参与者只取得既有提交判定，不能借此读取收货表或命令原件。
          FOR entry IN SELECT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            JOIN pg_roles r ON r.oid=a.grantee
            WHERE c.relnamespace='cp6_main_owner_v1'::regnamespace AND a.grantee<>c.relowner AND NOT r.rolsuper
              AND r.rolname !~ '^pg_' AND c.relname IN
                ('pr_heads','pr_slots','pr_shares','pr_assignments','pr_claims','pr_lines','pr_revisions','operations')
              AND a.privilege_type='SELECT'
            GROUP BY r.rolname HAVING count(DISTINCT c.relname)=8
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_pur_gr_v1 TO %I',entry.rolname);
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_pur_gr_v1.committed_tuple(pg_catalog.xid) TO %I',entry.rolname);
          END LOOP;
        END $grants$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("拆合、审批失效和返还原件只允许前滚。");
}
