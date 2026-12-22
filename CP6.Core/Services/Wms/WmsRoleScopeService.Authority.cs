using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Platform;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

public sealed partial class WmsRoleScopeService
{
    private readonly IamAdministrationV1? _administration;
    private readonly TenantManagementSessionV1? _session;
    private readonly CancellationToken _requestCancellation;

    public WmsRoleScopeService(CP6Context db, IamAdministrationV1? administration,
        TenantManagementSessionV1? session, CancellationToken requestCancellation = default)
    {
        this.db = db; _administration = administration; _session = session;
        _requestCancellation = requestCancellation;
    }

    public async Task<IReadOnlyList<WmsRoleScopeDto>> GetAsync(int roleId, CancellationToken ct = default)
        => !db.Database.IsNpgsql() ? await GetCoreAsync(roleId, ct)
            : Project(roleId, (await ScopeAsync(roleId, ct)).GrantItems);

    public async Task<IReadOnlyList<WmsRoleScopeDto>> ReplaceAsync(int roleId, ReplaceWmsRoleScopesRequest request,
        string? userName, CancellationToken ct = default)
    {
        if (!db.Database.IsNpgsql()) return await ReplaceCoreAsync(roleId, request, userName, ct);
        if (request.Control == null)
            return await ScopeTransaction<IReadOnlyList<WmsRoleScopeDto>>(true, async (_, t) =>
            {
                if (!await RoleExistsAsync(roleId, t)) throw WmsControl.Hidden();
                throw new OrderPriceCorrectionException("SCOPE-REVISION-REQUIRED", 428);
            }, ct);
        if (request.Scopes == null || request.Control.Body?.GrantItems == null ||
            !request.Scopes.Select(i => new ControlGrant(i.WarehouseCd, i.AreaCd ?? "")).SequenceEqual(request.Control.Body.GrantItems))
            throw WmsControl.Invalid();
        var receipt = await ReplaceScopeAsync(roleId, request.Control, ct);
        if (receipt.Code != "APPLIED") throw WmsControl.Conflict(receipt.Code);
        return Project(roleId, receipt.After!);
    }

    private static WmsRoleScopeDto[] Project(int roleId, ControlGrant[] grants) =>
        grants.Select(g => new WmsRoleScopeDto { RoleId = roleId, WarehouseCd = g.WarehouseCd,
            AreaCd = g.AreaCd == "" ? null : g.AreaCd }).ToArray();

}
