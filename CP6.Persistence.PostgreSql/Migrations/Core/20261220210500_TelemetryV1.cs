using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220210500_TelemetryV1")]
public sealed class TelemetryV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_telemetry_v1;
        REVOKE ALL ON SCHEMA cp6_telemetry_v1 FROM PUBLIC;
        -- 只有专业发行方可以追加绑定与批准版本。既有匿名流保留在原表，绝不按创建人推断来源。
        CREATE TABLE cp6_telemetry_v1.streams(
          tenant uuid NOT NULL, environment uuid NOT NULL, stream uuid NOT NULL, site text NOT NULL,
          warehouse text NOT NULL, location text NOT NULL, sensor text NOT NULL, kind text NOT NULL,
          unit text NOT NULL, mode text NOT NULL CHECK(mode IN ('REAL','SIMULATION')),
          adapter text NOT NULL, principal uuid NOT NULL, device text NOT NULL, origin text NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant,environment,stream),
          UNIQUE(tenant,environment,site,mode,adapter,sensor),
          CHECK(kind IN ('TEMP','HUMID','SHOCK','SHELF') AND length(sensor) BETWEEN 1 AND 100)
        );
        CREATE TABLE cp6_telemetry_v1.profiles(
          tenant uuid NOT NULL, environment uuid NOT NULL, stream uuid NOT NULL,
          revision bigint NOT NULL CHECK(revision>0), original bytea NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant,environment,stream,revision),
          FOREIGN KEY(tenant,environment,stream) REFERENCES cp6_telemetry_v1.streams
        );
        -- stream 外键固定站点、模式、适配器及传感器。ordinal 在同一认证根内分配，回滚不发布页界。
        CREATE TABLE cp6_telemetry_v1.readings(
          tenant uuid NOT NULL, environment uuid NOT NULL, stream uuid NOT NULL, revision bigint NOT NULL,
          reading uuid NOT NULL, session_id text NOT NULL, event_id text NOT NULL,
          ordinal bigint NOT NULL CHECK(ordinal>0), read_at timestamptz NOT NULL, received_at timestamptz NOT NULL,
          promoted boolean NOT NULL, quality text NOT NULL, policy_revision text NOT NULL,
          input bytea NOT NULL, original bytea NOT NULL,
          PRIMARY KEY(tenant,environment,stream,reading),
          UNIQUE(tenant,environment,stream,session_id,event_id),
          UNIQUE(tenant,environment,stream,ordinal),
          FOREIGN KEY(tenant,environment,stream,revision) REFERENCES cp6_telemetry_v1.profiles
        );
        CREATE INDEX telemetry_history ON cp6_telemetry_v1.readings(tenant,environment,stream,read_at DESC,reading DESC);
        CREATE INDEX telemetry_current ON cp6_telemetry_v1.readings(tenant,environment,stream,ordinal DESC) WHERE promoted;
        CREATE TABLE cp6_telemetry_v1.alarms(
          tenant uuid NOT NULL, environment uuid NOT NULL, stream uuid NOT NULL, alarm uuid NOT NULL,
          revision bigint NOT NULL CHECK(revision>0), trigger_reading uuid NOT NULL, relevant_reading uuid NOT NULL,
          original bytea NOT NULL, PRIMARY KEY(tenant,environment,stream,alarm,revision),
          FOREIGN KEY(tenant,environment,stream,trigger_reading) REFERENCES cp6_telemetry_v1.readings,
          FOREIGN KEY(tenant,environment,stream,relevant_reading) REFERENCES cp6_telemetry_v1.readings
        );
        DO $acl$
        DECLARE r record; obj regclass;
        BEGIN
          FOR r IN SELECT DISTINCT p.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            JOIN pg_roles p ON p.oid=a.grantee WHERE n.nspname='cp6_telemetry_v1' AND a.grantee<>n.nspowner
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_telemetry_v1 FROM %I',r.rolname);
          END LOOP;
          FOR obj IN SELECT oid FROM pg_class WHERE relnamespace='cp6_telemetry_v1'::regnamespace AND relkind='r'
          LOOP
            EXECUTE format('REVOKE ALL ON %s FROM PUBLIC',obj);
            FOR r IN SELECT DISTINCT p.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles p ON p.oid=a.grantee WHERE c.oid=obj AND a.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON %s FROM %I',obj,r.rolname);
            END LOOP;
            EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON %s
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',obj);
          END LOOP;
          FOR r IN SELECT p.rolname, count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='INSERT')=2 AS writable
            FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles p ON p.oid=a.grantee
            WHERE c.oid IN ('public."T_IotSensorReading"'::regclass,'cp6_main_owner_v1.operations'::regclass)
            GROUP BY p.rolname HAVING count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='SELECT')=2
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_telemetry_v1 TO %I',r.rolname);
            EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA cp6_telemetry_v1 TO %I',r.rolname);
            IF r.writable THEN
              EXECUTE format('GRANT INSERT ON cp6_telemetry_v1.readings,cp6_telemetry_v1.alarms TO %I',r.rolname);
            END IF;
          END LOOP;
        END $acl$;
        CREATE TRIGGER source_gate BEFORE INSERT ON cp6_telemetry_v1.streams
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER source_gate BEFORE INSERT ON cp6_telemetry_v1.profiles
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("遥测读数和告警原件只允许前滚。");
}
