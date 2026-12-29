using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270105100000_TransferManagedRequestV1")]
public sealed class TransferManagedRequestV1 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE cp6_transfer_request_v1.managed_versions(
            tenant_id uuid NOT NULL REFERENCES public."Sys_Tenants"("Id"),
            environment_id uuid NOT NULL, sandbox_id uuid NOT NULL, id uuid NOT NULL,
            creator_id uuid NOT NULL, draft_key text COLLATE "C" NOT NULL,
            revision bigint NOT NULL CHECK(revision>0), operation_id uuid NOT NULL,
            state text NOT NULL CHECK(state IN ('DRAFT','SUBMITTED','APPROVED','STOPPING','CLOSED','REJECTED')),
            roots uuid[] NOT NULL CHECK(cardinality(roots)>0),
            total numeric(38,8) NOT NULL CHECK(total>0),
            allocated numeric(38,8) NOT NULL CHECK(allocated>=0),
            completed numeric(38,8) NOT NULL CHECK(completed>=0),
            unknown_qty numeric(38,8) NOT NULL CHECK(unknown_qty>=0),
            body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,id,revision), UNIQUE(tenant_id,operation_id),
            CHECK(allocated+completed+unknown_qty<=total),
            CHECK(state NOT IN ('CLOSED','REJECTED') OR allocated+unknown_qty=0));
        CREATE UNIQUE INDEX managed_creation ON cp6_transfer_request_v1.managed_versions
            (tenant_id,environment_id,sandbox_id,creator_id,draft_key) WHERE revision=1;
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_transfer_request_v1.managed_versions
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_rma_formal_v1.immutable();
        REVOKE ALL ON cp6_transfer_request_v1.managed_versions FROM PUBLIC;
        DO $acl$
        DECLARE g record;
        BEGIN
          -- 清除安装角色的默认授权，再取直接持有业务原件和命令日志权限的交集。
          FOR g IN SELECT DISTINCT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid='cp6_transfer_request_v1.managed_versions'::regclass AND a.grantee NOT IN (0,c.relowner)
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_transfer_request_v1.managed_versions FROM %I',pg_get_userbyid(g.grantee));
          END LOOP;
          FOR g IN SELECT a.grantee,a.privilege_type FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid IN ('cp6_transfer_request_v1.events'::regclass,'cp6_main_owner_v1.operations'::regclass,
                            'cp6_transfer_local_v1.bindings'::regclass)
              AND a.grantee NOT IN (0,c.relowner) AND a.privilege_type IN ('SELECT','INSERT')
            GROUP BY a.grantee,a.privilege_type HAVING count(DISTINCT c.oid)=3
          LOOP
            EXECUTE format('GRANT %s ON cp6_transfer_request_v1.managed_versions TO %I',
                           g.privilege_type,pg_get_userbyid(g.grantee));
          END LOOP;
        END $acl$;
        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",a.code,a.name,a.sort,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('managed-stage','分配调拨阶段和标记未明',10),
            ('managed-stop','停止调拨或阶段',11),('managed-confirm','独立确认调拨未发生',12)) a(code,name,sort)
        WHERE m."MenuKey"='wms-transfer-request'
          AND NOT EXISTS(SELECT FROM public."Sys_MenuAction" x WHERE x."TenantId"=t."Id"
                         AND x."MenuId"=m."MenuId" AND x."ActionCode"=a.code)
          AND NOT EXISTS(SELECT FROM public."Sys_RoleAction" r WHERE r."TenantId"=t."Id"
                         AND r."MenuId"=m."MenuId" AND r."ActionCode"=a.code);
        """);

    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("受管调拨原件只允许前滚。");
}
