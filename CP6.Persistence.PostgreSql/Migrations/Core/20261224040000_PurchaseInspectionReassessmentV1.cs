using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261224040000_PurchaseInspectionReassessmentV1")]
public sealed class PurchaseInspectionReassessmentV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_wms_iqc_v1.reassessments (
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, task_id uuid NOT NULL,
          revision bigint NOT NULL CHECK (revision>0), scope_version bigint NOT NULL CHECK (scope_version>1),
          actor_id uuid NOT NULL, operation_id uuid NOT NULL, author_id uuid NOT NULL,
          state text NOT NULL CHECK (state IN ('DRAFT','VALIDATED','FROZEN','APPROVED')),
          body bytea NOT NULL CHECK (octet_length(body)>0), digest text NOT NULL CHECK (digest ~ '^[0-9a-f]{64}$'),
          writer_xid xid8 NOT NULL DEFAULT pg_catalog.pg_current_xact_id(),
          PRIMARY KEY (tenant_id,environment_id,task_id,revision),
          UNIQUE (tenant_id,environment_id,actor_id,operation_id),
          FOREIGN KEY (tenant_id,environment_id,task_id) REFERENCES cp6_wms_iqc_v1.tasks,
          CHECK ((state='APPROVED') = (actor_id<>author_id))
        );
        CREATE TRIGGER iqc_reassessments_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_wms_iqc_v1.reassessments
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_wms_iqc_v1.require_append();

        -- 只继承同时直接持有任务、观察和处置原件权限的角色。先清除安装环境的默认授权。
        DO $acl$
        DECLARE a record;
        BEGIN
          FOR a IN
            SELECT DISTINCT x.grantee,r.rolname FROM pg_class c
            CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) x
            LEFT JOIN pg_roles r ON r.oid=x.grantee
            WHERE c.oid='cp6_wms_iqc_v1.reassessments'::regclass AND x.grantee<>c.relowner
          LOOP
            EXECUTE format('REVOKE ALL ON TABLE cp6_wms_iqc_v1.reassessments FROM %s',
                CASE WHEN a.grantee=0 THEN 'PUBLIC' ELSE quote_ident(a.rolname) END);
          END LOOP;
          FOR a IN
            SELECT r.rolname,count(DISTINCT c.oid) FILTER (WHERE x.privilege_type='INSERT')=3 AS writer
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) x
            JOIN pg_roles r ON r.oid=x.grantee
            WHERE n.nspname='cp6_wms_iqc_v1' AND c.relname IN ('tasks','observation_events','dispositions')
              AND (n.nspowner=x.grantee OR EXISTS (
                SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) s
                WHERE s.grantee=x.grantee AND s.privilege_type='USAGE'))
            GROUP BY r.rolname HAVING count(DISTINCT c.oid) FILTER (WHERE x.privilege_type='SELECT')=3
          LOOP
            EXECUTE format('GRANT SELECT ON TABLE cp6_wms_iqc_v1.reassessments TO %I',a.rolname);
            IF a.writer THEN
              EXECUTE format('GRANT INSERT ON TABLE cp6_wms_iqc_v1.reassessments TO %I',a.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("重评、冻结及批准原件必须保留，请使用前滚迁移。");
}
