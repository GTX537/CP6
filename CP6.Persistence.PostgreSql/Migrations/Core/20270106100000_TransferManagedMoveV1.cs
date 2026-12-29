using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270106100000_TransferManagedMoveV1")]
public sealed class TransferManagedMoveV1 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        -- 同一阶段在受管版本和原编号日志中留存，沿用现有不可改触发器及直接授权交集。
        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",a.code,a.name,a.sort,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('managed-issue','签发本地调拨指令',13),
            ('managed-prepare','准备本地调拨',14),('managed-execute','执行本地调拨',15)) a(code,name,sort)
        WHERE m."MenuKey"='wms-transfer-request'
          AND NOT EXISTS(SELECT FROM public."Sys_MenuAction" x WHERE x."TenantId"=t."Id"
                         AND x."MenuId"=m."MenuId" AND x."ActionCode"=a.code)
          AND NOT EXISTS(SELECT FROM public."Sys_RoleAction" r WHERE r."TenantId"=t."Id"
                         AND r."MenuId"=m."MenuId" AND r."ActionCode"=a.code);
        """);

    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("本地调拨指令只允许前滚。");
}
