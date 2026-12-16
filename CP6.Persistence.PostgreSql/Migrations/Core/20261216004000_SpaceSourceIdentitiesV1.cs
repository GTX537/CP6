using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261216004000_SpaceSourceIdentitiesV1")]
public sealed class SpaceSourceIdentitiesV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_space_source_v1;
        REVOKE ALL ON SCHEMA cp6_space_source_v1 FROM PUBLIC;
        -- 只存不可变 Main 操作原件的索引。观察次序、源修订、原生值及非法原文各自独立。
        CREATE TABLE cp6_space_source_v1.observations (
            tenant_id uuid NOT NULL,
            site_id uuid NOT NULL,
            source_id uuid NOT NULL,
            observation_no bigint NOT NULL CHECK (observation_no > 0),
            operation_id uuid NOT NULL,
            native_version text COLLATE "C",
            invalid_native text COLLATE "C",
            source_revision bigint CHECK (source_revision > 0),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id, site_id, source_id, observation_no),
            UNIQUE (tenant_id, operation_id),
            CHECK (invalid_native IS NULL OR
                (invalid_native IS NOT DISTINCT FROM native_version AND source_revision IS NULL)),
            CHECK (source_revision IS NULL OR
                (native_version IS NOT NULL AND native_version ~ '^[1-9][0-9]{0,18}$'
                 AND (length(native_version)<19 OR native_version<='9223372036854775807')))
        );
        CREATE INDEX observations_revision_idx ON cp6_space_source_v1.observations
            (tenant_id, site_id, source_id, source_revision, observation_no DESC)
            WHERE source_revision IS NOT NULL;
        REVOKE ALL ON cp6_space_source_v1.observations FROM PUBLIC;

        DO $$
        DECLARE r record;
        BEGIN
          FOR r IN SELECT DISTINCT a.grantee FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                   WHERE n.nspname='cp6_space_source_v1' AND a.grantee NOT IN (0,n.nspowner)
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_space_source_v1 FROM %I',pg_get_userbyid(r.grantee));
          END LOOP;
          FOR r IN SELECT DISTINCT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                   WHERE c.oid='cp6_space_source_v1.observations'::regclass AND a.grantee NOT IN (0,c.relowner)
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_space_source_v1.observations FROM %I',pg_get_userbyid(r.grantee));
          END LOOP;
          FOR r IN SELECT a.grantee,a.privilege_type,a.is_grantable
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
            WHERE c.oid='cp6_main_owner_v1.operations'::regclass AND a.grantee<>0
              AND a.privilege_type IN ('SELECT','INSERT')
              AND (a.grantee=n.nspowner OR EXISTS (
                  SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=a.grantee AND s.privilege_type='USAGE'))
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_space_source_v1 TO %I',pg_get_userbyid(r.grantee));
            EXECUTE format('GRANT %s ON cp6_space_source_v1.observations TO %I%s',r.privilege_type,
                pg_get_userbyid(r.grantee),CASE WHEN r.is_grantable THEN ' WITH GRANT OPTION' ELSE '' END);
          END LOOP;
        END $$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("空间源身份原件只允许前滚。");
}
