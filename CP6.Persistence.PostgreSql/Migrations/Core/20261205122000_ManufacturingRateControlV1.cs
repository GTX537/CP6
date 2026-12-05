using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261205122000_ManufacturingRateControlV1")]
public sealed class ManufacturingRateControlV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE cp6_fin_mfg_v1.rate_versions ADD UNIQUE (tenant_id,ledger_id,work_center_id,operation_id,id);
        ALTER TABLE cp6_fin_mfg_v1.rate_versions ADD COLUMN previous_rate_id uuid,
            ADD COLUMN work_center_source jsonb, ADD COLUMN operation_source_version bytea,
            ADD CONSTRAINT rate_source_pair CHECK ((work_center_source IS NULL) = (operation_source_version IS NULL)),
            ADD CONSTRAINT rate_previous_version_fk FOREIGN KEY (tenant_id,ledger_id,work_center_id,operation_id,previous_rate_id)
            REFERENCES cp6_fin_mfg_v1.rate_versions(tenant_id,ledger_id,work_center_id,operation_id,id);
        ALTER TABLE cp6_fin_mfg_v1.rate_heads ADD COLUMN managed_rate_id uuid;
        ALTER TABLE cp6_fin_mfg_v1.rate_heads ADD CONSTRAINT rate_managed_version_fk
            FOREIGN KEY (tenant_id,ledger_id,work_center_id,operation_id,managed_rate_id)
            REFERENCES cp6_fin_mfg_v1.rate_versions(tenant_id,ledger_id,work_center_id,operation_id,id)
            DEFERRABLE INITIALLY DEFERRED;

        CREATE TABLE cp6_fin_mfg_v1.rate_controls (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, work_center_id uuid NOT NULL, operation_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision>0), rate_id uuid NOT NULL, actor_id uuid NOT NULL,
            state text NOT NULL CHECK (state IN ('ACTIVE','SUSPENDED','RETIRED')),
            reason text NOT NULL CHECK (char_length(btrim(reason)) BETWEEN 1 AND 1000),
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,ledger_id,work_center_id,operation_id,revision),
            FOREIGN KEY (tenant_id,ledger_id,work_center_id,operation_id) REFERENCES cp6_fin_mfg_v1.rate_heads,
            FOREIGN KEY (tenant_id,ledger_id,work_center_id,operation_id,rate_id)
                REFERENCES cp6_fin_mfg_v1.rate_versions(tenant_id,ledger_id,work_center_id,operation_id,id)
        );
        CREATE TRIGGER immutable_rate_control BEFORE UPDATE OR DELETE ON cp6_fin_mfg_v1.rate_controls
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_mfg_v1.immutable_source();
        CREATE TRIGGER keep_rate_control BEFORE TRUNCATE ON cp6_fin_mfg_v1.rate_controls
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_fin_mfg_v1.immutable_source();

        CREATE TABLE cp6_fin_mfg_v1.rate_center_bindings (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, center_id uuid NOT NULL, center_version_id uuid NOT NULL,
            master_root_id uuid NOT NULL, master_version_id uuid NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,center_id,center_version_id),
            FOREIGN KEY (tenant_id,ledger_id,center_id,center_version_id)
                REFERENCES cp6_fin_mfg_v1.center_versions(tenant_id,ledger_id,root_id,version_id),
            FOREIGN KEY (tenant_id,ledger_id,master_root_id,master_version_id) REFERENCES cp6_fin_gl_v1.versions,
            UNIQUE (tenant_id,ledger_id,master_root_id,master_version_id)
        );
        CREATE TRIGGER immutable_rate_center_binding BEFORE UPDATE OR DELETE ON cp6_fin_mfg_v1.rate_center_bindings
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_mfg_v1.immutable_source();
        CREATE TRIGGER keep_rate_center_binding BEFORE TRUNCATE ON cp6_fin_mfg_v1.rate_center_bindings
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_fin_mfg_v1.immutable_source();

        CREATE TABLE cp6_fin_mfg_v1.rate_notices (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, command_id uuid NOT NULL, rate_id uuid NOT NULL,
            scope_revision bigint NOT NULL CHECK (scope_revision>0), body text NOT NULL, body_digest bytea NOT NULL,
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,ledger_id,command_id),
            FOREIGN KEY (tenant_id,ledger_id,rate_id) REFERENCES cp6_fin_mfg_v1.rate_versions,
            FOREIGN KEY (tenant_id,ledger_id,command_id) REFERENCES cp6_fin_mfg_v1.finance_command_receipts,
            CHECK (body_digest=pg_catalog.sha256(pg_catalog.convert_to(body,'UTF8')))
        );
        CREATE TRIGGER immutable_rate_notice BEFORE UPDATE OR DELETE ON cp6_fin_mfg_v1.rate_notices
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_mfg_v1.immutable_source();
        CREATE TRIGGER keep_rate_notice BEFORE TRUNCATE ON cp6_fin_mfg_v1.rate_notices
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_fin_mfg_v1.immutable_source();

        CREATE FUNCTION cp6_fin_mfg_v1.require_managed_rate_head() RETURNS trigger
            LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
            IF EXISTS (SELECT 1 FROM cp6_fin_mfg_v1.rate_heads h
                WHERE (h.tenant_id,h.ledger_id,h.work_center_id,h.operation_id)=
                      (NEW.tenant_id,NEW.ledger_id,NEW.work_center_id,NEW.operation_id)
                  AND h.managed_rate_id IS NOT NULL AND h.managed_rate_id<>NEW.id) THEN
                RAISE EXCEPTION 'RATE_ROOT_CONTROLLED' USING ERRCODE='55000';
            END IF;
            RETURN NEW;
        END; $$;
        REVOKE ALL ON FUNCTION cp6_fin_mfg_v1.require_managed_rate_head() FROM PUBLIC;
        CREATE TRIGGER require_rate_head BEFORE INSERT ON cp6_fin_mfg_v1.rate_versions
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_mfg_v1.require_managed_rate_head();

        REVOKE ALL ON cp6_fin_mfg_v1.rate_controls,cp6_fin_mfg_v1.rate_center_bindings,cp6_fin_mfg_v1.rate_notices FROM PUBLIC;
        DO $$
        DECLARE target record;
        BEGIN
            FOR target IN
                SELECT DISTINCT roles.rolname FROM pg_catalog.pg_proc p
                CROSS JOIN LATERAL pg_catalog.aclexplode(p.proacl) a
                JOIN pg_catalog.pg_roles roles ON roles.oid=a.grantee
                WHERE p.oid='cp6_fin_mfg_v1.require_managed_rate_head()'::regprocedure AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION cp6_fin_mfg_v1.require_managed_rate_head() FROM %I',target.rolname);
            END LOOP;
            FOR target IN
                SELECT DISTINCT roles.rolname,c.relname FROM pg_catalog.pg_class c
                CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
                JOIN pg_catalog.pg_roles roles ON roles.oid=a.grantee
                WHERE c.oid IN ('cp6_fin_mfg_v1.rate_controls'::regclass,'cp6_fin_mfg_v1.rate_center_bindings'::regclass,
                                'cp6_fin_mfg_v1.rate_notices'::regclass)
                    AND a.grantee<>c.relowner
            LOOP
                EXECUTE format('REVOKE ALL ON cp6_fin_mfg_v1.%I FROM %I',target.relname,target.rolname);
            END LOOP;
            FOR target IN
                SELECT roles.rolname,table_acl.privilege_type FROM pg_catalog.pg_class c
                JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(c.relacl,pg_catalog.acldefault('r',c.relowner))) table_acl
                JOIN pg_catalog.pg_roles roles ON roles.oid=table_acl.grantee
                WHERE c.oid='cp6_fin_mfg_v1.rate_heads'::regclass
                  AND table_acl.privilege_type IN ('SELECT','INSERT')
                  AND EXISTS (SELECT 1 FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) schema_acl
                              WHERE schema_acl.grantee=table_acl.grantee AND schema_acl.privilege_type='USAGE')
            LOOP
                EXECUTE format('GRANT %s ON cp6_fin_mfg_v1.rate_controls TO %I',target.privilege_type,target.rolname);
            END LOOP;
            FOR target IN
                SELECT roles.rolname FROM pg_catalog.pg_class c
                JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(c.relacl,pg_catalog.acldefault('r',c.relowner))) acl
                JOIN pg_catalog.pg_roles roles ON roles.oid=acl.grantee
                WHERE c.oid IN ('cp6_fin_mfg_v1.center_versions'::regclass,'cp6_fin_gl_v1.versions'::regclass)
                  AND acl.privilege_type='SELECT'
                  AND EXISTS (SELECT 1 FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) schema_acl
                              WHERE schema_acl.grantee=acl.grantee AND schema_acl.privilege_type='USAGE')
                GROUP BY roles.rolname HAVING count(DISTINCT c.oid)=2
            LOOP
                EXECUTE format('GRANT SELECT ON cp6_fin_mfg_v1.rate_center_bindings TO %I',target.rolname);
            END LOOP;
            FOR target IN
                SELECT roles.rolname,receipt_acl.privilege_type FROM pg_catalog.pg_class c
                JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
                CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(c.relacl,pg_catalog.acldefault('r',c.relowner))) receipt_acl
                JOIN pg_catalog.pg_roles roles ON roles.oid=receipt_acl.grantee
                WHERE c.oid='cp6_fin_mfg_v1.finance_command_receipts'::regclass
                  AND receipt_acl.privilege_type IN ('SELECT','INSERT')
                  AND EXISTS (SELECT 1 FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) s
                              WHERE s.grantee=receipt_acl.grantee AND s.privilege_type='USAGE')
                  AND EXISTS (SELECT 1 FROM pg_catalog.pg_class h,
                              LATERAL pg_catalog.aclexplode(coalesce(h.relacl,pg_catalog.acldefault('r',h.relowner))) a
                              WHERE h.oid='cp6_fin_mfg_v1.rate_heads'::regclass
                                  AND a.grantee=receipt_acl.grantee AND a.privilege_type='SELECT')
            LOOP
                EXECUTE format('GRANT %s ON cp6_fin_mfg_v1.rate_notices TO %I',target.privilege_type,target.rolname);
            END LOOP;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("制造费率控制仅支持前滚迁移。");
}
