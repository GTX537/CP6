using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261213140000_OaConnectorFailureRecoveryV1")]
public sealed class OaConnectorFailureRecoveryV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE cp6_oa_conn_v1.result_assessments (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, job_id uuid NOT NULL, id uuid NOT NULL,
            attempt integer NOT NULL, effect_knowledge text NOT NULL, retryability text NOT NULL, proof_ref text,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), assessed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,environment_id,job_id,attempt),
            UNIQUE(tenant_id,environment_id,job_id,id),
            UNIQUE(tenant_id,environment_id,job_id,id,effect_knowledge,retryability),
            FOREIGN KEY(tenant_id,environment_id,job_id,attempt) REFERENCES cp6_oa_conn_v1.dispatch_observations,
            CHECK(effect_knowledge IN ('UNKNOWN','EFFECT_OCCURRED','NO_EFFECT_PROVEN')),
            CHECK(retryability IN ('HOLD','DO_NOT_RETRY','RETRY_ALLOWED')),
            CHECK(effect_knowledge='NO_EFFECT_PROVEN' OR retryability='HOLD'),
            CHECK((effect_knowledge='UNKNOWN')=(proof_ref IS NULL)));
        CREATE TABLE cp6_oa_conn_v1.failure_retry_attempts (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, job_id uuid NOT NULL,
            assessment_id uuid NOT NULL, attempt integer NOT NULL CHECK(attempt>0),
            effect_knowledge text GENERATED ALWAYS AS ('NO_EFFECT_PROVEN') STORED,
            retryability text GENERATED ALWAYS AS ('RETRY_ALLOWED') STORED,
            authority_epoch bigint NOT NULL, authority_revision uuid NOT NULL,
            disclosure_decision text NOT NULL, owner_decision text,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), admitted_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,environment_id,job_id,attempt),
            UNIQUE(tenant_id,environment_id,job_id,assessment_id),
            FOREIGN KEY(tenant_id,environment_id,job_id,assessment_id,effect_knowledge,retryability)
                REFERENCES cp6_oa_conn_v1.result_assessments(tenant_id,environment_id,job_id,id,effect_knowledge,retryability));
        CREATE TABLE cp6_oa_conn_v1.terminal_failures (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, job_id uuid NOT NULL, id uuid NOT NULL,
            assessment_id uuid NOT NULL, reason text NOT NULL,
            effect_knowledge text GENERATED ALWAYS AS ('NO_EFFECT_PROVEN') STORED,
            retryability text GENERATED ALWAYS AS (CASE reason WHEN 'RELIABLE_REJECTION' THEN 'DO_NOT_RETRY' ELSE 'RETRY_ALLOWED' END) STORED,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,environment_id,job_id),
            UNIQUE(tenant_id,environment_id,job_id,id),
            FOREIGN KEY(tenant_id,environment_id,job_id,assessment_id,effect_knowledge,retryability)
                REFERENCES cp6_oa_conn_v1.result_assessments(tenant_id,environment_id,job_id,id,effect_knowledge,retryability),
            CHECK(reason IN ('RELIABLE_REJECTION','RETRIES_EXHAUSTED','RETRY_WINDOW_EXPIRED')));
        CREATE TABLE cp6_oa_conn_v1.failure_applications (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, job_id uuid NOT NULL, failure_id uuid NOT NULL,
            receipt_id uuid, state text NOT NULL, chosen_edge text, node_after text, attempt integer NOT NULL CHECK(attempt>0),
            authority_epoch bigint NOT NULL, authority_revision uuid NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), applied_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,environment_id,job_id),
            UNIQUE(tenant_id,environment_id,job_id,receipt_id),
            FOREIGN KEY(tenant_id,environment_id,job_id,failure_id)
                REFERENCES cp6_oa_conn_v1.terminal_failures(tenant_id,environment_id,job_id,id),
            CHECK(state IN ('APPLIED_ERROR_EDGE','APPLIED_SUSPENDED','STALE_TOKEN','INTEGRITY_HOLD')),
            CHECK((state='INTEGRITY_HOLD')=(receipt_id IS NULL)),
            CHECK((state='APPLIED_ERROR_EDGE')=(chosen_edge IS NOT NULL)));
        CREATE TABLE cp6_oa_conn_v1.failure_outbox (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, job_id uuid NOT NULL, receipt_id uuid NOT NULL,
            occurred_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,environment_id,job_id,receipt_id),
            FOREIGN KEY(tenant_id,environment_id,job_id,receipt_id)
                REFERENCES cp6_oa_conn_v1.failure_applications(tenant_id,environment_id,job_id,receipt_id));
        ALTER TABLE cp6_oa_conn_v1.failure_applications ADD CONSTRAINT failure_outbox_required
            FOREIGN KEY(tenant_id,environment_id,job_id,receipt_id) REFERENCES cp6_oa_conn_v1.failure_outbox
            DEFERRABLE INITIALLY DEFERRED;
        ALTER TABLE cp6_oa_conn_v1.result_quarantine DROP CONSTRAINT result_quarantine_reason_check;
        ALTER TABLE cp6_oa_conn_v1.result_quarantine ADD CONSTRAINT result_quarantine_reason_check
            CHECK(reason IN('RESULT_IDENTITY_MISMATCH','RESULT_SCHEMA_INVALID','RESULT_CONFLICT','RESULT_SIZE_INVALID',
                            'RESULT_CONFLICT_QUARANTINED'));
        CREATE INDEX connector_pending_recoveries ON cp6_oa_conn_v1.commands(tenant_id,environment_id,target,recorded_at DESC)
            WHERE operation='CONNECTOR_RECOVERY' AND receipt->>'outcome'='PENDING';

        CREATE OR REPLACE VIEW cp6_oa_conn_v1.pending_result_jobs WITH (security_invoker=true) AS
            WITH cut AS MATERIALIZED (SELECT pg_current_snapshot() AS snapshot, pg_current_xact_id_if_assigned() AS own),
            evidence AS (
            SELECT r.tenant_id,r.environment_id,r.job_id,r.received_at
            FROM cp6_oa_conn_v1.result_inbox r CROSS JOIN cut
            WHERE NOT EXISTS (
                SELECT FROM cp6_oa_conn_v1.result_applications a
                WHERE (a.tenant_id,a.environment_id,a.job_id)=(r.tenant_id,r.environment_id,r.job_id))
            AND NOT EXISTS (
                SELECT FROM cp6_oa_conn_v1.terminal_failures f
                WHERE (f.tenant_id,f.environment_id,f.job_id)=(r.tenant_id,r.environment_id,r.job_id)
                  AND f.writer_xid IS DISTINCT FROM cut.own AND pg_visible_in_snapshot(f.writer_xid,cut.snapshot))
            UNION ALL
            SELECT f.tenant_id,f.environment_id,f.job_id,f.recorded_at
            FROM cp6_oa_conn_v1.terminal_failures f CROSS JOIN cut
            WHERE f.writer_xid IS DISTINCT FROM cut.own AND pg_visible_in_snapshot(f.writer_xid,cut.snapshot)
              AND NOT EXISTS (
                SELECT FROM cp6_oa_conn_v1.failure_applications a
                WHERE (a.tenant_id,a.environment_id,a.job_id)=(f.tenant_id,f.environment_id,f.job_id)
                  AND a.writer_xid IS DISTINCT FROM cut.own AND pg_visible_in_snapshot(a.writer_xid,cut.snapshot))
            UNION ALL
            SELECT c.tenant_id,c.environment_id,c.target,c.recorded_at
            FROM cp6_oa_conn_v1.commands c
            JOIN public."Wf_ServiceJob" j ON j."TenantId"=c.tenant_id AND j."Id"=c.target
            WHERE c.operation='CONNECTOR_RECOVERY' AND c.receipt->>'outcome'='PENDING'
              AND c.receipt->>'recoveryKind' IN ('QUERY_ORIGINAL','RETRY_PROVEN_NO_EFFECT')
              AND c.receipt->'claimAttempt'=to_jsonb(j."AttemptCount"))
            SELECT tenant_id,environment_id,job_id,min(received_at) AS received_at
            FROM evidence GROUP BY tenant_id,environment_id,job_id;

        DO $acl$
        DECLARE pair record; grantee record;
        BEGIN
            FOR pair IN SELECT * FROM (VALUES
                ('result_assessments','dispatch_observations'),
                ('failure_retry_attempts','dispatch_admissions'),
                ('terminal_failures','result_applications'),
                ('failure_applications','result_applications'),
                ('failure_outbox','result_outbox')) AS tables(destination,source)
            LOOP
                EXECUTE format('CREATE TRIGGER failure_root BEFORE INSERT ON cp6_oa_conn_v1.%I
                    FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change()',pair.destination);
                EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_oa_conn_v1.%I
                    FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',pair.destination);
                EXECUTE format('REVOKE ALL ON cp6_oa_conn_v1.%I FROM PUBLIC',pair.destination);
                FOR grantee IN SELECT DISTINCT r.rolname FROM pg_catalog.pg_class c
                    CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
                    JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                    WHERE c.relnamespace='cp6_oa_conn_v1'::regnamespace AND c.relname=pair.destination AND r.oid<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_oa_conn_v1.%I FROM %I',pair.destination,grantee.rolname);
                END LOOP;
                FOR grantee IN SELECT DISTINCT r.rolname,a.privilege_type FROM pg_catalog.pg_class c
                    JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                    CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
                    JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                    WHERE n.nspname='cp6_oa_conn_v1' AND c.relname=pair.source AND r.oid<>c.relowner
                      AND a.privilege_type IN ('SELECT','INSERT')
                      AND (r.oid=n.nspowner OR EXISTS (
                        SELECT FROM pg_catalog.aclexplode(n.nspacl) s
                        WHERE s.grantee=r.oid AND s.privilege_type='USAGE'))
                LOOP
                    EXECUTE format('GRANT %s ON cp6_oa_conn_v1.%I TO %I',
                        grantee.privilege_type,pair.destination,grantee.rolname);
                END LOOP;
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("连接器终态失败和应用原件仅支持前滚。");
}
