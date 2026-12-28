using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261223140000_ReportAnalyticsActionsV1")]
public sealed class ReportAnalyticsActionsV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 只登记现有报表菜单的动作，不为角色补发权限。
        INSERT INTO public."Sys_MenuAction" ("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",v.code,v.name,v.sort,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('analytics.history','读取历史库存快照',10),
                           ('analytics.aggregate','读取库存报表合计',11),
                           ('analytics.evidence','读取库存报表来源',12)) v(code,name,sort)
        WHERE m."MenuKey"='wms-report-center' AND NOT EXISTS
          (SELECT FROM public."Sys_MenuAction" a WHERE a."TenantId"=t."Id"
             AND a."MenuId"=m."MenuId" AND a."ActionCode"=v.code);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("报表权限目录只允许前滚。");
}
