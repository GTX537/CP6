using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261210134000_PurchaseInspectionOwnerV1")]
public sealed class PurchaseInspectionOwnerV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_wms_iqc_v1;
        CREATE TABLE cp6_wms_iqc_v1.tasks (
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, id uuid NOT NULL, receipt_id uuid NOT NULL, part_id uuid NOT NULL,
          cycle bigint NOT NULL CHECK (cycle > 0), actor_id uuid NOT NULL, body bytea NOT NULL, digest text NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,environment_id,id),
          UNIQUE (tenant_id,environment_id,receipt_id,part_id,cycle),
          CHECK (octet_length(body)>0 AND digest ~ '^[0-9a-f]{64}$')
        );
        CREATE TABLE cp6_wms_iqc_v1.observation_events (
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, task_id uuid NOT NULL, revision bigint NOT NULL CHECK (revision>1),
          actor_id uuid NOT NULL, operation_id uuid NOT NULL, kind text NOT NULL,
          body bytea NOT NULL, digest text NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,environment_id,task_id,revision),
          UNIQUE (tenant_id,environment_id,actor_id,operation_id),
          FOREIGN KEY (tenant_id,environment_id,task_id) REFERENCES cp6_wms_iqc_v1.tasks,
          CHECK (kind IN ('ASSIGN','START','CANCEL','SAMPLE','MEASURE','REVIEW','EPISODE','RULING','SUBMIT')),
          CHECK (octet_length(body)>0 AND digest ~ '^[0-9a-f]{64}$')
        );

        CREATE FUNCTION cp6_wms_iqc_v1.require_append() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
          RAISE EXCEPTION 'IQC_ORIGINAL_IMMUTABLE';
        END
        $$;

        CREATE TRIGGER iqc_tasks_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_wms_iqc_v1.tasks
        FOR EACH STATEMENT EXECUTE FUNCTION cp6_wms_iqc_v1.require_append();
        CREATE TRIGGER iqc_observations_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_wms_iqc_v1.observation_events
        FOR EACH STATEMENT EXECUTE FUNCTION cp6_wms_iqc_v1.require_append();

        DO $acl$
        DECLARE acl_row record;
        BEGIN
          FOR acl_row IN
            SELECT a.grantee, r.rolname FROM pg_namespace n
            CROSS JOIN LATERAL aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) a
            LEFT JOIN pg_roles r ON r.oid=a.grantee WHERE n.nspname='cp6_wms_iqc_v1' AND a.grantee<>n.nspowner
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_wms_iqc_v1 FROM %s',
              CASE WHEN acl_row.grantee=0 THEN 'PUBLIC' ELSE quote_ident(acl_row.rolname) END);
          END LOOP;
          FOR acl_row IN
            SELECT c.relname,a.grantee,r.rolname FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
            LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE n.nspname='cp6_wms_iqc_v1' AND c.relkind='r' AND a.grantee<>c.relowner
          LOOP
            EXECUTE format('REVOKE ALL ON TABLE cp6_wms_iqc_v1.%I FROM %s',acl_row.relname,
              CASE WHEN acl_row.grantee=0 THEN 'PUBLIC' ELSE quote_ident(acl_row.rolname) END);
          END LOOP;
          FOR acl_row IN
            SELECT a.grantee,r.rolname FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
            CROSS JOIN LATERAL aclexplode(coalesce(p.proacl,acldefault('f',p.proowner))) a
            LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE n.nspname='cp6_wms_iqc_v1' AND p.proname='require_append' AND a.grantee<>p.proowner
          LOOP
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_wms_iqc_v1.require_append() FROM %s',
              CASE WHEN acl_row.grantee=0 THEN 'PUBLIC' ELSE quote_ident(acl_row.rolname) END);
          END LOOP;
          -- 只向同时直接持有原质检头、质检明细及原结果日志权限的角色继承授权。
          FOR acl_row IN
            WITH direct_grants AS (
              SELECT DISTINCT n.nspname,c.relname,a.grantee,a.privilege_type
              FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
              WHERE (n.nspname,c.relname) IN (('public','T_QcInspection'),('public','T_QcInspectionItem'),
                    ('cp6_main_owner_v1','operations'))
                AND (n.nspowner=a.grantee OR EXISTS (
                  SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) g
                  WHERE g.grantee=a.grantee AND g.privilege_type='USAGE'))
            )
            SELECT r.rolname,count(*) FILTER(WHERE a.privilege_type='INSERT')=3 AS can_write
            FROM direct_grants a JOIN pg_roles r ON r.oid=a.grantee
            GROUP BY r.rolname HAVING count(*) FILTER(WHERE a.privilege_type='SELECT')=3
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_wms_iqc_v1 TO %I',acl_row.rolname);
            EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA cp6_wms_iqc_v1 TO %I',acl_row.rolname);
            IF acl_row.can_write THEN
              EXECUTE format('GRANT INSERT ON ALL TABLES IN SCHEMA cp6_wms_iqc_v1 TO %I',acl_row.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("采购来料检验的义务、观察与历史原件须保留，请使用前滚迁移。");
}
