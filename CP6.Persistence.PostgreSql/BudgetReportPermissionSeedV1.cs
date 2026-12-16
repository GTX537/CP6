using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Persistence.PostgreSql;

public static class BudgetReportPermissionSeedV1
{
    // 沿用预算菜单逐租户声明报告动作，角色授权由 IAM 另行办理。
    public static void EnsureDeclared(CP6Context db) => db.Database.ExecuteSqlInterpolated($"""
        INSERT INTO public."Sys_MenuAction" ("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",a.code,a.name,0,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ({BudgetDraftOwnerV1.ReportAction},'预算报告'),('submit','预算送审'),
            ('review','预算复核'),('activate','预算决定应用与激活'),('review-withdraw','撤回预算送审')) a(code,name)
        WHERE m."MenuKey"={BudgetDraftOwnerV1.Resource}
        ON CONFLICT ("TenantId","MenuId","ActionCode") DO NOTHING;
        """);
}
