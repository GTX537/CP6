using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261212224700_CommercialIntakeAuthorityV1")]
public sealed class CommercialIntakeAuthorityV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 只登记内部入口的权限定义，不为任何用户授予角色、数据范围或动作。
        LOCK TABLE public."Sys_Menus" IN SHARE ROW EXCLUSIVE MODE;
        INSERT INTO public."Sys_Menus"("MenuId","MenuKey","MenuName","OrderNo","Enable","CreateDate")
        SELECT (SELECT CASE WHEN COALESCE(MAX("MenuId"),0)<2147483647 THEN COALESCE(MAX("MenuId"),0)+1 ELSE
          (SELECT min(n) FROM (
            SELECT 1 AS n UNION ALL SELECT "MenuId"+1 FROM public."Sys_Menus" WHERE "MenuId" BETWEEN 1 AND 2147483646
          ) candidates WHERE NOT EXISTS(SELECT FROM public."Sys_Menus" m WHERE m."MenuId"=candidates.n)) END FROM public."Sys_Menus"),
          'commercial-intake','商业交接受理',155,true,LOCALTIMESTAMP
        WHERE NOT EXISTS(SELECT FROM public."Sys_Menus" WHERE "MenuKey"='commercial-intake');
        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",a.code,a.name,a.sort,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES('query','查询候选和原需求',0),('decide','准备并提交受理决定',1),
            ('result','读取原命令结果',2)) a(code,name,sort)
        WHERE m."MenuKey"='commercial-intake' AND NOT EXISTS(SELECT FROM public."Sys_MenuAction" x
          WHERE x."TenantId"=t."Id" AND x."MenuId"=m."MenuId" AND x."ActionCode"=a.code);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("商业受理权限仅允许前滚迁移。");
}
