using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261202030000_FxBusinessUseV1")]
public sealed class FxBusinessUseV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        -- 保留存量小数原尺度，容纳作为订单原件写入的精确新汇率。
        ALTER TABLE public."T_Order" ALTER COLUMN "FxRate" TYPE numeric;
        ALTER TABLE public."T_Order" ADD CONSTRAINT order_fx_rate_exact
          CHECK ("FxRate" > -10000000000000000 AND "FxRate" < 10000000000000000 AND scale("FxRate") <= 12);

        CREATE TABLE cp6_fin_fx_v1.consumer_registrations (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL,
          route_key text NOT NULL, subject_key text NOT NULL, policy_id uuid NOT NULL,
          purpose text NOT NULL CHECK(purpose IN ('QUOTE_ESTIMATE','TRANSACTION_FREEZE')),
          revision bigint NOT NULL CHECK(revision>0), enabled boolean NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,id),
          UNIQUE(tenant_id,ledger_id,route_key,subject_key,policy_id,purpose),
          FOREIGN KEY(tenant_id,ledger_id,policy_id) REFERENCES cp6_fin_fx_v1.policies);
        CREATE TABLE cp6_fin_fx_v1.use_fences (tenant_id uuid PRIMARY KEY, revision bigint NOT NULL);

        -- 串行事务即使在等锁前已有快照，遇到期间变更的汇率头也必须整笔重试。
        CREATE FUNCTION cp6_fin_fx_v1.use_gate(t uuid) RETURNS void
          LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
        BEGIN
          PERFORM cp6_fin_fx_v1.gate(t);
          INSERT INTO cp6_fin_fx_v1.use_fences AS f VALUES(t,1)
            ON CONFLICT(tenant_id) DO UPDATE SET revision=f.revision+1;
        END $f$;
        CREATE FUNCTION cp6_fin_fx_v1.advance_use_gate() RETURNS trigger
          LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
        BEGIN
          PERFORM cp6_fin_fx_v1.use_gate(CASE WHEN TG_OP='DELETE' THEN OLD.tenant_id ELSE NEW.tenant_id END);
          RETURN NULL;
        END $f$;
        CREATE FUNCTION cp6_fin_fx_v1.require_use_transaction() RETURNS trigger
          LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $f$
        BEGIN
          IF NEW.uow IS DISTINCT FROM pg_catalog.pg_current_xact_id()
            THEN RAISE EXCEPTION 'ADOPTION_UNPROVEN'; END IF;
          RETURN NEW;
        END $f$;
        CREATE TRIGGER fx_use_current AFTER INSERT ON cp6_fin_fx_v1.scope_events
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.advance_use_gate();
        CREATE TRIGGER fx_use_registration_scope BEFORE INSERT OR UPDATE OR DELETE ON cp6_fin_fx_v1.consumer_registrations
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.source_gate();
        CREATE TRIGGER fx_use_registration_version BEFORE UPDATE ON cp6_fin_fx_v1.consumer_registrations
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.policy_revision();
        CREATE TRIGGER fx_use_registration_current AFTER INSERT OR UPDATE OR DELETE ON cp6_fin_fx_v1.consumer_registrations
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.advance_use_gate();
        CREATE TRIGGER fx_use_qualification_current AFTER INSERT OR UPDATE OR DELETE ON cp6_fin_fx_v1.qualifications
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.advance_use_gate();

        CREATE TABLE cp6_fin_fx_v1.consumer_intents (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, uow xid8 NOT NULL DEFAULT pg_current_xact_id(),
          owner text NOT NULL, route_key text NOT NULL, actor_id uuid NOT NULL, command_id uuid NOT NULL,
          effect_key uuid NOT NULL, purpose text NOT NULL, selection_id uuid NOT NULL,
          result_id uuid NOT NULL, body bytea NOT NULL, digest text NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,id), UNIQUE(tenant_id,ledger_id,id,uow),
          UNIQUE(tenant_id,ledger_id,owner,route_key,actor_id,command_id),
          UNIQUE(tenant_id,ledger_id,owner,effect_key,purpose),
          FOREIGN KEY(tenant_id,ledger_id,selection_id) REFERENCES cp6_fin_fx_v1.observations);
        CREATE TABLE cp6_fin_fx_v1.business_uses (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, uow xid8 NOT NULL DEFAULT pg_current_xact_id(),
          body bytea NOT NULL, digest text NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,id), UNIQUE(tenant_id,ledger_id,id,uow),
          FOREIGN KEY(tenant_id,ledger_id,id,uow) REFERENCES cp6_fin_fx_v1.consumer_intents(tenant_id,ledger_id,id,uow));
        CREATE TABLE cp6_fin_fx_v1.consumer_results (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, uow xid8 NOT NULL DEFAULT pg_current_xact_id(),
          body bytea NOT NULL, digest text NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,id), UNIQUE(tenant_id,ledger_id,id,uow),
          FOREIGN KEY(tenant_id,ledger_id,id,uow) REFERENCES cp6_fin_fx_v1.business_uses(tenant_id,ledger_id,id,uow));
        CREATE TABLE cp6_fin_fx_v1.use_bindings (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, uow xid8 NOT NULL DEFAULT pg_current_xact_id(),
          body bytea NOT NULL, digest text NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,id), UNIQUE(tenant_id,ledger_id,id,uow),
          FOREIGN KEY(tenant_id,ledger_id,id,uow) REFERENCES cp6_fin_fx_v1.consumer_results(tenant_id,ledger_id,id,uow));
        -- 延迟到外层 COMMIT 检查。只有意图或 Use 的事务无法提交。
        ALTER TABLE cp6_fin_fx_v1.consumer_intents ADD FOREIGN KEY(tenant_id,ledger_id,id,uow)
          REFERENCES cp6_fin_fx_v1.use_bindings(tenant_id,ledger_id,id,uow) DEFERRABLE INITIALLY DEFERRED;

        DO $acl$
        DECLARE n text; r record;
        BEGIN
          FOREACH n IN ARRAY ARRAY['consumer_intents','business_uses','consumer_results','use_bindings'] LOOP
            EXECUTE format('CREATE TRIGGER fx_use_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_fx_v1.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',n);
            EXECUTE format('CREATE TRIGGER fx_use_uow BEFORE INSERT ON cp6_fin_fx_v1.%I
              FOR EACH ROW EXECUTE FUNCTION cp6_fin_fx_v1.require_use_transaction()',n);
          END LOOP;
          FOREACH n IN ARRAY ARRAY['consumer_registrations','use_fences','consumer_intents','business_uses','consumer_results','use_bindings'] LOOP
            EXECUTE format('REVOKE ALL ON cp6_fin_fx_v1.%I FROM PUBLIC',n);
            FOR r IN SELECT DISTINCT rolname FROM pg_catalog.pg_roles
                JOIN pg_catalog.pg_class c ON c.relnamespace='cp6_fin_fx_v1'::regnamespace AND c.relname=n,
                LATERAL pg_catalog.aclexplode(c.relacl) a WHERE a.grantee=pg_roles.oid AND pg_roles.oid<>current_user::regrole
            LOOP
              EXECUTE format('REVOKE ALL ON cp6_fin_fx_v1.%I FROM %I',n,r.rolname);
            END LOOP;
          END LOOP;
          REVOKE ALL ON FUNCTION cp6_fin_fx_v1.use_gate(uuid),cp6_fin_fx_v1.advance_use_gate(),
            cp6_fin_fx_v1.require_use_transaction() FROM PUBLIC;
          FOR r IN SELECT DISTINCT roles.rolname FROM pg_catalog.pg_roles roles
              JOIN pg_catalog.pg_proc p ON p.pronamespace='cp6_fin_fx_v1'::regnamespace,
              LATERAL pg_catalog.aclexplode(p.proacl) a
              WHERE a.grantee=roles.oid AND roles.oid<>current_user::regrole
                AND p.proname IN ('use_gate','advance_use_gate','require_use_transaction')
          LOOP
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_fin_fx_v1.use_gate(uuid),cp6_fin_fx_v1.advance_use_gate(),
                cp6_fin_fx_v1.require_use_transaction() FROM %I',r.rolname);
          END LOOP;
          FOR r IN SELECT rolname FROM pg_catalog.pg_roles WHERE NOT rolsuper AND oid<>current_user::regrole
            AND rolname NOT LIKE 'pg\_%' AND has_table_privilege(oid,'cp6_fin_fx_v1.policies','SELECT')
            AND has_table_privilege(oid,'cp6_main_owner_v1.operations','INSERT')
          LOOP
            EXECUTE format('GRANT SELECT ON cp6_fin_fx_v1.consumer_registrations,cp6_fin_fx_v1.consumer_intents,
              cp6_fin_fx_v1.business_uses,cp6_fin_fx_v1.consumer_results,cp6_fin_fx_v1.use_bindings TO %I',r.rolname);
            EXECUTE format('GRANT INSERT ON cp6_fin_fx_v1.consumer_intents,cp6_fin_fx_v1.business_uses,
              cp6_fin_fx_v1.consumer_results,cp6_fin_fx_v1.use_bindings TO %I',r.rolname);
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_fx_v1.use_gate(uuid) TO %I',r.rolname);
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("业务汇率使用原件仅允许前滚。");
}
