using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261202080000_FinanceMasterUseV1")]
public sealed class FinanceMasterUseV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE cp6_fin_gl_v1.use_registrations (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL,
            consumer_owner text NOT NULL, service_type text NOT NULL, purpose text NOT NULL,
            journal_prefix text NOT NULL CHECK (journal_prefix <> ''), result_contract text NOT NULL,
            subledger text, revision bigint NOT NULL CHECK (revision > 0), enabled boolean NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,id), UNIQUE (tenant_id,ledger_id,service_type,purpose),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_gl_v1.books);
        CREATE TRIGGER fm_registration_authority BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE
            ON cp6_fin_gl_v1.use_registrations FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE FUNCTION cp6_fin_gl_v1.guard_use_registration() RETURNS trigger
            LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $f$
        BEGIN
            IF ROW(OLD.tenant_id,OLD.ledger_id,OLD.id,OLD.consumer_owner,OLD.service_type,OLD.purpose,OLD.journal_prefix,OLD.result_contract)
               IS DISTINCT FROM ROW(NEW.tenant_id,NEW.ledger_id,NEW.id,NEW.consumer_owner,NEW.service_type,NEW.purpose,NEW.journal_prefix,NEW.result_contract)
               OR NEW.revision <> OLD.revision+1 THEN RAISE EXCEPTION 'REGISTRATION_REVISION_INVALID'; END IF;
            RETURN NEW;
        END $f$;
        CREATE FUNCTION cp6_fin_gl_v1.pin_center_source(t uuid,l uuid,k text,source uuid) RETURNS boolean
            LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
        BEGIN
            IF NOT EXISTS (SELECT FROM cp6_fin_gl_v1.center_sources s WHERE s.tenant_id=t AND s.ledger_id=l
                AND s.source_id=source AND s.enabled) THEN RETURN false; END IF;
            CASE k
                WHEN 'MACHINE' THEN PERFORM 1 FROM cp6_resource_source_v1.heads h WHERE h.tenant_id=t
                    AND h.kind='MACHINE' AND h.resource_id=source FOR SHARE NOWAIT;
                WHEN 'PROCESS' THEN PERFORM 1 FROM cp6_engineering_routing_v1.heads h WHERE h.tenant_id=t
                    AND h.routing_id=source FOR SHARE NOWAIT;
                WHEN 'DEPARTMENT' THEN PERFORM 1 FROM public."Sys_Dept" d WHERE d."TenantId"=t AND d."Id"=source FOR SHARE NOWAIT;
                ELSE RETURN false;
            END CASE;
            RETURN FOUND;
        EXCEPTION WHEN lock_not_available THEN RAISE EXCEPTION 'TECHNICAL_RETRY' USING ERRCODE='40001';
        END $f$;
        REVOKE ALL ON FUNCTION cp6_fin_gl_v1.pin_center_source(uuid,uuid,text,uuid) FROM PUBLIC;
        CREATE TRIGGER fm_registration_revision BEFORE UPDATE ON cp6_fin_gl_v1.use_registrations
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_gl_v1.guard_use_registration();
        CREATE TRIGGER fm_registration_retention BEFORE DELETE OR TRUNCATE ON cp6_fin_gl_v1.use_registrations
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();

        CREATE TABLE cp6_fin_gl_v1.use_intents (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, uow xid8 NOT NULL DEFAULT pg_current_xact_id(),
            actor_id uuid NOT NULL, registration_id uuid NOT NULL, consumer_owner text NOT NULL, use_key text NOT NULL,
            effect_key text NOT NULL, purpose text NOT NULL, body text NOT NULL, subject text NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,id,uow), UNIQUE (tenant_id,consumer_owner,use_key),
            UNIQUE (tenant_id,consumer_owner,effect_key,purpose),
            FOREIGN KEY (tenant_id,ledger_id,registration_id) REFERENCES cp6_fin_gl_v1.use_registrations);
        CREATE TABLE cp6_fin_gl_v1.use_proofs (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, uow xid8 NOT NULL DEFAULT pg_current_xact_id(),
            proof_id uuid NOT NULL, body text NOT NULL, PRIMARY KEY (tenant_id,ledger_id,id,uow),
            UNIQUE(tenant_id,ledger_id,proof_id), CHECK(proof_id<>id),
            FOREIGN KEY (tenant_id,ledger_id,id,uow) REFERENCES cp6_fin_gl_v1.use_intents);
        CREATE TABLE cp6_fin_gl_v1.use_receipts (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, uow xid8 NOT NULL DEFAULT pg_current_xact_id(),
            body text NOT NULL, PRIMARY KEY (tenant_id,ledger_id,id,uow),
            FOREIGN KEY (tenant_id,ledger_id,id,uow) REFERENCES cp6_fin_gl_v1.use_proofs);
        CREATE TABLE cp6_fin_gl_v1.use_versions (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, uow xid8 NOT NULL DEFAULT pg_current_xact_id(),
            item_key text NOT NULL, root_id uuid NOT NULL, version_id uuid NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,id,uow,item_key),
            FOREIGN KEY (tenant_id,ledger_id,id,uow) REFERENCES cp6_fin_gl_v1.use_receipts,
            FOREIGN KEY (tenant_id,ledger_id,root_id,version_id) REFERENCES cp6_fin_gl_v1.versions);
        CREATE TABLE cp6_fin_gl_v1.use_results (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, uow xid8 NOT NULL DEFAULT pg_current_xact_id(),
            journal_owner text NOT NULL, operation_id uuid NOT NULL, object_id uuid NOT NULL, body text NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,id,uow),
            FOREIGN KEY (tenant_id,ledger_id,id,uow) REFERENCES cp6_fin_gl_v1.use_receipts,
            FOREIGN KEY (tenant_id,journal_owner,operation_id) REFERENCES cp6_main_owner_v1.operations);
        CREATE INDEX fm_use_original_operation ON cp6_fin_gl_v1.use_results(tenant_id,journal_owner,operation_id);
        ALTER TABLE cp6_fin_gl_v1.use_intents ADD CONSTRAINT fm_use_requires_result
            FOREIGN KEY (tenant_id,ledger_id,id,uow) REFERENCES cp6_fin_gl_v1.use_results DEFERRABLE INITIALLY DEFERRED;
        CREATE FUNCTION cp6_fin_gl_v1.require_use_transaction() RETURNS trigger
            LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $f$
        BEGIN
            IF NEW.uow IS DISTINCT FROM pg_catalog.pg_current_xact_id() THEN RAISE EXCEPTION 'DIFFERENT_OUTER_TRANSACTION'; END IF;
            RETURN NEW;
        END $f$;

        -- 来源责任人显式登记一对一范围及原行决定。业务登录只读该表，未登记仅存暂停候选。
        CREATE TABLE cp6_fin_gl_v1.legacy_gl_decisions (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, source_id uuid NOT NULL, decision_id uuid NOT NULL,
            row_digest text NOT NULL CHECK(row_digest ~ '^[0-9a-f]{64}$'),
            PRIMARY KEY(tenant_id,source_id), UNIQUE(tenant_id,ledger_id,source_id,decision_id,row_digest),
            FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_gl_v1.books);
        CREATE TRIGGER gl_legacy_decision_authority BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE
            ON cp6_fin_gl_v1.legacy_gl_decisions FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TABLE cp6_fin_gl_v1.legacy_gl_candidates (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, source_id uuid NOT NULL, root_id uuid NOT NULL,
            initial_version_id uuid NOT NULL, row_digest text NOT NULL, original_cipher bytea NOT NULL, decision_id uuid,
            operation_id uuid NOT NULL,
            PRIMARY KEY(tenant_id,ledger_id,source_id), UNIQUE(tenant_id,ledger_id,root_id),
            FOREIGN KEY(tenant_id,ledger_id,root_id,initial_version_id) REFERENCES cp6_fin_gl_v1.versions,
            FOREIGN KEY(tenant_id,ledger_id,source_id,decision_id,row_digest) REFERENCES cp6_fin_gl_v1.legacy_gl_decisions
                (tenant_id,ledger_id,source_id,decision_id,row_digest));
        CREATE UNIQUE INDEX gl_legacy_one_binding ON cp6_fin_gl_v1.legacy_gl_candidates(tenant_id,source_id)
            WHERE decision_id IS NOT NULL;

        CREATE TABLE cp6_fin_gl_v1.use_scope_fences(tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,
            writer xid8 NOT NULL DEFAULT pg_current_xact_id(), PRIMARY KEY(tenant_id,ledger_id));
        INSERT INTO cp6_fin_gl_v1.use_scope_fences(tenant_id,ledger_id) SELECT tenant_id,ledger_id FROM cp6_fin_gl_v1.books;
        CREATE FUNCTION cp6_fin_gl_v1.pin_use_scope(t uuid,l uuid) RETURNS boolean
            LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
        BEGIN
            PERFORM 1 FROM cp6_fin_gl_v1.use_scope_fences WHERE tenant_id=t AND ledger_id=l FOR SHARE NOWAIT;
            RETURN FOUND;
        EXCEPTION WHEN lock_not_available THEN RAISE EXCEPTION 'TECHNICAL_RETRY' USING ERRCODE='40001';
        END $f$;
        -- 同一事务只推进一次写水位，串行化旧快照在精确行的共享锁处得到 40001。
        CREATE FUNCTION cp6_fin_gl_v1.master_scope_writer() RETURNS trigger
            LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
        DECLARE t uuid; l uuid; scope_key bigint;
        BEGIN
            IF TG_OP='UPDATE' AND ROW(OLD.tenant_id,OLD.ledger_id) IS DISTINCT FROM ROW(NEW.tenant_id,NEW.ledger_id)
                THEN RAISE EXCEPTION 'MASTER_SCOPE_IMMUTABLE'; END IF;
            IF TG_OP='DELETE' THEN t=OLD.tenant_id; l=OLD.ledger_id; ELSE t=NEW.tenant_id; l=NEW.ledger_id; END IF;
            scope_key=pg_catalog.hashtextextended('cp6-fin-gl/v1/' || pg_catalog.replace(t::text,'-','') || '/' ||
                pg_catalog.replace(l::text,'-',''),0);
            IF (SELECT bool_or(mode='ShareLock') AND NOT bool_or(mode='ExclusiveLock') FROM pg_catalog.pg_locks
                WHERE granted AND pid=pg_catalog.pg_backend_pid() AND locktype='advisory' AND objsubid=1
                  AND ((classid::bigint << 32) | objid::bigint)=scope_key)
                THEN RAISE EXCEPTION 'FM_SCOPE_UPGRADE_DENIED' USING ERRCODE='23514'; END IF;
            IF NOT pg_catalog.pg_try_advisory_xact_lock(scope_key)
            THEN RAISE EXCEPTION 'TECHNICAL_RETRY' USING ERRCODE='40001'; END IF;
            INSERT INTO cp6_fin_gl_v1.use_scope_fences AS f(tenant_id,ledger_id) VALUES(t,l)
                ON CONFLICT(tenant_id,ledger_id) DO UPDATE SET writer=EXCLUDED.writer WHERE f.writer<>EXCLUDED.writer;
            IF TG_OP='DELETE' THEN RETURN OLD; END IF;
            RETURN NEW;
        END $f$;
        DO $setup$
        DECLARE n text; r record;
        BEGIN
            FOREACH n IN ARRAY ARRAY['books','roots','versions','proposals','timelines','segments','decisions','tax_policies',
                                     'center_sources','use_registrations','bank_proofs','bank_revocations'] LOOP
                EXECUTE format('CREATE TRIGGER fm_scope_writer BEFORE INSERT OR UPDATE OR DELETE ON cp6_fin_gl_v1.%I
                    FOR EACH ROW EXECUTE FUNCTION cp6_fin_gl_v1.master_scope_writer()',n);
            END LOOP;
            FOREACH n IN ARRAY ARRAY['use_intents','use_proofs','use_receipts','use_versions','use_results','legacy_gl_candidates'] LOOP
                EXECUTE format('CREATE TRIGGER fm_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_gl_v1.%I
                    FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',n);
                IF n <> 'legacy_gl_candidates' THEN
                    EXECUTE format('CREATE TRIGGER fm_native_uow BEFORE INSERT ON cp6_fin_gl_v1.%I
                        FOR EACH ROW EXECUTE FUNCTION cp6_fin_gl_v1.require_use_transaction()',n);
                END IF;
            END LOOP;
            FOREACH n IN ARRAY ARRAY['use_registrations','use_intents','use_proofs','use_receipts','use_versions','use_results',
                                     'legacy_gl_decisions','legacy_gl_candidates','use_scope_fences'] LOOP
                EXECUTE format('REVOKE ALL ON cp6_fin_gl_v1.%I FROM PUBLIC',n);
                FOR r IN SELECT DISTINCT p.rolname FROM pg_catalog.pg_class c, LATERAL pg_catalog.aclexplode(c.relacl) a
                    JOIN pg_catalog.pg_roles p ON p.oid=a.grantee WHERE c.relnamespace='cp6_fin_gl_v1'::regnamespace
                    AND c.relname=n AND p.oid<>current_user::regrole LOOP
                    EXECUTE format('REVOKE ALL ON cp6_fin_gl_v1.%I FROM %I',n,r.rolname);
                END LOOP;
            END LOOP;
            FOREACH n IN ARRAY ARRAY['require_use_transaction','guard_use_registration','master_scope_writer'] LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION cp6_fin_gl_v1.%I() FROM PUBLIC',n);
                FOR r IN SELECT DISTINCT p.rolname FROM pg_catalog.pg_proc f, LATERAL pg_catalog.aclexplode(f.proacl) a
                    JOIN pg_catalog.pg_roles p ON p.oid=a.grantee WHERE f.pronamespace='cp6_fin_gl_v1'::regnamespace
                    AND f.proname=n AND p.oid<>current_user::regrole LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION cp6_fin_gl_v1.%I() FROM %I',n,r.rolname);
                END LOOP;
            END LOOP;
            REVOKE ALL ON FUNCTION cp6_fin_gl_v1.pin_use_scope(uuid,uuid) FROM PUBLIC;
            FOR r IN SELECT DISTINCT p.rolname FROM pg_catalog.pg_proc f, LATERAL pg_catalog.aclexplode(f.proacl) a
                JOIN pg_catalog.pg_roles p ON p.oid=a.grantee WHERE f.pronamespace='cp6_fin_gl_v1'::regnamespace
                AND f.proname IN ('pin_center_source','pin_use_scope')
                AND p.oid<>current_user::regrole LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION cp6_fin_gl_v1.pin_center_source(uuid,uuid,text,uuid),cp6_fin_gl_v1.pin_use_scope(uuid,uuid) FROM %I',r.rolname);
            END LOOP;
            -- 模式和来源表须直接授权给同一角色。新授权留在该角色上，成员资格由 PostgreSQL 维护。
            FOR r IN
                WITH table_acl AS (
                    SELECT a.grantee,
                        array_agg(c.oid) FILTER (WHERE a.privilege_type='SELECT') AS readable,
                        array_agg(c.oid) FILTER (WHERE a.privilege_type='INSERT') AS writable
                    FROM pg_catalog.pg_class c
                    CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(c.relacl,pg_catalog.acldefault('r',c.relowner))) a
                    WHERE c.oid IN ('cp6_fin_gl_v1.versions'::regclass,'cp6_main_owner_v1.operations'::regclass,
                                    'cp6_fin_gl_v1.center_sources'::regclass,'public."Fin_GlAccount"'::regclass)
                      AND a.privilege_type IN ('SELECT','INSERT')
                    GROUP BY a.grantee
                ), schema_acl AS (
                    SELECT a.grantee,array_agg(n.oid) AS usable
                    FROM pg_catalog.pg_namespace n
                    CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) a
                    WHERE n.nspname IN ('cp6_fin_gl_v1','cp6_main_owner_v1','public') AND a.privilege_type='USAGE'
                    GROUP BY a.grantee
                )
                SELECT p.rolname,
                    'cp6_main_owner_v1'::regnamespace=ANY(s.usable)
                        AND 'cp6_main_owner_v1.operations'::regclass=ANY(t.readable) AS original_reader,
                    'cp6_main_owner_v1.operations'::regclass=ANY(t.writable) AS original_writer,
                    'public'::regnamespace=ANY(s.usable)
                        AND 'public."Fin_GlAccount"'::regclass=ANY(t.readable) AS legacy_reader,
                    'cp6_fin_gl_v1.versions'::regclass=ANY(t.writable) AS version_writer,
                    'cp6_fin_gl_v1.center_sources'::regclass=ANY(t.readable) AS center_reader
                FROM table_acl t JOIN schema_acl s USING (grantee)
                JOIN pg_catalog.pg_roles p ON p.oid=t.grantee
                WHERE NOT p.rolsuper AND p.oid<>current_user::regrole AND p.rolname NOT LIKE 'pg\_%'
                  AND 'cp6_fin_gl_v1'::regnamespace=ANY(s.usable) AND 'cp6_fin_gl_v1.versions'::regclass=ANY(t.readable)
            LOOP
                -- 采用历史与原键重放沿用业务 journal 的原件读权，证据证明及版本明细只由参加者写入。
                IF r.original_reader THEN
                    EXECUTE format('GRANT SELECT ON cp6_fin_gl_v1.use_registrations,cp6_fin_gl_v1.use_intents,
                        cp6_fin_gl_v1.use_receipts,cp6_fin_gl_v1.use_results TO %I',r.rolname);
                    EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_gl_v1.pin_use_scope(uuid,uuid) TO %I',r.rolname);
                    IF r.original_writer THEN
                        EXECUTE format('GRANT INSERT ON cp6_fin_gl_v1.use_intents,cp6_fin_gl_v1.use_proofs,
                            cp6_fin_gl_v1.use_receipts,cp6_fin_gl_v1.use_versions,cp6_fin_gl_v1.use_results TO %I',r.rolname);
                        IF r.center_reader THEN
                            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_gl_v1.pin_center_source(uuid,uuid,text,uuid) TO %I',r.rolname);
                        END IF;
                    END IF;
                END IF;
                -- 旧科目选择只读范围决定。模板导入者可写加密原件，运行登录无需读出快照。
                IF r.legacy_reader THEN
                    EXECUTE format('GRANT SELECT ON cp6_fin_gl_v1.legacy_gl_decisions TO %I',r.rolname);
                    IF r.original_reader AND r.original_writer AND r.version_writer THEN
                        EXECUTE format('GRANT INSERT ON cp6_fin_gl_v1.legacy_gl_candidates TO %I',r.rolname);
                    END IF;
                END IF;
            END LOOP;
        END $setup$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("采用回执与旧行原件仅允许前滚。");
}
