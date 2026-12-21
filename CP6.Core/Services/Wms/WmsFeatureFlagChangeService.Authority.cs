using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Platform;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

public sealed partial class WmsFeatureFlagChangeService
{
    private readonly IamAdministrationV1? _administration;
    private readonly TenantManagementSessionV1? _session;
    private readonly CancellationToken _requestCancellation;

    public WmsFeatureFlagChangeService(CP6Context db, IApprovalService approval, ITaskCenterService taskCenter,
        IamAdministrationV1? administration, TenantManagementSessionV1? session,
        CancellationToken requestCancellation = default, ScopeAuthorizationFenceV1? controlScope = null) : this(db, approval, taskCenter)
    {
        _controlScope = controlScope;
        _administration = administration; _session = session; _requestCancellation = requestCancellation;
    }

    public Task<WmsFeatureFlagChangeDto> SubmitAsync(CreateWmsFeatureFlagChangeRequest request,
        Guid requestedById, string? requestedBy, CancellationToken ct = default)
        => ExecuteFeatureRequest(false, async (actor, t) =>
        {
            if (actor != null)
            {
                var warehouse = NormalizeWarehouse(request.WarehouseCd);
                if (!await _db.Warehouses.AnyAsync(w => !w.IsDeleted && w.WarehouseCd == warehouse, t))
                    throw Error("WM-V2-WAREHOUSE-NOT-FOUND");
                if (!(await FeatureSources.Allowed(_db,actor,t)).Contains(warehouse)) throw WmsControl.Hidden();
                if (await _db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_wms_ctrl_v3.events e
                    WHERE e.tenant_id={_db.CurrentTenantId} AND e.warehouse={warehouse}
                      AND NOT EXISTS(SELECT FROM cp6_wms_ctrl_v3.events n WHERE n.tenant_id=e.tenant_id
                        AND n.change_id=e.change_id AND n.revision>e.revision)
                      AND (e.state NOT IN ('APPLIED','STALE','RELEASED','CANCELLED','REJECTED_NO_EFFECT')
                        OR e.state='STALE' AND (SELECT g.state FROM cp6_wms_ctrl_v3.gates g
                            WHERE g.tenant_id=e.tenant_id AND g.environment_id=e.environment_id
                              AND g.warehouse=e.warehouse AND g.change_id=e.change_id
                            ORDER BY g.sequence DESC LIMIT 1)='PREPARED')) AS "Value"
                    """).SingleAsync(t)) throw Error("WM-FEATURE-CHANGE-ACTIVE");
            }
            return await SubmitCoreAsync(request, actor?.UserId ?? requestedById, actor == null ? requestedBy : actor.UserName, t);
        }, ct);

    public Task<IReadOnlyList<WmsFeatureFlagChangeDto>> GetAsync(WmsFeatureFlagChangeQuery query,
        CancellationToken ct = default)
        => ExecuteFeatureRequest(true, async (actor, t) => await GetCoreAsync(query,t,
            actor == null ? null : await FeatureSources.Allowed(_db,actor,t)), ct);

    public Task<IReadOnlyList<WmsFeatureFlagDto>> GetFeaturesAsync(CancellationToken ct = default)
        => ExecuteFeatureRequest(true, async (actor, t) => await GetFeaturesCoreAsync(t,
            actor == null ? null : await FeatureSources.Allowed(_db,actor,t)), ct, featureConfiguration: true);

    public async Task CancelAsync(Guid id, Guid requestedById, string? requestedBy, CancellationToken ct = default)
    {
        await ExecuteFeatureRequest(false, async (actor, token) =>
        {
            if (actor != null)
            {
                var allowed = await FeatureSources.Allowed(_db,actor,token);
                if (!await _db.WmsFeatureFlagChanges.AsNoTracking().AnyAsync(x => x.Id == id && allowed.Contains(x.WarehouseCd),token))
                    throw WmsControl.Hidden();
            }
            await CancelCoreAsync(id, actor == null ? requestedById : actor.UserId,
                actor == null ? requestedBy : actor.UserName, token);
            return true;
        }, ct);
    }

    private async Task<T> ExecuteFeatureRequest<T>(bool read,
        Func<UserPermissionContext?, CancellationToken, Task<T>> body, CancellationToken ct, bool featureConfiguration = false)
    {
        if (!_db.Database.IsNpgsql()) return await body(null, ct);
        if (_administration?.Owns(_db) != true || _session == null)
            throw new OrderPriceCorrectionException("WMS_FEATURE_AUTHORITY_UNAVAILABLE", 503);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _requestCancellation);
        try
        {
            return await _administration.ExecuteCurrentAsync("wms-mobile:device-manage", _session.CurrentActor,
                async (actor, token) =>
                {
                    await _db.Database.ExecuteSqlRawAsync("LOCK TABLE public.\""
                        + (featureConfiguration ? "T_WmsFeatureFlag" : "T_WmsFeatureFlagChange") + "\" IN "
                        + (read ? "SHARE" : "SHARE ROW EXCLUSIVE") + " MODE", token);
                    if (!read)
                        await _db.Database.ExecuteSqlRawAsync("""
                            LOCK TABLE public."T_Warehouse", public."T_WmsFeatureFlag", public."Wf_ApprovalBinding",
                                public."Wf_FlowDef", public."Wf_FlowDefVersion" IN SHARE MODE
                            """, token);
                    await WmsControl.RequireAccess(_db, actor, "wms-mobile", "device-manage", !read, token);
                    var result = await body(actor, token);
                    if (await _session.CurrentActor(token) != actor.UserId)
                        throw new OrderPriceCorrectionException("REAUTH_REQUIRED", 401);
                    return result;
                }, linked.Token);
        }
        catch (IamAdministrationExceptionV1 error)
        {
            throw new OrderPriceCorrectionException(error.Message == "IAM_OPERATION_UNKNOWN"
                ? "WMS_FEATURE_OUTCOME_UNKNOWN" : error.Message, error.Status, error);
        }
        catch (InvalidOperationException error) when (error.Message is "E-WF-031" or "E-WF-032" or "E-WF-033" or "E-WF-034")
        { throw new OrderPriceCorrectionException("WMS_FEATURE_WORKFLOW_UNAVAILABLE", 503, error); }
        catch (Exception error) when (error is DbException or DbUpdateException)
        { throw new OrderPriceCorrectionException("WMS_FEATURE_AUTHORITY_UNAVAILABLE", 503, error); }
    }
}
