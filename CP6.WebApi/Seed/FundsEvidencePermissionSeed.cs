using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin.FundsEvidenceAdapters;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.WebApi.Seed;

public static class FundsEvidencePermissionSeed
{
    public static void RegisterCatalog()
    {
        const string menu = FundsEvidenceReadGateV1.Menu;
        DataScopeRegistry.Register(menu, "银行资金核验", [1, 5], 1);
        FieldRegistry.Register(menu, new("Account", "本方账户"), new("Statement", "对账单"),
            new("Line", "流水"), new("Amount", "金额"), new("Currency", "币种"),
            new("Direction", "方向"), new("FundsEvidence", "资金核验结果"));
    }

    // 只登记动作定义。不得加入旧 finActions 的角色授权循环。
    public static void EnsureSeeded(CP6Context db)
    {
        const int menu = FundsEvidenceReadGateV1.MenuId;
        const string action = FundsEvidenceReadGateV1.Action;
        var missing = db.Sys_Tenants.AsNoTracking().Where(t => !db.Sys_MenuActions.IgnoreQueryFilters()
            .Any(a => a.TenantId == t.Id && a.MenuId == menu && a.ActionCode == action)).Select(t => t.Id).ToList();
        foreach (var id in missing)
            db.Sys_MenuActions.Add(new() { TenantId = id, MenuId = menu, ActionCode = action, ActionName = "核验资金证据" });
        if (missing.Count != 0) db.SaveChanges();
    }
}
