using CP6.Core.EFDbContext;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

/// <summary>使用当前菜单、动作和租户范围读取会计期间。</summary>
public sealed class FiscalPeriodReadGateV1(CP6Context db, ICurrentPermissionContext permissions)
{
    public const string Resource = "fin-period";
    public const int TenantScope = 5;
    public const string MissingCode = "E-FIN-140";

    public async Task<IQueryable<FiscalPeriod>> OpenAsync(string? requiredAction, CancellationToken ct)
    {
        var rows = db.FiscalPeriods.AsNoTracking().Where(row => row.TenantId == db.CurrentTenantId);
        var hidden = rows.Where(_ => false);
        UserPermissionContext actor;
        try { actor = await permissions.GetAsync(); }
        catch (CurrentPermissionUnavailableException) { return hidden; }

        if (actor.DataScopes.GetValueOrDefault(Resource, DataScopeRegistry.DefaultScope(Resource)) != TenantScope)
            return hidden;

        var menu = await db.Sys_Menus.AsNoTracking().Where(row => row.Enable && row.MenuKey == Resource)
            .Select(row => (int?)row.MenuId).SingleOrDefaultAsync(ct);
        if (menu is null) return hidden;
        if (requiredAction is null && actor.MenuKeys.Contains(Resource)) return rows;

        var actions = await db.Sys_MenuActions.AsNoTracking().Where(row => row.MenuId == menu)
            .Select(row => row.ActionCode).ToListAsync(ct);
        return actions.Any(action => (requiredAction is null || requiredAction == action)
            && actor.ActionKeys.Contains($"{Resource}:{action}")) ? rows : hidden;
    }
}
