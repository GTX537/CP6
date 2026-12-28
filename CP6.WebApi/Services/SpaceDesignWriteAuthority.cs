using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Space;
using CP6.Core.Services.Sys;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.WebApi.Services;

internal sealed class SpaceDesignWriteAuthority(
    IHttpContextAccessor http,
    IServiceScopeFactory scopeFactory,
    ISpaceExecutionContext execution) : ISpaceDesignWriteAuthority, ISpaceDraftSourceWriter
{
    public Task HoldReferencesAsync(SpaceContext space, bool coding, CancellationToken ct) =>
        WithCoreAsync(space, core => SpaceSourceIdentityService.HoldDesignReferencesAsync(core, coding, ct), ct);

    // 仅取服务端预演已修改的原行。按表和物理行号隔离，不把草稿值覆盖到同逻辑号的发布父版。
    private static string DesignUpdates(SpaceContext space, Guid version)
    {
        var updates = space.ChangeTracker.Entries<SpaceRevisionEntity>()
            .Where(x => x.Entity.ModelVersionId == version && x.State == EntityState.Modified &&
                x.Entity is SpaceLocationRevision or SpaceRackRevision or SpaceRackLevelRevision or SpaceFloorRevision)
            .GroupBy(x => x.Metadata.GetTableName()!)
            .ToDictionary(g => g.Key, g => (object)g.ToDictionary(x => x.Entity.Id, x => x.Properties
                .Where(p => p.IsModified).ToDictionary(p => p.Metadata.GetColumnName(), p => p.CurrentValue)));
        // 属性可以新增或软删除。仅传本次跟踪的逐位后像，未加载的属性仍由数据库读取。
        updates["Space_DesignAttribute"] = space.ChangeTracker.Entries<SpaceDesignAttribute>()
            .Where(x => x.Entity.TenantId == space.CurrentTenantId && x.Entity.ModelVersionId == version &&
                x.Entity.ObjectType == SpaceDesignAttributeObjectTypes.Location &&
                x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(x => new
            {
                x.Entity.Id, x.Entity.ObjectLogicalId, x.Entity.Namespace, x.Entity.Key, x.Entity.Value, x.Entity.Unit,
                IsDeleted = x.Entity.IsDeleted || x.State == EntityState.Deleted
            }).ToArray();
        return JsonSerializer.Serialize(updates);
    }

    public Task CheckDesignAsync(SpaceContext space, Guid site, Guid version, Guid floor, long content,
        Guid batch, Guid[] locations, CancellationToken ct) =>
        WithCoreAsync(space, core => SpaceSourceIdentityService.CheckDesignEditAsync(core, execution.ActorId,
            site, version, floor, content, batch, locations, () => DesignUpdates(space, version), ct), ct);

    public Task SaveDesignAsync(SpaceContext space, Guid site, Guid version, Guid floor, long content,
        Guid batch, Guid[] locations, CancellationToken ct) =>
        WithCoreAsync(space, core => SpaceSourceIdentityService.SaveDesignEditAsync(core, execution.ActorId,
            site, version, floor, content, batch, locations, () => DesignUpdates(space, version),
            t => space.SaveChangesAsync(t), ct), ct);

    private async Task WithCoreAsync(SpaceContext space, Func<CP6Context, Task> action, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContext>().CurrentTenantId = space.CurrentTenantId;
        var core = services.GetRequiredService<CP6Context>();
        core.Database.SetDbConnection(space.Database.GetDbConnection(), contextOwnsConnection: false);
        await core.Database.UseTransactionAsync(space.Database.CurrentTransaction!.GetDbTransaction(), ct);
        try
        {
            await action(core);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 404 or 409 or 422)
        {
            throw new SpaceProblemException(error.Message, error.Status, "位置来源或版本已变化，请保留输入并重新预览。",
                recoveryAction: "preview-master-again");
        }
    }

    public Task AuthorizeAsync(SpaceContext context, string requiredPermission, CancellationToken ct, string? additionalPermission = null)
        => CheckAsync(context, requiredPermission, additionalPermission, ct);

    public Task ConfirmSessionAsync(SpaceContext context, CancellationToken ct)
        => CheckAsync(context, requiredPermission: null, additionalPermission: null, ct);

    private async Task CheckAsync(SpaceContext space, string? requiredPermission, string? additionalPermission, CancellationToken ct)
    {
        // Internal Space work has its own execution context. This boundary consumes the HTTP session.
        if (http.HttpContext is not { } request)
            return;

        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<ITenantContext>().CurrentTenantId = space.CurrentTenantId;
        var core = services.GetRequiredService<CP6Context>();
        try
        {
            core.Database.SetDbConnection(space.Database.GetDbConnection(), contextOwnsConnection: false);
            await core.Database.UseTransactionAsync(space.Database.CurrentTransaction!.GetDbTransaction(), ct);
            if (requiredPermission is not null)
                await AuthenticationCompletionGateV1.AcquireAsync(core, ct);

            var actor = await IamAdministrationHttpV1.CurrentActor(request, services, ct, allowImpersonation: true);
            if (actor != execution.ActorId)
                throw new IamAdministrationExceptionV1(401, "REAUTH_REQUIRED");
            if (requiredPermission is not null)
            {
                var current = await services.GetRequiredService<ICurrentPermissionContext>().GetAsync();
                if (requiredPermission == "space:model:read" &&
                    !await (from a in core.Sys_MenuActions.AsNoTracking() join m in core.Sys_Menus on a.MenuId equals m.MenuId
                            where m.Enable && m.MenuKey == "space" && a.ActionCode == "model:read" select a).AnyAsync(ct))
                    throw new SpaceProblemException(SpaceErrorCodes.PermissionDenied, 403, "当前无法披露该设计版本。");
                if (!current.ActionKeys.Contains(requiredPermission) ||
                    (additionalPermission is not null && !current.ActionKeys.Contains(additionalPermission)))
                    throw new SpaceProblemException(SpaceErrorCodes.PermissionDenied, 403,
                        "The Space request was denied.", recoveryAction: "request-access");
            }
        }
        catch (IamAdministrationExceptionV1 error) when (error.Status == 401)
        {
            throw new SpaceProblemException(SpaceErrorCodes.AuthenticationRequired, 401,
                "Authentication is required.", recoveryAction: "authenticate");
        }
        catch (Exception error) when ((error is DbException or CurrentPermissionUnavailableException or TimeoutException)
            && !DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
        {
            throw new SpaceProblemException("SPACE_AUTHORITY_UNAVAILABLE", 503,
                "The Space write authority is unavailable.", retryable: true);
        }
    }
}
