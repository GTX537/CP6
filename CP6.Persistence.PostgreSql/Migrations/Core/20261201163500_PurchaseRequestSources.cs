using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261201163500_PurchaseRequestSources")]
public sealed class PurchaseRequestSources : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        SET LOCAL search_path = cp6_main_owner_v1, pg_catalog;
        -- 部署登记固定环境与租户。业务登录只读取政策、服务路由与专业命名空间。
        CREATE TABLE pr_installations (
          tenant_id uuid PRIMARY KEY, environment_id text COLLATE "C" NOT NULL CHECK(environment_id <> ''),
          UNIQUE(tenant_id,environment_id));
        CREATE TABLE pr_access (
          tenant_id uuid NOT NULL REFERENCES pr_installations, subject uuid NOT NULL, legal text NOT NULL, site text NOT NULL,
          policy_id uuid NOT NULL, revision text NOT NULL, requester jsonb, department jsonb, business_date date NOT NULL,
          valid_until timestamptz NOT NULL, can_read boolean NOT NULL, can_draft boolean NOT NULL, can_claim boolean NOT NULL,
          PRIMARY KEY(tenant_id,subject,legal,site));
        CREATE TABLE pr_manual_options (
          tenant_id uuid NOT NULL REFERENCES pr_installations, policy_id uuid NOT NULL, policy_revision text NOT NULL,
          option_id uuid NOT NULL, item text NOT NULL, uom text NOT NULL, purpose text NOT NULL, technical jsonb NOT NULL,
          estimate jsonb NOT NULL, supplier jsonb, finance_context uuid,
          availability text NOT NULL DEFAULT 'AVAILABLE' CHECK(availability IN ('AVAILABLE','BLOCKED','STALE')),
          unavailable_reason text, disclose_value boolean NOT NULL DEFAULT true,
          PRIMARY KEY(tenant_id,policy_id,policy_revision,option_id));
        CREATE TABLE pr_planning_routes (
          tenant_id uuid NOT NULL REFERENCES pr_installations, issuer text NOT NULL, client text NOT NULL,
          subject uuid NOT NULL, enabled boolean NOT NULL, PRIMARY KEY(tenant_id,issuer,client), UNIQUE(tenant_id,subject));
        CREATE TABLE pr_source_registry (
          tenant_id uuid NOT NULL REFERENCES pr_installations, allocation jsonb NOT NULL, legal text NOT NULL, site text NOT NULL,
          registry_body text NOT NULL, namespace_body text NOT NULL, valid_until timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,allocation));

        CREATE TABLE pr_numbers (
          tenant_id uuid NOT NULL REFERENCES pr_installations, business_date date NOT NULL, last_number bigint NOT NULL,
          PRIMARY KEY(tenant_id,business_date));
        CREATE TABLE pr_heads (
          tenant_id uuid NOT NULL REFERENCES pr_installations, pr_id uuid NOT NULL, pr_no text NOT NULL,
          creator uuid NOT NULL, legal text NOT NULL, site text NOT NULL, department jsonb, business_revision bigint NOT NULL CHECK(business_revision>0),
          approval text NOT NULL DEFAULT 'NOT_SUBMITTED', document_state text NOT NULL DEFAULT 'DRAFT', created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(tenant_id,pr_id), UNIQUE(tenant_id,pr_no));
        CREATE TABLE pr_revisions (
          tenant_id uuid NOT NULL, pr_id uuid NOT NULL, revision bigint NOT NULL, body bytea NOT NULL, digest jsonb NOT NULL,
          PRIMARY KEY(tenant_id,pr_id,revision), FOREIGN KEY(tenant_id,pr_id) REFERENCES pr_heads);
        CREATE TABLE pr_lines (
          tenant_id uuid NOT NULL, pr_id uuid NOT NULL, revision bigint NOT NULL, line_id uuid NOT NULL,
          line_no integer NOT NULL CHECK(line_no>0), item text NOT NULL, uom text NOT NULL, quantity numeric(21,8) NOT NULL CHECK(quantity>0),
          body jsonb NOT NULL, PRIMARY KEY(tenant_id,pr_id,revision,line_id), UNIQUE(tenant_id,pr_id,revision,line_no),
          FOREIGN KEY(tenant_id,pr_id,revision) REFERENCES pr_revisions);
        CREATE TABLE pr_roots (
          tenant_id uuid NOT NULL, root_id uuid NOT NULL, owner text NOT NULL, root_key text NOT NULL, generation text NOT NULL,
          source_ref jsonb NOT NULL, quantity numeric(21,8) NOT NULL CHECK(quantity>0), uom text NOT NULL,
          source_portion bytea NOT NULL, source_digest bytea NOT NULL,
          PRIMARY KEY(tenant_id,root_id), UNIQUE(tenant_id,owner,root_key,generation), UNIQUE(tenant_id,source_ref));
        CREATE TABLE pr_shares (
          tenant_id uuid NOT NULL, grant_id uuid NOT NULL, root_id uuid NOT NULL, quantity numeric(21,8) NOT NULL CHECK(quantity>0),
          uom text NOT NULL, provenance jsonb NOT NULL, state text NOT NULL DEFAULT 'FREE'
              CHECK(state IN ('FREE','PROTECTED','EXECUTED','UNKNOWN','RETURNED','BLOCKED')),
          version bigint NOT NULL DEFAULT 1 CHECK(version>0), PRIMARY KEY(tenant_id,grant_id),
          FOREIGN KEY(tenant_id,root_id) REFERENCES pr_roots);
        CREATE TABLE pr_assignments (
          tenant_id uuid NOT NULL, pr_id uuid NOT NULL, revision bigint NOT NULL, line_id uuid NOT NULL, grant_id uuid NOT NULL,
          PRIMARY KEY(tenant_id,pr_id,revision,line_id,grant_id), UNIQUE(tenant_id,grant_id,revision),
          FOREIGN KEY(tenant_id,grant_id) REFERENCES pr_shares,
          FOREIGN KEY(tenant_id,pr_id,revision,line_id) REFERENCES pr_lines);
        CREATE TABLE pr_slots (
          tenant_id uuid NOT NULL, subject uuid NOT NULL, source_kind text NOT NULL CHECK(source_kind IN ('MANUAL','PLAN')),
          command_id uuid NOT NULL, natural_key jsonb NOT NULL, pr_id uuid NOT NULL, request_bytes bytea NOT NULL,
          PRIMARY KEY(tenant_id,subject,source_kind,command_id), UNIQUE(tenant_id,source_kind,natural_key),
          FOREIGN KEY(tenant_id,pr_id) REFERENCES pr_heads);
        CREATE TABLE pr_claims (
          tenant_id uuid NOT NULL, claim_id uuid NOT NULL, grant_id uuid NOT NULL, expected_version bigint NOT NULL,
          subject uuid NOT NULL, valid_until timestamptz NOT NULL, PRIMARY KEY(tenant_id,claim_id), UNIQUE(tenant_id,grant_id,expected_version),
          FOREIGN KEY(tenant_id,grant_id) REFERENCES pr_shares);
        CREATE TABLE pr_outbox (
          tenant_id uuid NOT NULL, event_id uuid NOT NULL, pr_id uuid NOT NULL, body bytea NOT NULL,
          PRIMARY KEY(tenant_id,event_id), FOREIGN KEY(tenant_id,pr_id) REFERENCES pr_heads);

        -- 调用方可在保护份额后继续工作。提交点再次核对原凭证与授权的最早截止时间。
        CREATE FUNCTION pr_claim_deadline() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $f$
          BEGIN
            IF NEW.valid_until <= clock_timestamp() THEN RAISE EXCEPTION 'SOURCE_AUTHORITY_EXPIRED'; END IF;
            RETURN NULL;
          END $f$;
        CREATE CONSTRAINT TRIGGER pr_claim_deadline AFTER INSERT ON pr_claims DEFERRABLE INITIALLY DEFERRED
          FOR EACH ROW EXECUTE FUNCTION cp6_main_owner_v1.pr_claim_deadline();
        REVOKE ALL ON FUNCTION pr_claim_deadline() FROM PUBLIC;

        -- 普通登录无需对权限来源持有 UPDATE；共同参与者取得的行锁由外层事务释放。
        CREATE FUNCTION pr_access_for(uuid,uuid) RETURNS SETOF cp6_main_owner_v1.pr_access
          LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
          SELECT * FROM cp6_main_owner_v1.pr_access WHERE tenant_id=$1 AND subject=$2 ORDER BY legal,site FOR SHARE $f$;
        CREATE FUNCTION pr_route_for(uuid,text,text) RETURNS SETOF cp6_main_owner_v1.pr_planning_routes
          LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
          SELECT * FROM cp6_main_owner_v1.pr_planning_routes WHERE tenant_id=$1 AND issuer=$2 AND client=$3 FOR SHARE $f$;
        CREATE FUNCTION pr_registry_for(uuid,jsonb) RETURNS SETOF cp6_main_owner_v1.pr_source_registry
          LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
          SELECT * FROM cp6_main_owner_v1.pr_source_registry WHERE tenant_id=$1 AND allocation=$2 FOR SHARE $f$;
        CREATE FUNCTION pr_options_for(uuid,uuid,text) RETURNS SETOF cp6_main_owner_v1.pr_manual_options
          LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
          SELECT * FROM cp6_main_owner_v1.pr_manual_options WHERE tenant_id=$1 AND policy_id=$2 AND policy_revision=$3
          ORDER BY option_id FOR SHARE $f$;
        CREATE FUNCTION pr_credential_until(uuid,text,text,text) RETURNS timestamptz
          LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
          DECLARE until_at timestamptz;
          BEGIN
            SELECT "ExpiresAtUtc" INTO until_at FROM crm_identity."ServiceToken"
              WHERE "TenantId"=$1 AND "Issuer"=$2 AND "ClientId"=$3 AND "Jti"=$4
                AND "RevokedAtUtc" IS NULL AND "ExpiresAtUtc">clock_timestamp() FOR SHARE;
            RETURN until_at;
          END $f$;
        REVOKE ALL ON pr_installations,pr_access,pr_manual_options,pr_planning_routes,pr_source_registry,pr_numbers,pr_heads,
          pr_revisions,pr_lines,pr_roots,pr_shares,pr_assignments,pr_slots,pr_claims,pr_outbox FROM PUBLIC;
        REVOKE ALL ON FUNCTION pr_access_for(uuid,uuid),pr_route_for(uuid,text,text),pr_registry_for(uuid,jsonb),
          pr_options_for(uuid,uuid,text),pr_credential_until(uuid,text,text,text) FROM PUBLIC;

        DO $grant$
        DECLARE recipient record; tab text;
        BEGIN
          FOREACH tab IN ARRAY ARRAY['pr_installations','pr_revisions','pr_lines','pr_roots','pr_assignments','pr_slots','pr_claims','pr_outbox'] LOOP
            EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_main_owner_v1.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',tab);
          END LOOP;
          FOR recipient IN SELECT rolname AS name FROM pg_catalog.pg_roles
            WHERE NOT rolsuper AND has_schema_privilege(oid,'cp6_main_owner_v1','USAGE')
              AND has_table_privilege(oid,'cp6_main_owner_v1.operations','SELECT') LOOP
            EXECUTE format('GRANT EXECUTE ON FUNCTION pr_access_for(uuid,uuid), pr_route_for(uuid,text,text),
              pr_registry_for(uuid,jsonb),pr_options_for(uuid,uuid,text),pr_credential_until(uuid,text,text,text) TO %I',recipient.name);
            EXECUTE format('GRANT SELECT ON pr_installations,pr_heads,pr_revisions,pr_lines,pr_roots,
              pr_shares,pr_assignments,pr_slots,pr_claims,pr_outbox TO %I',recipient.name);
            IF has_table_privilege(recipient.name,'cp6_main_owner_v1.operations','INSERT') THEN
              EXECUTE format('GRANT INSERT ON pr_heads,pr_revisions,pr_lines,pr_roots,pr_shares,pr_assignments,
                pr_slots,pr_claims,pr_outbox TO %I',recipient.name);
              EXECUTE format('GRANT SELECT,INSERT,UPDATE(last_number) ON pr_numbers TO %I',recipient.name);
              EXECUTE format('GRANT UPDATE(state,version) ON pr_shares TO %I',recipient.name);
              EXECUTE format('GRANT EXECUTE ON FUNCTION pr_claim_deadline() TO %I',recipient.name);
            END IF;
          END LOOP;
        END $grant$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("采购申请、原来源和命令原件须通过前向迁移保留。");
}
