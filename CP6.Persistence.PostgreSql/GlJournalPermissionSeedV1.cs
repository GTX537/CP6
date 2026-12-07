using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;

namespace CP6.Persistence.PostgreSql;

public static class GlJournalPermissionSeedV1
{
    internal const string Sql = """
        INSERT INTO public."Sys_MenuAction" ("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",action.code,action.label,0,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('prepare','准备会计计划'),('revise','修订凭证草稿')) action(code,label)
        WHERE m."MenuKey"='fin-journal'
        ON CONFLICT ("TenantId","MenuId","ActionCode") DO NOTHING;
        """;

    internal const string ApprovalSql = """
        INSERT INTO public."Sys_MenuAction" ("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",actions.code,actions.label,0,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('review-decide','审批凭证'),('review-withdraw','撤回凭证送审')) actions(code,label)
        WHERE m."MenuKey"='fin-journal'
        ON CONFLICT ("TenantId","MenuId","ActionCode") DO NOTHING;
        """;

    public static void EnsureDeclared(CP6Context db) => db.Database.ExecuteSqlRaw(Sql + "\n" + ApprovalSql);
}
