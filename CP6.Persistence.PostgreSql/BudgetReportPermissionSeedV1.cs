using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Persistence.PostgreSql;

public static class BudgetReportPermissionSeedV1
{
    // 沿用预算菜单逐租户声明报告动作，角色授权由 IAM 另行办理。
    public static void EnsureDeclared(CP6Context db) => db.Database.ExecuteSqlInterpolated($"""
        INSERT INTO public."Sys_MenuAction" ("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",{BudgetDraftOwnerV1.ReportAction},'预算报告',0,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        WHERE m."MenuKey"={BudgetDraftOwnerV1.Resource}
        ON CONFLICT ("TenantId","MenuId","ActionCode") DO NOTHING;
        """);
}
