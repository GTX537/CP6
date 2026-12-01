using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261201070000_MesExecutionIntent")]
public sealed class MesExecutionIntent : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_mes_execution_v1;
        CREATE TABLE cp6_mes_execution_v1.intents (
          environment_id uuid NOT NULL, tenant_id uuid NOT NULL, initiating_owner text NOT NULL CHECK (initiating_owner='Main.Plm.EngineeringReleaseDispatch/1'), execution_key varchar(128) NOT NULL,
          actor_id uuid NOT NULL, reserved_root uuid NOT NULL UNIQUE, evidence_mode text NOT NULL CHECK(evidence_mode IN ('DEMO','REAL')),
          dispatch_id uuid NOT NULL,
          site_id uuid NOT NULL, scope_from numeric(21,8) NOT NULL, scope_to numeric(21,8) NOT NULL, unit varchar(32) NOT NULL,
          input bytea NOT NULL, digest text NOT NULL, registered_at timestamptz NOT NULL DEFAULT statement_timestamp(),
          PRIMARY KEY (tenant_id, initiating_owner, execution_key),
          CHECK (scope_from >= 0 AND scope_to > scope_from),
          CHECK (octet_length(input) BETWEEN 1 AND 16384 AND digest=encode(sha256(input),'hex'))
        );
        CREATE INDEX execution_origin ON cp6_mes_execution_v1.intents(tenant_id, dispatch_id, site_id, scope_from, scope_to);
        CREATE TABLE cp6_mes_execution_v1.closures (
          reserved_root uuid PRIMARY KEY REFERENCES cp6_mes_execution_v1.intents(reserved_root),
          actor_id uuid NOT NULL, closed_at timestamptz NOT NULL DEFAULT statement_timestamp()
        );
        -- 锁定已登记的准确意图。调用者只需执行权，无须直接更新不可变原件。
        CREATE FUNCTION cp6_mes_execution_v1.hold(uuid,uuid,text) RETURNS void
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $fn$
          SELECT FROM cp6_mes_execution_v1.intents
          WHERE environment_id=$1 AND tenant_id=$2 AND execution_key=$3 FOR UPDATE
        $fn$;
        CREATE FUNCTION cp6_mes_execution_v1.immutable() RETURNS trigger LANGUAGE plpgsql AS $fn$
        BEGIN RAISE EXCEPTION 'MES_EXECUTION_INTENT_IMMUTABLE'; END $fn$;
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_mes_execution_v1.intents
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_mes_execution_v1.immutable();
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_mes_execution_v1.closures
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_mes_execution_v1.immutable();
        REVOKE ALL ON SCHEMA cp6_mes_execution_v1 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_mes_execution_v1 FROM PUBLIC;
        REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_mes_execution_v1 FROM PUBLIC;
        DO $grant$ DECLARE role_name name; BEGIN
          FOR role_name IN SELECT r.rolname FROM pg_catalog.pg_roles r
            WHERE NOT r.rolsuper AND r.rolname !~ '^pg_' AND pg_catalog.has_table_privilege(r.oid,'public."T_WorkOrder"','SELECT')
              AND pg_catalog.has_table_privilege(r.oid,'cp6_main_owner_v1.operations','SELECT')
          LOOP
            EXECUTE pg_catalog.format('GRANT USAGE ON SCHEMA cp6_mes_execution_v1 TO %I',role_name);
            EXECUTE pg_catalog.format('GRANT SELECT ON cp6_mes_execution_v1.intents, cp6_mes_execution_v1.closures TO %I',role_name);
            -- 从原操作日志追加权和准确工程来源列的读权识别意图写者。旧工单仅供查询预留根。
            IF pg_catalog.has_table_privilege(role_name,'cp6_main_owner_v1.operations','INSERT')
               AND NOT EXISTS (
                 SELECT FROM pg_catalog.unnest(ARRAY['environment_id','tenant_id','operation_id','baseline_id','payload','digest']) AS src(col)
                 WHERE NOT pg_catalog.has_column_privilege(role_name,'cp6_engineering_baseline_v1.release_intents',src.col,'SELECT'))
               AND NOT EXISTS (
                 SELECT FROM pg_catalog.unnest(ARRAY['environment_id','tenant_id','baseline_id','digest']) AS src(col)
                 WHERE NOT pg_catalog.has_column_privilege(role_name,'cp6_engineering_baseline_v1.baselines',src.col,'SELECT')) THEN
              EXECUTE pg_catalog.format('GRANT INSERT ON cp6_mes_execution_v1.intents, cp6_mes_execution_v1.closures TO %I',role_name);
              EXECUTE pg_catalog.format('GRANT EXECUTE ON FUNCTION cp6_mes_execution_v1.hold(uuid,uuid,text) TO %I',role_name);
            END IF;
          END LOOP;
        END $grant$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("执行意图必须保留原键，通过前向迁移修订。");
}
