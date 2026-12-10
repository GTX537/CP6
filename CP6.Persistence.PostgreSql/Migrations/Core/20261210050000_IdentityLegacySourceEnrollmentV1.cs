using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261210050000_IdentityLegacySourceEnrollmentV1")]
public sealed class IdentityLegacySourceEnrollmentV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_identity_legacy_v1;

        -- 只有原件保管方可追加历史映射。迁移不会从当前配置生成历史证明。
        CREATE TABLE cp6_identity_legacy_v1.legacy_source_evidence(
          tenant_id uuid NOT NULL,
          owner_approval_ref bytea NOT NULL CHECK(octet_length(owner_approval_ref)>0),
          owner_approval_sha256 bytea GENERATED ALWAYS AS (sha256(owner_approval_ref)) STORED UNIQUE,
          binding_bytes bytea NOT NULL,
          snapshot_manifest_sha256 bytea NOT NULL CHECK(octet_length(snapshot_manifest_sha256)=32),
          PRIMARY KEY(tenant_id,owner_approval_sha256));

        CREATE TABLE cp6_identity_legacy_v1.legacy_enrollments(
          tenant_id uuid PRIMARY KEY REFERENCES cp6_identity_source_v1.registrations,
          owner_approval_sha256 bytea NOT NULL,
          operation_hash bytea NOT NULL CHECK(operation_hash=sha256(operation_bytes)),
          operation_bytes bytea NOT NULL,
          input_bytes bytea NOT NULL,
          actor_id uuid NOT NULL,
          actor_tenant uuid NOT NULL,
          result_bytes bytea NOT NULL,
          FOREIGN KEY(tenant_id,owner_approval_sha256)
            REFERENCES cp6_identity_legacy_v1.legacy_source_evidence(tenant_id,owner_approval_sha256));

        CREATE FUNCTION cp6_identity_legacy_v1.reject_mutation() RETURNS trigger
          LANGUAGE plpgsql SET search_path=pg_catalog AS $immutable$
        BEGIN
          RAISE EXCEPTION 'C02_SOURCE_HISTORY_IMMUTABLE' USING ERRCODE='23514';
        END $immutable$;

        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE ON cp6_identity_legacy_v1.legacy_source_evidence
          FOR EACH ROW EXECUTE FUNCTION cp6_identity_legacy_v1.reject_mutation();
        CREATE TRIGGER no_truncate BEFORE TRUNCATE ON cp6_identity_legacy_v1.legacy_source_evidence
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_identity_legacy_v1.reject_mutation();
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE ON cp6_identity_legacy_v1.legacy_enrollments
          FOR EACH ROW EXECUTE FUNCTION cp6_identity_legacy_v1.reject_mutation();
        CREATE TRIGGER no_truncate BEFORE TRUNCATE ON cp6_identity_legacy_v1.legacy_enrollments
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_identity_legacy_v1.reject_mutation();

        REVOKE ALL ON SCHEMA cp6_identity_legacy_v1 FROM PUBLIC;
        REVOKE ALL ON FUNCTION cp6_identity_legacy_v1.reject_mutation() FROM PUBLIC;
        REVOKE ALL ON cp6_identity_legacy_v1.legacy_source_evidence, cp6_identity_legacy_v1.legacy_enrollments FROM PUBLIC;
        DO $acl$
        DECLARE entry record;
        BEGIN
          -- 清理默认 ACL。继承资格仅来自原批准回执表的直接授权及原 schema 的直接使用权。
          FOR entry IN
            SELECT DISTINCT pg_get_userbyid(a.grantee) AS role_name
            FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            WHERE n.nspname='cp6_identity_legacy_v1' AND a.grantee NOT IN (0,n.nspowner)
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_identity_legacy_v1 FROM %I', entry.role_name);
          END LOOP;

          FOR entry IN
            SELECT DISTINCT pg_get_userbyid(a.grantee) AS role_name
            FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
            WHERE p.oid='cp6_identity_legacy_v1.reject_mutation()'::regprocedure AND a.grantee NOT IN (0,p.proowner)
          LOOP
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_identity_legacy_v1.reject_mutation() FROM %I', entry.role_name);
          END LOOP;

          FOR entry IN
            SELECT DISTINCT c.relname, pg_get_userbyid(a.grantee) AS role_name
            FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid IN ('cp6_identity_legacy_v1.legacy_source_evidence'::regclass,
                            'cp6_identity_legacy_v1.legacy_enrollments'::regclass)
              AND a.grantee NOT IN (0, c.relowner)
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_identity_legacy_v1.%I FROM %I', entry.relname, entry.role_name);
          END LOOP;

          FOR entry IN
            SELECT DISTINCT pg_get_userbyid(a.grantee) AS role_name, a.privilege_type
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid='cp6_identity_source_v1.publications'::regclass
              AND a.grantee NOT IN (0,c.relowner) AND a.privilege_type IN ('SELECT','INSERT')
              AND (a.grantee=n.nspowner OR EXISTS (
                SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=a.grantee AND s.privilege_type='USAGE'))
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_identity_legacy_v1 TO %I', entry.role_name);
            EXECUTE format('GRANT %s ON cp6_identity_legacy_v1.legacy_enrollments TO %I', entry.privilege_type, entry.role_name);
            IF entry.privilege_type='SELECT' THEN
              EXECUTE format('GRANT SELECT ON cp6_identity_legacy_v1.legacy_source_evidence TO %I', entry.role_name);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("历史身份来源原件和准入回执仅支持前向迁移。");
}
