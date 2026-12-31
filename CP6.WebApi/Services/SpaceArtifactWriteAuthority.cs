using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.Space.Application;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.WebApi.Services;

internal sealed class SpaceArtifactWriteAuthority(IServiceScopeFactory scopeFactory, TimeProvider clock)
    : ISpaceArtifactWriteAuthority
{
    public async Task<DateTime?> AuthorizeTenantAsync(SpaceContext space, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContext>().CurrentTenantId = space.CurrentTenantId;
        var core = services.GetRequiredService<CP6Context>();
        core.Database.SetDbConnection(space.Database.GetDbConnection(), contextOwnsConnection: false);
        await core.Database.UseTransactionAsync(space.Database.CurrentTransaction!.GetDbTransaction(), cancellationToken);
        await AuthenticationCompletionGateV1.AcquireAsync(core, cancellationToken);
        var tenant = await core.Sys_Tenants.AsNoTracking()
            .Where(row => row.Id == space.CurrentTenantId)
            .Select(row => new { row.Enable, row.ExpireDate })
            .SingleOrDefaultAsync(cancellationToken);
        if (tenant is not { Enable: true })
            throw Inactive();
        ConfirmTenantExpiry(tenant.ExpireDate);
        return tenant.ExpireDate;
    }

    public void ConfirmTenantExpiry(DateTime? expiresAt)
    {
        if (expiresAt <= clock.GetLocalNow().DateTime)
            throw Inactive();
    }

    public Task AuthorizeImportReviewerAsync(SpaceContext space, Guid actor, CancellationToken ct) =>
        AuthorizeActorAsync(space, actor, ["model:read", "model:edit"], ct, reviewer: true);

    public Task AuthorizeDesignActorAsync(SpaceContext space, Guid actor, SpaceJobType kind, CancellationToken ct) =>
        AuthorizeActorAsync(space, actor, kind switch
        {
            SpaceJobType.CadParse or SpaceJobType.ExcelPreview => ["model:edit", "source:upload"],
            SpaceJobType.BuildScene => ["model:generate-ai"],
            SpaceJobType.ApplyGeneration => ["model:edit", "model:review-ai"],
            _ => ["model:edit"]
        }, ct);

    private async Task AuthorizeActorAsync(SpaceContext space, Guid actor, string[] required, CancellationToken ct,
        bool reviewer = false)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContext>().CurrentTenantId = space.CurrentTenantId;
        var core = services.GetRequiredService<CP6Context>();
        core.Database.SetDbConnection(space.Database.GetDbConnection(), contextOwnsConnection: false);
        await core.Database.UseTransactionAsync(space.Database.CurrentTransaction!.GetDbTransaction(), ct);
        try
        {
            var current = await PostgreSqlPermissionReader.ReadAsync(core, actor, ct);
            var enabled = await (from a in core.Sys_MenuActions.AsNoTracking() join m in core.Sys_Menus on a.MenuId equals m.MenuId
                where m.Enable && m.MenuKey == "space" select a.ActionCode).ToArrayAsync(ct);
            if (required.All(action => current.ActionKeys.Contains("space:" + action) && enabled.Contains(action, StringComparer.Ordinal)))
                return;
        }
        catch (CurrentPermissionUnavailableException)
        {
            // 权限读取器对停用账号也返回“不可核实”。仅在同一快照证实账号失效时给出明确拒绝。
            if (reviewer && !await core.Sys_Users.AsNoTracking().AnyAsync(u =>
                    u.TenantId == space.CurrentTenantId && u.Id == actor && u.Enable, ct))
                throw new SpaceJobProcessingException(SpaceJobFailureKind.Security, "SPACE_DESIGN_ACCESS_REVOKED",
                    "审核人账号已失效，请由有权限的设计员重新匹配并审核。");
            throw new SpaceJobProcessingException(SpaceJobFailureKind.Transient, "SPACE_DESIGN_AUTHORITY_REQUIRED",
                reviewer ? "暂时无法核实审核人权限，请稍后按原作业恢复。" : "当前无法确认设计申请人，请稍后按原作业恢复。");
        }
        throw new SpaceJobProcessingException(SpaceJobFailureKind.Security, "SPACE_DESIGN_ACCESS_REVOKED",
            "作业原申请人已无设计编辑权限。");
    }

    private static SpaceJobProcessingException Inactive() => new(SpaceJobFailureKind.Transient, "SPACE_ARTIFACT_TENANT_INACTIVE",
        "The tenant is paused or expired. The artifact Job can retry when the tenant is active.");
}
