using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261206140000_GlSourceApplicationV1")]
public sealed class GlSourceApplicationV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_fin_journal_v1;

        CREATE TABLE cp6_fin_journal_v1.events (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL,
            producer text COLLATE "C" NOT NULL, fact_id text COLLATE "C" NOT NULL, line_id text COLLATE "C" NOT NULL,
            event_type text COLLATE "C" NOT NULL, source_version text COLLATE "C" NOT NULL,
            policy_digest text COLLATE "C" NOT NULL CHECK (policy_digest ~ '^[0-9a-f]{64}$'),
            generation bigint NOT NULL CHECK (generation > 0),
            predecessor_id uuid, original bytea NOT NULL,
            period_id uuid NOT NULL, business_date date NOT NULL,
            created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,ledger_id,id),
            UNIQUE (tenant_id,ledger_id,producer,fact_id,line_id,event_type,source_version,policy_digest),
            UNIQUE (tenant_id,ledger_id,producer,fact_id,line_id,event_type,generation),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
            FOREIGN KEY (tenant_id,ledger_id,predecessor_id) REFERENCES cp6_fin_journal_v1.events
        );

        CREATE TABLE cp6_fin_journal_v1.inbox (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, producer text COLLATE "C" NOT NULL,
            transport_id uuid NOT NULL, actor_id uuid NOT NULL,
            digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
            original bytea NOT NULL, received_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,ledger_id,producer,transport_id),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers
        );
        CREATE TABLE cp6_fin_journal_v1.receipts (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, producer text COLLATE "C" NOT NULL,
            transport_id uuid NOT NULL, event_id uuid NOT NULL, canonical_id uuid,
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,ledger_id,id),
            UNIQUE (tenant_id,ledger_id,producer,transport_id),
            UNIQUE (tenant_id,ledger_id,event_id,id),
            FOREIGN KEY (tenant_id,ledger_id,producer,transport_id) REFERENCES cp6_fin_journal_v1.inbox,
            FOREIGN KEY (tenant_id,ledger_id,event_id) REFERENCES cp6_fin_journal_v1.events,
            FOREIGN KEY (tenant_id,ledger_id,event_id,canonical_id)
                REFERENCES cp6_fin_journal_v1.receipts(tenant_id,ledger_id,event_id,id),
            CHECK (canonical_id IS DISTINCT FROM id)
        );
        CREATE UNIQUE INDEX gl_canonical_receipt ON cp6_fin_journal_v1.receipts(tenant_id,ledger_id,event_id)
            WHERE canonical_id IS NULL;

        CREATE TABLE cp6_fin_journal_v1.source_conflicts (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, producer text COLLATE "C" NOT NULL,
            transport_id uuid NOT NULL, actor_id uuid NOT NULL, event_id uuid,
            digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
            kind text NOT NULL CHECK (kind IN ('SOURCE_EVENT_CONFLICT','SOURCE_CONTENT_CONFLICT')),
            original bytea NOT NULL, recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,ledger_id,producer,transport_id,digest),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
            FOREIGN KEY (tenant_id,ledger_id,event_id) REFERENCES cp6_fin_journal_v1.events
        );

        CREATE TABLE cp6_fin_journal_v1.plans (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, event_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision > 0), original bytea NOT NULL,
            digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
            state text NOT NULL CHECK (state IN ('UNRESOLVED','READY','NO_ACCOUNTING_EFFECT')),
            PRIMARY KEY (tenant_id,ledger_id,event_id,revision),
            FOREIGN KEY (tenant_id,ledger_id,event_id) REFERENCES cp6_fin_journal_v1.events
        );
        CREATE TABLE cp6_fin_journal_v1.legs (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, event_id uuid NOT NULL,
            leg_key text COLLATE "C" NOT NULL, journal_id uuid NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,event_id,leg_key),
            UNIQUE (tenant_id,journal_id), UNIQUE (tenant_id,ledger_id,journal_id),
            UNIQUE (tenant_id,ledger_id,event_id,journal_id),
            FOREIGN KEY (tenant_id,ledger_id,event_id) REFERENCES cp6_fin_journal_v1.events
        );
        CREATE TABLE cp6_fin_journal_v1.journal_revisions (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, event_id uuid NOT NULL, journal_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision > 0), plan_revision bigint NOT NULL,
            original bytea NOT NULL, digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
            PRIMARY KEY (tenant_id,ledger_id,journal_id,revision),
            FOREIGN KEY (tenant_id,ledger_id,event_id,journal_id) REFERENCES cp6_fin_journal_v1.legs(tenant_id,ledger_id,event_id,journal_id),
            FOREIGN KEY (tenant_id,ledger_id,event_id,plan_revision) REFERENCES cp6_fin_journal_v1.plans
        );
        CREATE TABLE cp6_fin_journal_v1.allocations (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, journal_id uuid NOT NULL, revision bigint NOT NULL,
            line_key text COLLATE "C" NOT NULL, allocation_key text COLLATE "C" NOT NULL,
            original bytea NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,journal_id,revision,line_key,allocation_key),
            FOREIGN KEY (tenant_id,ledger_id,journal_id,revision) REFERENCES cp6_fin_journal_v1.journal_revisions
        );
        CREATE TABLE cp6_fin_journal_v1.no_effect_receipts (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, event_id uuid NOT NULL,
            leg_key text COLLATE "C" NOT NULL, plan_revision bigint NOT NULL, original bytea NOT NULL,
            digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
            PRIMARY KEY (tenant_id,ledger_id,id), UNIQUE (tenant_id,ledger_id,event_id,leg_key,plan_revision),
            FOREIGN KEY (tenant_id,ledger_id,event_id,leg_key) REFERENCES cp6_fin_journal_v1.legs,
            FOREIGN KEY (tenant_id,ledger_id,event_id,plan_revision) REFERENCES cp6_fin_journal_v1.plans
        );
        CREATE TABLE cp6_fin_journal_v1.posted_legs (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, journal_id uuid NOT NULL, revision bigint NOT NULL,
            result_id uuid NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,journal_id), UNIQUE (tenant_id,ledger_id,result_id),
            FOREIGN KEY (tenant_id,ledger_id,journal_id,revision) REFERENCES cp6_fin_journal_v1.journal_revisions
        );
        CREATE TABLE cp6_fin_journal_v1.commands (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, actor_id uuid NOT NULL, command_id uuid NOT NULL,
            event_id uuid NOT NULL, route text COLLATE "C" NOT NULL, request bytea NOT NULL, result bytea NOT NULL,
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,ledger_id,actor_id,command_id),
            FOREIGN KEY (tenant_id,ledger_id,event_id) REFERENCES cp6_fin_journal_v1.events
        );

        CREATE TABLE cp6_fin_journal_v1.source_outbox (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, event_id uuid NOT NULL, receipt_id uuid NOT NULL,
            kind text NOT NULL CHECK (kind='GL_SOURCE_RECORDED'),
            created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,ledger_id,event_id,kind),
            FOREIGN KEY (tenant_id,ledger_id,event_id,receipt_id)
                REFERENCES cp6_fin_journal_v1.receipts(tenant_id,ledger_id,event_id,id)
        );

        CREATE FUNCTION cp6_fin_journal_v1.guard_legacy_journal() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $body$
        BEGIN
            IF EXISTS (
                SELECT FROM cp6_fin_journal_v1.legs leg
                WHERE leg.tenant_id=NEW."TenantId" AND leg.journal_id=NEW."Id"
            ) THEN
                RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='GL_NATIVE_JOURNAL_REQUIRES_OWNER';
            END IF;
            RETURN NEW;
        END $body$;
        CREATE TRIGGER gl_native_journal_guard BEFORE INSERT OR UPDATE ON public."Fin_JournalEntry"
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_journal_v1.guard_legacy_journal();

        DO $acl$
        DECLARE target record; holder record;
        BEGIN
            REVOKE ALL ON SCHEMA cp6_fin_journal_v1 FROM PUBLIC;
            FOR holder IN
                SELECT DISTINCT r.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE n.oid='cp6_fin_journal_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_fin_journal_v1 FROM %I',holder.rolname);
            END LOOP;
            REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_journal_v1 FROM PUBLIC;
            FOR holder IN SELECT DISTINCT r.rolname FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE p.pronamespace='cp6_fin_journal_v1'::regnamespace AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_journal_v1 FROM %I',holder.rolname);
            END LOOP;
            FOR target IN SELECT * FROM (VALUES
                ('events','cp6_main_owner_v1.operations'), ('inbox','cp6_main_owner_v1.operations'),
                ('receipts','cp6_main_owner_v1.operations'), ('commands','cp6_main_owner_v1.operations'),
                ('source_conflicts','cp6_main_owner_v1.operations'),
                ('plans','public."Fin_JournalEntry"'), ('legs','public."Fin_JournalEntry"'),
                ('journal_revisions','public."Fin_JournalEntry"'), ('posted_legs','public."Fin_JournalEntry"'),
                ('allocations','public."Fin_JournalLine"'), ('no_effect_receipts','public."Fin_JournalEntry"'),
                ('source_outbox','cp6_main_owner_v1.operations')
            ) AS targets(name, original)
            LOOP
                EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_journal_v1.%I
                    FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',target.name);
                EXECUTE format('REVOKE ALL ON cp6_fin_journal_v1.%I FROM PUBLIC',target.name);
                FOR holder IN SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.relnamespace='cp6_fin_journal_v1'::regnamespace AND c.relname=target.name AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_fin_journal_v1.%I FROM %I',target.name,holder.rolname);
                END LOOP;
                FOR holder IN SELECT r.rolname,a.privilege_type FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                    CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=target.original::regclass AND a.privilege_type IN ('SELECT','INSERT')
                    AND (target.name<>'posted_legs' OR a.privilege_type='SELECT')
                    AND EXISTS(SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) usage
                        WHERE usage.privilege_type='USAGE' AND usage.grantee IN (0,a.grantee))
                LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA cp6_fin_journal_v1 TO %I',holder.rolname);
                    EXECUTE format('GRANT %s ON cp6_fin_journal_v1.%I TO %I',holder.privilege_type,target.name,holder.rolname);
                END LOOP;
            END LOOP;
        END $acl$;

        """ + GlJournalPermissionSeedV1.Sql);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("GL 接收、计划及凭证原件只支持前向迁移。");
}
