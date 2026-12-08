using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261208021500_ConfigurationSubstitutionsV1")]
public sealed class ConfigurationSubstitutionsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_configuration_substitution_v1;
        REVOKE ALL ON SCHEMA cp6_configuration_substitution_v1 FROM PUBLIC;

        CREATE TABLE cp6_configuration_substitution_v1.catalogues (
          tenant_id uuid NOT NULL, rule_id uuid NOT NULL, revision bigint NOT NULL CHECK (revision > 0),
          body bytea NOT NULL CHECK (octet_length(body) BETWEEN 1 AND 2097152),
          digest text NOT NULL CHECK (digest=encode(sha256(body),'hex')),
          writer xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,rule_id,revision),
          FOREIGN KEY (tenant_id,rule_id) REFERENCES cp6_configuration_rule_v1.heads(tenant_id,rule_id));
        CREATE TRIGGER catalogue_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
          ON cp6_configuration_substitution_v1.catalogues FOR EACH STATEMENT
          EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();

        DO $acl$
        DECLARE role_entry record;
        BEGIN
          FOR role_entry IN SELECT DISTINCT r.rolname FROM pg_catalog.pg_namespace n
            CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE n.oid='cp6_configuration_substitution_v1'::regnamespace AND a.grantee<>n.nspowner
          LOOP
            EXECUTE pg_catalog.format('REVOKE ALL ON SCHEMA cp6_configuration_substitution_v1 FROM %I', role_entry.rolname);
          END LOOP;
          REVOKE ALL ON cp6_configuration_substitution_v1.catalogues FROM PUBLIC;
          FOR role_entry IN SELECT DISTINCT r.rolname FROM pg_catalog.pg_class c
            CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE c.oid='cp6_configuration_substitution_v1.catalogues'::regclass AND a.grantee<>c.relowner
          LOOP
            EXECUTE pg_catalog.format('REVOKE ALL ON cp6_configuration_substitution_v1.catalogues FROM %I', role_entry.rolname);
          END LOOP;
          FOR role_entry IN SELECT DISTINCT r.rolname,a.privilege_type FROM pg_catalog.pg_class c
            JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE c.oid='cp6_configuration_rule_v1.versions'::regclass AND a.privilege_type IN ('SELECT','INSERT')
              AND EXISTS (
                SELECT FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) u
                WHERE u.grantee IN (0,a.grantee) AND u.privilege_type='USAGE')
          LOOP
            EXECUTE pg_catalog.format('GRANT USAGE ON SCHEMA cp6_configuration_substitution_v1 TO %I', role_entry.rolname);
            IF role_entry.privilege_type='SELECT' THEN
              EXECUTE pg_catalog.format('GRANT SELECT ON cp6_configuration_substitution_v1.catalogues TO %I', role_entry.rolname);
            ELSE
              EXECUTE pg_catalog.format('GRANT INSERT (tenant_id,rule_id,revision,body,digest)
                ON cp6_configuration_substitution_v1.catalogues TO %I', role_entry.rolname);
            END IF;
          END LOOP;
        END $acl$;

        -- 保留迁移前原件。新原件使用顶层写事务，保存点的子事务 ID 不能用于快照可见性判断。
        CREATE FUNCTION cp6_configuration_substitution_v1.record_source_writer() RETURNS trigger
          LANGUAGE plpgsql SET search_path = pg_catalog AS $writer$
        BEGIN
          NEW.substitution_writer_xid := pg_catalog.pg_current_xact_id();
          RETURN NEW;
        END $writer$;
        REVOKE ALL ON FUNCTION cp6_configuration_substitution_v1.record_source_writer() FROM PUBLIC;
        DO $source_cut$
        DECLARE source regclass; role_entry record;
        BEGIN
          FOR role_entry IN SELECT DISTINCT r.rolname FROM pg_catalog.pg_proc p
            CROSS JOIN LATERAL pg_catalog.aclexplode(p.proacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE p.oid='cp6_configuration_substitution_v1.record_source_writer()'::regprocedure AND a.grantee<>p.proowner
          LOOP
            EXECUTE pg_catalog.format('REVOKE ALL ON FUNCTION cp6_configuration_substitution_v1.record_source_writer() FROM %I', role_entry.rolname);
          END LOOP;
          FOREACH source IN ARRAY ARRAY[
            'cp6_configuration_rule_v1.versions'::regclass,
            'cp6_engineering_bom_v1.versions'::regclass,
            'cp6_engineering_bom_v1.material_approvals'::regclass,
            'cp6_physical_site_identity_v1.versions'::regclass,
            'cp6_business_partner_identity_v1.versions'::regclass,
            'cp6_product_identity_v1.versions'::regclass,
            'cp6_engineering_product_v1.versions'::regclass,
            'cp6_engineering_product_v1.mapping_versions'::regclass,
            'cp6_uom_profile_v1.versions'::regclass,
            'cp6_uom_profile_v1.product_versions'::regclass,
            'cp6_engineering_revision_v1.working_versions'::regclass,
            'cp6_engineering_routing_v1.versions'::regclass,
            'cp6_engineering_baseline_v1.baselines'::regclass,
            'cp6_iteration_review_v1.submissions'::regclass,
            'cp6_engineering_iteration_v1.versions'::regclass]
          LOOP
            EXECUTE pg_catalog.format('ALTER TABLE %s ADD COLUMN substitution_writer_xid xid8', source);
            EXECUTE pg_catalog.format('CREATE TRIGGER substitution_source_writer BEFORE INSERT ON %s
              FOR EACH ROW EXECUTE FUNCTION cp6_configuration_substitution_v1.record_source_writer()', source);
          END LOOP;
        END $source_cut$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("配置替代目录及历史引用只支持前滚。");
}
