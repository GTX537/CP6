using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;

namespace CP6.Persistence.PostgreSql;

public static class AssetPermissionSeedV1
{
    // 只声明可选操作，任何角色的授权均由 IAM 单独办理。
    internal const string Sql = """
        INSERT INTO public."Sys_MenuAction" ("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",a.code,a.name,0,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('submit','专业复核并送审'),('review','独立审批'),('review-withdraw','撤回送审'),
            ('publish','发布类别'),('retire','退役类别')) a(code,name)
        WHERE m."MenuKey"='fin-asset-category'
            OR m."MenuKey"='fin-asset-card' AND a.code IN ('submit','review','review-withdraw')
        ON CONFLICT ("TenantId","MenuId","ActionCode") DO NOTHING;
        """;
    public static void EnsureDeclared(CP6Context db) => db.Database.ExecuteSqlRaw(Sql);
}
