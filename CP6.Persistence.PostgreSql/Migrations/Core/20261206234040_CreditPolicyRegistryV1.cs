using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261206234040_CreditPolicyRegistryV1")]
public sealed class CreditPolicyRegistryV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_fin_credit_v1;

        CREATE TABLE cp6_fin_credit_v1.registrars (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, actor_id uuid NOT NULL,
            capability text COLLATE "C" NOT NULL CHECK (capability IN ('SCOPE','REFERENCE','POLICY')),
            PRIMARY KEY (tenant_id,ledger_id,actor_id,capability),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers
        );

        -- 只有专业维护角色能登记验证过的原件。应用核对原证明和用途特定的完整声明。
        CREATE TABLE cp6_fin_credit_v1.authority_evidence (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, kind text COLLATE "C" NOT NULL,
            digest bytea NOT NULL, claim bytea NOT NULL, proof bytea NOT NULL, enabled boolean NOT NULL DEFAULT true,
            recorded_xact xid8 NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,kind,digest),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
            CHECK (digest=sha256(claim)), CHECK (octet_length(claim)>0 AND octet_length(proof)>0)
        );

        CREATE TABLE cp6_fin_credit_v1.consumer_rules (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, actor_id uuid NOT NULL,
            digest bytea NOT NULL, rule bytea NOT NULL, enabled boolean NOT NULL DEFAULT true,
            PRIMARY KEY (tenant_id,ledger_id,actor_id,digest),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
            CHECK (digest=sha256(rule))
        );

        CREATE TABLE cp6_fin_credit_v1.scope_roots (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, binding_id uuid NOT NULL,
            scope_no bigint GENERATED ALWAYS AS IDENTITY,
            source_digest bytea NOT NULL, source bytea NOT NULL, target bytea NOT NULL,
            write_epoch bigint NOT NULL DEFAULT 0, created_xact xid8 NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id), UNIQUE (tenant_id,ledger_id,binding_id),
            UNIQUE (scope_no), UNIQUE (tenant_id,ledger_id,scope_no),
            UNIQUE (binding_id), UNIQUE (source_digest), UNIQUE (target),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
            CHECK (source_digest=sha256(source)), CHECK (write_epoch>=0)
        );
        CREATE TABLE cp6_fin_credit_v1.scope_bindings (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, binding_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision>0), state text COLLATE "C" NOT NULL CHECK (state IN ('ACTIVE','RETIRED')),
            valid_from timestamptz NOT NULL, predecessor_digest text COLLATE "C",
            digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'), original bytea NOT NULL,
            registered_by uuid NOT NULL, recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id,ledger_id,revision), UNIQUE (tenant_id,ledger_id,revision,digest),
            FOREIGN KEY (tenant_id,ledger_id,binding_id) REFERENCES cp6_fin_credit_v1.scope_roots(tenant_id,ledger_id,binding_id),
            CHECK ((revision=1)=(predecessor_digest IS NULL)),
            CHECK (revision<>1 OR state='ACTIVE')
        );
        CREATE TABLE cp6_fin_credit_v1.reference_bindings (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, scope_revision bigint NOT NULL,
            scope_digest text COLLATE "C" NOT NULL, binding_id uuid NOT NULL, revision bigint NOT NULL CHECK (revision>0),
            digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
            source_ref bytea NOT NULL, source_hash bytea NOT NULL,
            original_wire bytea NOT NULL, wire_hash bytea NOT NULL, consumer text COLLATE "C" NOT NULL, consumer_rule bytea NOT NULL,
            adapter_id text COLLATE "C" NOT NULL, adapter_version text COLLATE "C" NOT NULL,
            adapter_purpose text COLLATE "C" NOT NULL, original bytea NOT NULL,
            registered_by uuid NOT NULL, recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,ledger_id,binding_id,revision),
            UNIQUE (tenant_id,ledger_id,binding_id,revision,scope_revision,digest),
            UNIQUE (tenant_id,ledger_id,adapter_id,adapter_version,adapter_purpose),
            UNIQUE (tenant_id,ledger_id,scope_revision,consumer,source_hash,wire_hash),
            FOREIGN KEY (tenant_id,ledger_id,scope_revision,scope_digest)
                REFERENCES cp6_fin_credit_v1.scope_bindings(tenant_id,ledger_id,revision,digest),
            CHECK (source_hash=sha256(source_ref)), CHECK (wire_hash=sha256(original_wire))
        );
        CREATE TABLE cp6_fin_credit_v1.binding_uses (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, operation_key bytea NOT NULL,
            scope_revision bigint NOT NULL, ref_id uuid NOT NULL, ref_revision bigint NOT NULL,
            ref_digest text COLLATE "C" NOT NULL, actor_id uuid NOT NULL, request bytea NOT NULL, original bytea NOT NULL,
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,ledger_id,operation_key),
            FOREIGN KEY (tenant_id,ledger_id,ref_id,ref_revision,scope_revision,ref_digest)
                REFERENCES cp6_fin_credit_v1.reference_bindings(tenant_id,ledger_id,binding_id,revision,scope_revision,digest)
        );

        CREATE TABLE cp6_fin_credit_v1.policies (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, policy_id bytea NOT NULL, version text COLLATE "C" NOT NULL,
            state text COLLATE "C" NOT NULL CHECK (state IN ('DRAFT','ACTIVE','RETIRED')),
            effective tstzrange NOT NULL, actions text[] COLLATE "C" NOT NULL,
            digest text COLLATE "C" NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
            original bytea NOT NULL, registered_by uuid NOT NULL, recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id,ledger_id,policy_id,version),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_credit_v1.scope_roots,
            CHECK (NOT isempty(effective) AND lower_inc(effective) AND NOT upper_inc(effective)),
            CHECK (cardinality(actions) BETWEEN 1 AND 4 AND
                actions <@ ARRAY['ORDER_CREATE','ORDER_CONFIRM','ORDER_RELEASE','SHIP_AUTHORIZE']::text[]),
            CHECK (version ~ '^(0|[1-9][0-9]*)$')
        );
        -- 单点范围表示相等的作用域和动作，使用 PostgreSQL 自带 GiST 范围运算。
        CREATE TABLE cp6_fin_credit_v1.policy_interval_claims (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, scope_no bigint NOT NULL,
            action_no integer NOT NULL CHECK (action_no BETWEEN 1 AND 4), effective tstzrange NOT NULL,
            policy_id bytea NOT NULL, version text COLLATE "C" NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,policy_id,version,action_no),
            FOREIGN KEY (tenant_id,ledger_id,scope_no) REFERENCES cp6_fin_credit_v1.scope_roots(tenant_id,ledger_id,scope_no),
            FOREIGN KEY (tenant_id,ledger_id,policy_id,version) REFERENCES cp6_fin_credit_v1.policies,
            CONSTRAINT credit_policy_intervals_disjoint EXCLUDE USING gist
                (int8range(scope_no,scope_no,'[]') WITH &&, int4range(action_no,action_no,'[]') WITH &&, effective WITH &&)
        );

        CREATE FUNCTION cp6_fin_credit_v1.runtime_tenant() RETURNS uuid
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $body$
        DECLARE mapped uuid;
        BEGIN
            IF to_regprocedure('cp6_tenancy_v1.current_tenant_id()') IS NULL OR EXISTS (
                SELECT FROM pg_catalog.pg_roles WHERE rolname=session_user AND (rolbypassrls OR rolsuper)) THEN
                RETURN NULL;
            END IF;
            EXECUTE 'SELECT cp6_tenancy_v1.current_tenant_id()' INTO mapped;
            RETURN mapped;
        END $body$;

        CREATE FUNCTION cp6_fin_credit_v1.hold(tenant uuid, ledger uuid, exclusive_access boolean) RETURNS void
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $body$
        DECLARE resource bigint := hashtextextended('FIN-CREDIT/1:' || tenant::text || ':' || ledger::text,0);
                held text;
        BEGIN
            IF tenant IS DISTINCT FROM coalesce(cp6_fin_credit_v1.runtime_tenant(),tenant) THEN
                RAISE EXCEPTION 'CREDIT_TENANT_MISMATCH' USING ERRCODE='42501';
            END IF;
            SELECT mode INTO held FROM pg_catalog.pg_locks
            WHERE locktype='advisory' AND pid=pg_backend_pid() AND granted AND objsubid=1
                AND classid::bigint=((resource >> 32) & 4294967295)
                AND objid::bigint=(resource & 4294967295)
            ORDER BY CASE WHEN mode='ExclusiveLock' THEN 0 ELSE 1 END LIMIT 1;
            IF held='ExclusiveLock' OR held='ShareLock' AND NOT exclusive_access THEN RETURN; END IF;
            IF held IS NOT NULL THEN RAISE EXCEPTION 'CREDIT_LOCK_UPGRADE' USING ERRCODE='23514'; END IF;
            IF exclusive_access THEN
                PERFORM pg_advisory_xact_lock(resource);
            ELSE
                PERFORM pg_advisory_xact_lock_shared(resource);
                -- 如果本事务的快照早于已提交的头或授权变更，锁行会要求整笔重试。
                PERFORM 1 FROM cp6_fin_credit_v1.scope_roots
                  WHERE (tenant_id,ledger_id)=(tenant,ledger) FOR SHARE;
            END IF;
        END $body$;

        CREATE FUNCTION cp6_fin_credit_v1.read_ledger(tenant uuid, ledger uuid, actor uuid)
        RETURNS TABLE(id uuid, environment_id text, legal_entity_key text, ledger_key text, mode text, currency text, business_date date)
        LANGUAGE sql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $body$
            SELECT l.id,l.environment_id,l.legal_entity_key,l.ledger_key,l.mode,l.currency,l.business_date
            FROM cp6_fin_mfg_v1.ledgers l JOIN cp6_fin_mfg_v1.members m ON (m.tenant_id,m.ledger_id)=(l.tenant_id,l.id)
            WHERE (l.tenant_id,l.id,m.subject_id)=(tenant,ledger,actor) AND l.enabled AND m.enabled
                AND tenant=coalesce(cp6_fin_credit_v1.runtime_tenant(),tenant)
            FOR SHARE OF l,m
        $body$;

        CREATE FUNCTION cp6_fin_credit_v1.check_insert() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $body$
        DECLARE head cp6_fin_credit_v1.scope_bindings%ROWTYPE;
        BEGIN
            PERFORM cp6_fin_credit_v1.hold(NEW.tenant_id,NEW.ledger_id,true);
            -- 更新已有物理根行。较旧的可重复读快照不能通过检查后并行写入。
            UPDATE cp6_fin_credit_v1.scope_roots SET write_epoch=write_epoch+1
            WHERE (tenant_id,ledger_id)=(NEW.tenant_id,NEW.ledger_id);
            IF TG_TABLE_NAME='scope_bindings' THEN
                SELECT * INTO head FROM cp6_fin_credit_v1.scope_bindings
                WHERE (tenant_id,ledger_id)=(NEW.tenant_id,NEW.ledger_id) ORDER BY revision DESC LIMIT 1;
                IF NEW.revision<>coalesce(head.revision,0)+1
                    OR NEW.predecessor_digest IS DISTINCT FROM head.digest
                    OR (head.revision IS NOT NULL AND NEW.valid_from<head.valid_from) THEN
                    RAISE EXCEPTION 'SCOPE_BINDING_PREDECESSOR_MISMATCH' USING ERRCODE='23514';
                END IF;
            ELSE
                NEW.recorded_xact := pg_current_xact_id();
            END IF;
            RETURN NEW;
        END $body$;

        CREATE FUNCTION cp6_fin_credit_v1.claim_policy_interval() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $body$
        BEGIN
            INSERT INTO cp6_fin_credit_v1.policy_interval_claims(tenant_id,ledger_id,scope_no,action_no,effective,policy_id,version)
            SELECT NEW.tenant_id,NEW.ledger_id,r.scope_no,array_position(
                ARRAY['ORDER_CREATE','ORDER_CONFIRM','ORDER_RELEASE','SHIP_AUTHORIZE'],a.action),
                NEW.effective,NEW.policy_id,NEW.version
            FROM cp6_fin_credit_v1.scope_roots r CROSS JOIN unnest(NEW.actions) AS a(action)
            WHERE (r.tenant_id,r.ledger_id)=(NEW.tenant_id,NEW.ledger_id);
            RETURN NULL;
        END $body$;

        CREATE FUNCTION cp6_fin_credit_v1.fence_authority() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $body$
        BEGIN
            IF TG_OP='DELETE' THEN
                PERFORM cp6_fin_credit_v1.hold(OLD.tenant_id,OLD.ledger_id,true);
                UPDATE cp6_fin_credit_v1.scope_roots SET write_epoch=write_epoch+1
                  WHERE (tenant_id,ledger_id)=(OLD.tenant_id,OLD.ledger_id);
                RETURN OLD;
            END IF;
            IF TG_OP='UPDATE' AND (NEW.tenant_id,NEW.ledger_id)<>(OLD.tenant_id,OLD.ledger_id) THEN
                RAISE EXCEPTION 'CREDIT_AUTHORITY_SCOPE_IMMUTABLE' USING ERRCODE='23514';
            END IF;
            PERFORM cp6_fin_credit_v1.hold(NEW.tenant_id,NEW.ledger_id,true);
            UPDATE cp6_fin_credit_v1.scope_roots SET write_epoch=write_epoch+1
              WHERE (tenant_id,ledger_id)=(NEW.tenant_id,NEW.ledger_id);
            -- 同值更新也要等事务提交后才能用作有效政策证据。
            IF TG_TABLE_NAME='authority_evidence' THEN
                NEW.recorded_xact := pg_current_xact_id();
            END IF;
            RETURN NEW;
        END $body$;

        CREATE FUNCTION cp6_fin_credit_v1.protect_root() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $body$
        BEGIN
            -- 写门更新 write_epoch 时，已登记的根身份及其创建事务不变。
            IF TG_OP='INSERT' THEN
                NEW.created_xact := pg_current_xact_id();
                RETURN NEW;
            END IF;
            IF (NEW.tenant_id,NEW.ledger_id,NEW.binding_id,NEW.scope_no,NEW.source_digest,NEW.source,NEW.target,NEW.created_xact)
                IS DISTINCT FROM (OLD.tenant_id,OLD.ledger_id,OLD.binding_id,OLD.scope_no,OLD.source_digest,OLD.source,OLD.target,OLD.created_xact)
                OR NEW.write_epoch<>OLD.write_epoch+1 THEN
                RAISE EXCEPTION 'CREDIT_SCOPE_IMMUTABLE' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $body$;

        CREATE TRIGGER credit_scope_advance BEFORE INSERT ON cp6_fin_credit_v1.scope_bindings
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.check_insert();
        CREATE TRIGGER credit_policy_claim BEFORE INSERT ON cp6_fin_credit_v1.policies
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.check_insert();
        CREATE TRIGGER credit_project_policy_claims AFTER INSERT ON cp6_fin_credit_v1.policies
            FOR EACH ROW WHEN (NEW.state='ACTIVE') EXECUTE FUNCTION cp6_fin_credit_v1.claim_policy_interval();
        CREATE TRIGGER credit_protect_scope_root BEFORE INSERT OR UPDATE ON cp6_fin_credit_v1.scope_roots
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.protect_root();
        CREATE TRIGGER credit_no_delete_scope_root BEFORE DELETE OR TRUNCATE ON cp6_fin_credit_v1.scope_roots
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();

        DO $acl$
        DECLARE holder record; item record; relation text; rights text;
        BEGIN
            FOREACH relation IN ARRAY ARRAY['scope_bindings','reference_bindings','binding_uses','policies','policy_interval_claims']
            LOOP
                EXECUTE format('CREATE TRIGGER credit_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_credit_v1.%I
                    FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',relation);
            END LOOP;
            FOREACH relation IN ARRAY ARRAY['registrars','authority_evidence','consumer_rules']
            LOOP
                EXECUTE format('CREATE TRIGGER credit_authority_fence BEFORE INSERT OR UPDATE OR DELETE ON cp6_fin_credit_v1.%I
                    FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.fence_authority()',relation);
                EXECUTE format('CREATE TRIGGER credit_no_truncate BEFORE TRUNCATE ON cp6_fin_credit_v1.%I
                    FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',relation);
            END LOOP;
            FOREACH relation IN ARRAY ARRAY['scope_roots','scope_bindings','reference_bindings','binding_uses','policies',
                'consumer_rules','authority_evidence','registrars','policy_interval_claims']
            LOOP
                EXECUTE format('ALTER TABLE cp6_fin_credit_v1.%I ENABLE ROW LEVEL SECURITY',relation);
                EXECUTE format('CREATE POLICY credit_tenant_scope ON cp6_fin_credit_v1.%I
                    USING (tenant_id=coalesce((SELECT cp6_fin_credit_v1.runtime_tenant()),tenant_id))',relation);
            END LOOP;

            REVOKE ALL ON SCHEMA cp6_fin_credit_v1 FROM PUBLIC;
            FOR holder IN
                SELECT DISTINCT r.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE n.oid='cp6_fin_credit_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_fin_credit_v1 FROM %I',holder.rolname);
            END LOOP;
            REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_credit_v1 FROM PUBLIC;
            FOR holder IN
                SELECT DISTINCT r.rolname FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE p.pronamespace='cp6_fin_credit_v1'::regnamespace AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_credit_v1 FROM %I',holder.rolname);
            END LOOP;
            REVOKE ALL ON ALL TABLES IN SCHEMA cp6_fin_credit_v1 FROM PUBLIC;
            REVOKE ALL ON ALL SEQUENCES IN SCHEMA cp6_fin_credit_v1 FROM PUBLIC;
            FOR item IN SELECT c.relname,r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE c.relnamespace='cp6_fin_credit_v1'::regnamespace AND a.grantee<>c.relowner AND c.relkind='r'
            LOOP
                EXECUTE format('REVOKE ALL ON cp6_fin_credit_v1.%I FROM %I',item.relname,item.rolname);
            END LOOP;
            FOR item IN SELECT c.relname,r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE c.relnamespace='cp6_fin_credit_v1'::regnamespace AND a.grantee<>c.relowner AND c.relkind='S'
            LOOP
                EXECUTE format('REVOKE ALL ON SEQUENCE cp6_fin_credit_v1.%I FROM %I',item.relname,item.rolname);
            END LOOP;

            -- 来源权限按直接持有授权的角色派生。伙伴与账套原读可读政策，原操作读才可读回执。
            FOR holder IN
                WITH original(rel) AS (VALUES ('public."T_WebBusinessPartner"'),('cp6_fin_mfg_v1.ledgers'),('cp6_fin_mfg_v1.members'))
                SELECT r.oid,r.rolname FROM original o JOIN pg_class c ON c.oid=o.rel::regclass
                JOIN pg_namespace n ON n.oid=c.relnamespace CROSS JOIN LATERAL aclexplode(c.relacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE a.privilege_type='SELECT'
                    AND EXISTS (SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) s
                        WHERE s.privilege_type='USAGE' AND s.grantee IN (0,a.grantee))
                GROUP BY r.oid,r.rolname HAVING count(DISTINCT c.oid)=3
            LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA cp6_fin_credit_v1 TO %I',holder.rolname);
                EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_credit_v1.runtime_tenant(),
                    cp6_fin_credit_v1.hold(uuid,uuid,boolean),cp6_fin_credit_v1.read_ledger(uuid,uuid,uuid) TO %I',holder.rolname);
                EXECUTE format('GRANT SELECT ON cp6_fin_credit_v1.scope_roots,cp6_fin_credit_v1.scope_bindings,
                    cp6_fin_credit_v1.policies,cp6_fin_credit_v1.authority_evidence TO %I',holder.rolname);
                FOR rights IN
                    SELECT a.privilege_type FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                    CROSS JOIN LATERAL aclexplode(c.relacl) a
                    WHERE c.oid='cp6_main_owner_v1.operations'::regclass AND a.grantee=holder.oid
                        AND a.privilege_type IN ('SELECT','INSERT')
                        AND EXISTS (SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) s
                            WHERE s.privilege_type='USAGE' AND s.grantee IN (0,a.grantee))
                LOOP
                    IF rights='SELECT' THEN
                        EXECUTE format('GRANT SELECT ON cp6_fin_credit_v1.reference_bindings,cp6_fin_credit_v1.binding_uses,
                            cp6_fin_credit_v1.consumer_rules TO %I',holder.rolname);
                    ELSE
                        EXECUTE format('GRANT INSERT ON cp6_fin_credit_v1.binding_uses TO %I',holder.rolname);
                    END IF;
                END LOOP;
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("信用政策和身份登记只支持前向迁移。");
}
