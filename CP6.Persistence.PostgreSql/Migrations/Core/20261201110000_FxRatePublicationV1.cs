using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261201110000_FxRatePublicationV1")]
public sealed class FxRatePublicationV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_fin_fx_v1;
        -- 专业政策、依据及人员资格由可信来源配置。业务登录只能读取。
        CREATE TABLE cp6_fin_fx_v1.policies (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL,
          base_currency text NOT NULL CHECK(base_currency ~ '^[A-Z]{3}$'), currencies text[] NOT NULL,
          rate_type text NOT NULL, purposes text[] NOT NULL, providers text[] NOT NULL, priorities integer[] NOT NULL,
          date_rule text NOT NULL CHECK(date_rule IN ('EXACT_DATE','LATEST_ON_OR_BEFORE')),
          max_age_days integer NOT NULL CHECK(max_age_days>=0), available boolean NOT NULL,
          valid_dates daterange NOT NULL CHECK(NOT isempty(valid_dates)), enabled boolean NOT NULL,
          revision bigint NOT NULL DEFAULT 1 CHECK(revision>0),
          PRIMARY KEY(tenant_id,ledger_id,id), FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
          CHECK(cardinality(providers)>0 AND cardinality(providers)=cardinality(priorities)
            AND cardinality(purposes)>0 AND cardinality(currencies)>0 AND base_currency=ANY(currencies)
            AND array_position(providers,NULL) IS NULL AND array_position(priorities,NULL) IS NULL
            AND array_position(purposes,NULL) IS NULL AND array_position(currencies,NULL) IS NULL));
        CREATE TABLE cp6_fin_fx_v1.bases (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,policy_id uuid NOT NULL,id uuid NOT NULL,
          preparer uuid NOT NULL,label text NOT NULL CHECK(length(label)>0),enabled boolean NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,id), FOREIGN KEY(tenant_id,ledger_id,policy_id) REFERENCES cp6_fin_fx_v1.policies);
        CREATE TABLE cp6_fin_fx_v1.source_observations (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,policy_id uuid NOT NULL,provider text NOT NULL,
          quote_currency text NOT NULL,reference text NOT NULL,rate_date date NOT NULL,
          rate numeric NOT NULL CHECK(rate>0 AND rate<10000000000000000 AND scale(rate)<=12 AND rate<>'NaN'::numeric),
          observed_at timestamptz NOT NULL,enabled boolean NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,policy_id,provider,quote_currency,reference),
          FOREIGN KEY(tenant_id,ledger_id,policy_id) REFERENCES cp6_fin_fx_v1.policies);
        CREATE TABLE cp6_fin_fx_v1.qualifications (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,policy_id uuid NOT NULL,actor_id uuid NOT NULL,
          action text NOT NULL,expires_at timestamptz NOT NULL, PRIMARY KEY(tenant_id,ledger_id,policy_id,actor_id,action),
          FOREIGN KEY(tenant_id,ledger_id,policy_id) REFERENCES cp6_fin_fx_v1.policies);
        CREATE TABLE cp6_fin_fx_v1.series (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,id uuid NOT NULL,base_currency text NOT NULL,
          quote_currency text NOT NULL,rate_type text NOT NULL,provider text NOT NULL,code text NOT NULL,
          CHECK(base_currency ~ '^[A-Z]{3}$' AND quote_currency ~ '^[A-Z]{3}$' AND base_currency<>quote_currency),
          PRIMARY KEY(tenant_id,ledger_id,id), UNIQUE(tenant_id,ledger_id,base_currency,quote_currency,rate_type,provider),
          UNIQUE(tenant_id,ledger_id,code), FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers);
        -- 每种原件的修订独立递增。只追加变动的原件，精确历史仍可由外键身份读取。
        CREATE TABLE cp6_fin_fx_v1.facts (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,series_id uuid NOT NULL,
          kind text NOT NULL CHECK(kind IN ('RATE','PROPOSAL','TIMELINE','CONTROL','FX_RESTORE','RESTORE_DECISION')),
          object_id uuid NOT NULL,revision bigint NOT NULL CHECK(revision>0),body jsonb NOT NULL,
          ordinal bigint GENERATED ALWAYS AS IDENTITY,
          PRIMARY KEY(tenant_id,ledger_id,kind,object_id,revision),
          FOREIGN KEY(tenant_id,ledger_id,series_id) REFERENCES cp6_fin_fx_v1.series);
        CREATE INDEX fx_series_fact_heads ON cp6_fin_fx_v1.facts(tenant_id,ledger_id,series_id,kind,ordinal DESC);
        CREATE TABLE cp6_fin_fx_v1.scope_events (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,revision bigint NOT NULL CHECK(revision>0),
          PRIMARY KEY(tenant_id,ledger_id,revision), FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers);
        CREATE TABLE cp6_fin_fx_v1.legacy_fences(tenant_id uuid PRIMARY KEY);
        CREATE TABLE cp6_fin_fx_v1.observations (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,id uuid NOT NULL,actor_id uuid NOT NULL,
          context_id uuid NOT NULL,kind text NOT NULL,body jsonb NOT NULL,expires_at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,id), FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers);
        CREATE TABLE cp6_fin_fx_v1.outbox (
          tenant_id uuid NOT NULL,ledger_id uuid NOT NULL,event_id uuid NOT NULL,series_id uuid NOT NULL,
          route_key text NOT NULL CHECK(route_key='finance.fx-rate.refresh.v1'), body bytea NOT NULL,
          body_digest text NOT NULL,recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(tenant_id,ledger_id,event_id), FOREIGN KEY(tenant_id,ledger_id,series_id) REFERENCES cp6_fin_fx_v1.series);

        -- 一个租户的旧资料没有账套列。登记与旧资料写入必须在提交前争同一把 FX 门。
        CREATE FUNCTION cp6_fin_fx_v1.gate(t uuid) RETURNS void LANGUAGE sql VOLATILE
          SET search_path=pg_catalog,pg_temp AS $f$
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended('cp6-fin-fx/v1/'||t::text,0))
          $f$;
        -- 仅钉住该上下文的三个来源行，使停用、撤员或换业务日与本次决定有明确提交顺序。
        CREATE FUNCTION cp6_fin_fx_v1.pin_context(t uuid,lid uuid,actor uuid,ctx uuid) RETURNS boolean
          LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
            SELECT true FROM cp6_fin_mfg_v1.ledgers l
            JOIN cp6_fin_mfg_v1.members m ON (m.tenant_id,m.ledger_id)=(l.tenant_id,l.id)
            JOIN cp6_fin_mfg_v1.contexts c ON (c.tenant_id,c.ledger_id,c.subject_id)=(m.tenant_id,m.ledger_id,m.subject_id)
            WHERE l.tenant_id=t AND l.id=lid AND m.subject_id=actor AND c.token=ctx AND l.enabled AND m.enabled
              AND c.expires_at>pg_catalog.clock_timestamp() FOR SHARE OF l,m,c
          $f$;
        CREATE FUNCTION cp6_fin_fx_v1.source_gate() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
          SET search_path=pg_catalog,pg_temp AS $f$
          BEGIN
            IF TG_OP='UPDATE' AND (OLD.tenant_id,OLD.ledger_id) IS DISTINCT FROM (NEW.tenant_id,NEW.ledger_id)
              THEN RAISE EXCEPTION 'FX_SCOPE_IMMUTABLE'; END IF;
            PERFORM cp6_fin_fx_v1.gate(CASE WHEN TG_OP='DELETE' THEN OLD.tenant_id ELSE NEW.tenant_id END);
            IF TG_TABLE_NAME='series' AND TG_OP='INSERT' THEN
              INSERT INTO cp6_fin_fx_v1.legacy_fences VALUES(NEW.tenant_id)
                ON CONFLICT(tenant_id) DO UPDATE SET tenant_id=EXCLUDED.tenant_id;
            END IF;
            IF TG_OP='DELETE' THEN RETURN OLD; END IF;
            RETURN NEW;
          END $f$;
        CREATE FUNCTION cp6_fin_fx_v1.guard_legacy() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
          SET search_path=pg_catalog,pg_temp AS $f$
          BEGIN
            IF TG_OP<>'INSERT' THEN
              PERFORM cp6_fin_fx_v1.gate(OLD."TenantId");
              INSERT INTO cp6_fin_fx_v1.legacy_fences VALUES(OLD."TenantId")
                ON CONFLICT(tenant_id) DO UPDATE SET tenant_id=EXCLUDED.tenant_id;
              IF EXISTS(SELECT FROM cp6_fin_fx_v1.series WHERE tenant_id=OLD."TenantId" AND quote_currency=upper(btrim(OLD."CurrencyCd")))
                THEN RAISE EXCEPTION 'FX_OWNER_REQUIRED' USING ERRCODE='P0001'; END IF;
            END IF;
            IF TG_OP<>'DELETE' THEN
              PERFORM cp6_fin_fx_v1.gate(NEW."TenantId");
              IF TG_OP='INSERT' OR OLD."TenantId" IS DISTINCT FROM NEW."TenantId" THEN
                INSERT INTO cp6_fin_fx_v1.legacy_fences VALUES(NEW."TenantId")
                  ON CONFLICT(tenant_id) DO UPDATE SET tenant_id=EXCLUDED.tenant_id;
              END IF;
              IF EXISTS(SELECT FROM cp6_fin_fx_v1.series WHERE tenant_id=NEW."TenantId" AND quote_currency=upper(btrim(NEW."CurrencyCd")))
                THEN RAISE EXCEPTION 'FX_OWNER_REQUIRED' USING ERRCODE='P0001'; END IF;
              RETURN NEW;
            END IF;
            RETURN OLD;
          END $f$;
        CREATE TRIGGER fx_legacy_owner BEFORE INSERT OR UPDATE OR DELETE ON public."T_FxRate"
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.guard_legacy();
        CREATE FUNCTION cp6_fin_fx_v1.legacy_registered(t uuid,c text,previous text,all_currencies boolean)
          RETURNS boolean LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
            SELECT EXISTS(SELECT FROM cp6_fin_fx_v1.series WHERE tenant_id=t AND
              (all_currencies OR quote_currency=c OR quote_currency=previous))
          $f$;
        CREATE FUNCTION cp6_fin_fx_v1.legacy_truncate() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
          SET search_path=pg_catalog,pg_temp AS $f$
          DECLARE t uuid;
          BEGIN
            FOR t IN SELECT DISTINCT "TenantId" FROM public."T_FxRate" ORDER BY "TenantId" LOOP
              PERFORM cp6_fin_fx_v1.gate(t);
              INSERT INTO cp6_fin_fx_v1.legacy_fences VALUES(t) ON CONFLICT(tenant_id) DO UPDATE SET tenant_id=EXCLUDED.tenant_id;
            END LOOP;
            IF EXISTS(SELECT FROM public."T_FxRate" old JOIN cp6_fin_fx_v1.series s
                ON s.tenant_id=old."TenantId" AND s.quote_currency=upper(btrim(old."CurrencyCd")))
              THEN RAISE EXCEPTION 'FX_OWNER_REQUIRED'; END IF;
            RETURN NULL;
          END $f$;
        CREATE TRIGGER fx_legacy_truncate BEFORE TRUNCATE ON public."T_FxRate"
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_fin_fx_v1.legacy_truncate();
        CREATE FUNCTION cp6_fin_fx_v1.admission_changed() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
          SET search_path=pg_catalog,pg_temp AS $f$
          BEGIN
            INSERT INTO cp6_fin_fx_v1.scope_events(tenant_id,ledger_id,revision)
              SELECT NEW.tenant_id,NEW.ledger_id,max(revision)+1 FROM cp6_fin_fx_v1.scope_events
              WHERE tenant_id=NEW.tenant_id AND ledger_id=NEW.ledger_id HAVING count(*)>0;
            RETURN NULL;
          END $f$;
        CREATE TRIGGER fx_policy_changed AFTER INSERT OR UPDATE ON cp6_fin_fx_v1.policies
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.admission_changed();
        CREATE TRIGGER fx_basis_changed AFTER INSERT OR UPDATE ON cp6_fin_fx_v1.bases
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.admission_changed();
        CREATE TRIGGER fx_observation_changed AFTER UPDATE ON cp6_fin_fx_v1.source_observations
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.admission_changed();

        DO $setup$
        DECLARE n text;
        BEGIN
          FOREACH n IN ARRAY ARRAY['series','facts','scope_events','observations','outbox'] LOOP
            EXECUTE format('CREATE TRIGGER fx_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_fx_v1.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',n);
          END LOOP;
          FOREACH n IN ARRAY ARRAY['policies','bases','source_observations','qualifications','series'] LOOP
            EXECUTE format('CREATE TRIGGER fx_source_gate BEFORE INSERT OR UPDATE OR DELETE ON cp6_fin_fx_v1.%I
              FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.source_gate()',n);
          END LOOP;
        END $setup$;
        CREATE TRIGGER fx_policy_identity BEFORE UPDATE OF tenant_id,ledger_id,id,base_currency,currencies,rate_type,purposes,
          providers,priorities,date_rule,max_age_days,valid_dates ON cp6_fin_fx_v1.policies
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE FUNCTION cp6_fin_fx_v1.policy_revision() RETURNS trigger LANGUAGE plpgsql
          SET search_path=pg_catalog,pg_temp AS $f$ BEGIN NEW.revision=OLD.revision+1; RETURN NEW; END $f$;
        CREATE TRIGGER fx_policy_revision BEFORE UPDATE ON cp6_fin_fx_v1.policies
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.policy_revision();
        CREATE TRIGGER fx_basis_identity BEFORE UPDATE OF tenant_id,ledger_id,policy_id,id,preparer,label ON cp6_fin_fx_v1.bases
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER fx_policy_history BEFORE DELETE OR TRUNCATE ON cp6_fin_fx_v1.policies
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER fx_basis_history BEFORE DELETE OR TRUNCATE ON cp6_fin_fx_v1.bases
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER fx_observation_identity BEFORE UPDATE OF tenant_id,ledger_id,policy_id,provider,quote_currency,reference,
          rate_date,rate,observed_at ON cp6_fin_fx_v1.source_observations
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER fx_observation_history BEFORE DELETE OR TRUNCATE ON cp6_fin_fx_v1.source_observations
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();

        -- 即使迁移账号设置了默认 ACL，也不把来源维护权留给运行账号。
        DO $acl$
        DECLARE r record;
        BEGIN
          REVOKE ALL ON SCHEMA cp6_fin_fx_v1 FROM PUBLIC;
          REVOKE ALL ON ALL TABLES IN SCHEMA cp6_fin_fx_v1 FROM PUBLIC;
          REVOKE ALL ON ALL SEQUENCES IN SCHEMA cp6_fin_fx_v1 FROM PUBLIC;
          REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_fx_v1 FROM PUBLIC;
          FOR r IN SELECT DISTINCT rolname FROM pg_catalog.pg_roles
            WHERE oid<>current_user::regrole AND NOT rolsuper AND (
              has_schema_privilege(oid,'cp6_fin_fx_v1','USAGE') OR
              EXISTS(SELECT FROM pg_catalog.pg_class c, LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_fin_fx_v1'::regnamespace AND a.grantee=pg_roles.oid) OR
              EXISTS(SELECT FROM pg_catalog.pg_proc p, LATERAL aclexplode(p.proacl) a
                WHERE p.pronamespace='cp6_fin_fx_v1'::regnamespace AND a.grantee=pg_roles.oid))
          LOOP
            EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA cp6_fin_fx_v1 FROM %I',r.rolname);
            EXECUTE format('REVOKE ALL ON ALL SEQUENCES IN SCHEMA cp6_fin_fx_v1 FROM %I',r.rolname);
            EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_fx_v1 FROM %I',r.rolname);
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_fin_fx_v1 FROM %I',r.rolname);
          END LOOP;
          FOR r IN SELECT rolname,has_table_privilege(oid,'cp6_main_owner_v1.operations','INSERT') AS writer
            FROM pg_catalog.pg_roles WHERE NOT rolsuper AND oid<>current_user::regrole
            AND rolname NOT LIKE 'pg\_%'
            AND has_table_privilege(oid,'cp6_fin_mfg_v1.ledgers','SELECT')
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_fin_fx_v1 TO %I',r.rolname);
            EXECUTE format('GRANT SELECT ON cp6_fin_fx_v1.policies,cp6_fin_fx_v1.bases,cp6_fin_fx_v1.source_observations,cp6_fin_fx_v1.qualifications,
              cp6_fin_fx_v1.series,cp6_fin_fx_v1.facts,cp6_fin_fx_v1.scope_events,cp6_fin_fx_v1.observations TO %I',r.rolname);
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_fx_v1.gate(uuid) TO %I',r.rolname);
            IF r.writer THEN
              EXECUTE format('GRANT INSERT ON cp6_fin_fx_v1.series,cp6_fin_fx_v1.facts,cp6_fin_fx_v1.scope_events,
                cp6_fin_fx_v1.observations,cp6_fin_fx_v1.outbox TO %I',r.rolname);
            END IF;
          END LOOP;
          FOR r IN SELECT rolname FROM pg_catalog.pg_roles WHERE NOT rolsuper AND oid<>current_user::regrole
            AND rolname NOT LIKE 'pg\_%' AND has_table_privilege(oid,'cp6_fin_mfg_v1.ledgers','SELECT')
            AND has_table_privilege(oid,'cp6_fin_mfg_v1.members','SELECT') AND has_table_privilege(oid,'cp6_fin_mfg_v1.contexts','SELECT')
          LOOP
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_fx_v1.pin_context(uuid,uuid,uuid,uuid) TO %I',r.rolname);
          END LOOP;
          FOR r IN SELECT rolname FROM pg_catalog.pg_roles WHERE NOT rolsuper AND oid<>current_user::regrole
            AND rolname NOT LIKE 'pg\_%' AND has_any_column_privilege(oid,'public."T_FxRate"','SELECT')
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_fin_fx_v1 TO %I',r.rolname);
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_fx_v1.gate(uuid),cp6_fin_fx_v1.legacy_registered(uuid,text,text,boolean) TO %I',r.rolname);
          END LOOP;
        END $acl$;
        INSERT INTO public."Sys_MenuAction"("Id","TenantId","MenuId","ActionCode","ActionName","Sort","CreateDate")
        SELECT gen_random_uuid(),t."Id",m."MenuId",a.code,a.label,100,LOCALTIMESTAMP FROM public."Sys_Tenants" t
          JOIN public."Sys_Menus" m ON m."MenuKey"='erp-fx-rate'
          CROSS JOIN (VALUES ('read','读取汇率资料'),('source-read','读取汇率专业依据'),('history','查询汇率原件'),
            ('draft','制作汇率版本'),('submit','送审汇率版本'),('review','复核汇率内容'),('release','发布汇率版本'),
            ('suspend','暂停汇率'),('retire','退休汇率'),('restore-request','申请恢复汇率'),
            ('restore-review','独立复核汇率恢复'),('restore-execute','执行汇率恢复'),('resolve','查询适用汇率')) a(code,label)
          ON CONFLICT DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("汇率资料原件仅允许前滚。");
}
