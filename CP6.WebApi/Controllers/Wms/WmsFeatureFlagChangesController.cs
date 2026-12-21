using CP6.WebApi.Controllers.Erp;
using CP6.Core.Auth;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CP6.WebApi.Controllers.Wms;

[ApiController]
[OrderOwnerResult]
[Route("api/v2/admin/wms-feature-changes")]
[Authorize]
public sealed class WmsFeatureFlagChangesController : ControllerBase
{
    private readonly IWmsFeatureFlagChangeService _service;
    private readonly ICurrentPermissionContext _permissions;
    private IWmsControlFeatures Controls => _service as IWmsControlFeatures
        ?? throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("REQUIRED_FENCED", 503);

    [HttpGet("~/api/wms/controls/features/{warehouse}")]
    [RequirePermission("wms-mobile", "device-manage", HideDeniedResource = true)]
    public Task<FeatureContext> Context(string warehouse, CancellationToken ct) => Controls.FeatureAsync(warehouse, ct);

    [HttpGet("~/api/wms/controls/feature-changes/{id:guid}")]
    [RequirePermission("wms-mobile", "device-manage", HideDeniedResource = true)]
    public Task<FeatureView> Detail(Guid id, CancellationToken ct) => Controls.ChangeAsync(id, ct);

    [HttpGet("~/api/wms/controls/operations/{operationId:guid}")]
    [RequirePermission("wms-mobile", "device-manage", HideDeniedResource = true)]
    public Task<FeatureReceipt> Original(Guid operationId, string contractVersion, string command, string targetKey, CancellationToken ct)
    {
        if (contractVersion != WmsControl.Contract) throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("RESOURCE_NOT_FOUND",404);
        return Controls.OriginalFeatureAsync(operationId, command, targetKey, ct);
    }

    [HttpPost("~/api/wms/controls/feature-changes")]
    [RequirePermission("wms-mobile", "device-manage")]
    public async Task<IActionResult> Create([FromBody] System.Text.Json.JsonElement body, CancellationToken ct) =>
        Result(await Controls.CreateFeatureAsync(WmsControl.Decode<CreateFeature>(body), ct));

    [HttpPost("~/api/wms/controls/feature-changes/{id:guid}/approval-requests")]
    [RequirePermission("wms-mobile", "device-manage")]
    public async Task<IActionResult> SubmitApproval(Guid id, [FromBody] System.Text.Json.JsonElement body, CancellationToken ct) =>
        Result(await Controls.SubmitFeatureAsync(id, WmsControl.Decode<SubmitFeature>(body), ct));

    [HttpPost("~/api/wms/controls/feature-changes/{id:guid}/drain-preparations")]
    [RequirePermission("wms-mobile", "device-manage")]
    public async Task<IActionResult> Prepare(Guid id, [FromBody] System.Text.Json.JsonElement body, CancellationToken ct) =>
        Result(await Controls.PrepareDrainAsync(id, WmsControl.Decode<PrepareDrain>(body), ct));

    [HttpPost("~/api/wms/controls/feature-changes/{id:guid}/drain-releases")]
    [RequirePermission("wms-mobile", "device-manage")]
    public async Task<IActionResult> ReleaseDrain(Guid id, [FromBody] System.Text.Json.JsonElement body, CancellationToken ct) =>
        Result(await Controls.ReleaseDrainAsync(id, WmsControl.Decode<ReleaseDrain>(body), ct));

    [HttpPost("~/api/wms/controls/feature-changes/{id:guid}/applications")]
    [RequirePermission("wms-mobile", "device-manage")]
    public async Task<IActionResult> Apply(Guid id, [FromBody] System.Text.Json.JsonElement body, CancellationToken ct) =>
        Result(await Controls.ApplyFeatureAsync(id, WmsControl.Decode<ApplyFeature>(body), ct));

    [HttpPost("~/api/wms/controls/feature-changes/{id:guid}/cancel")]
    [RequirePermission("wms-mobile", "device-manage")]
    public async Task<IActionResult> CancelDraft(Guid id, [FromBody] System.Text.Json.JsonElement body, CancellationToken ct) =>
        Result(await Controls.CancelFeatureAsync(id, WmsControl.Decode<CancelFeature>(body), ct));

    private IActionResult Result(FeatureReceipt r) => r.Code switch
    {
        "DRAFT" => StatusCode(201, r),
        "SUBMITTED" or "ACCEPTED_PENDING" => Accepted(r),
        "APPLIED" or "PREPARED" or "CANCELLED" or "RELEASED" => Ok(r),
        "FEATURE-DEPENDENCY" or "FEATURE-NO-CHANGE" => UnprocessableEntity(r),
        "OUTCOME_UNKNOWN" or "FAILED_NO_EFFECT" => StatusCode(503, r),
        _ => Conflict(r)
    };

    public WmsFeatureFlagChangesController(
        IWmsFeatureFlagChangeService service,
        ICurrentPermissionContext permissions)
    {
        _service = service;
        _permissions = permissions;
    }

    [HttpPost]
    [RequirePermission("wms-mobile", "device-manage")]
    public async Task<ActionResult<WmsFeatureFlagChangeDto>> Submit(
        CreateWmsFeatureFlagChangeRequest request,
        CancellationToken ct)
    {
        try
        {
            var actor = await _permissions.GetAsync();
            var result = await _service.SubmitAsync(
                request,
                actor.UserId,
                actor.UserName ?? User.Identity?.Name,
                ct);
            return Accepted(new
            {
                changeId = result.Id,
                approvalInstanceId = result.FlowInstanceId,
                status = result.Status,
                change = result,
            });
        }
        catch (WmsFeatureFlagChangeException ex)
        {
            return Problem(ex);
        }
        catch (DbUpdateException)
        {
            return Conflict(Error("WM-FEATURE-CHANGE-ACTIVE"));
        }
    }

    [HttpGet]
    [RequirePermission("wms-mobile", "device-manage")]
    public async Task<ActionResult<IReadOnlyList<WmsFeatureFlagChangeDto>>> Get(
        [FromQuery] WmsFeatureFlagChangeQuery query,
        CancellationToken ct)
        => Ok(await _service.GetAsync(query, ct));

    [HttpPost("{id:guid}/cancel")]
    [RequirePermission("wms-mobile", "device-manage")]
    public async Task<ActionResult> Cancel(Guid id, CancellationToken ct)
    {
        try
        {
            var actor = await _permissions.GetAsync();
            await _service.CancelAsync(
                id,
                actor.UserId,
                actor.UserName ?? User.Identity?.Name,
                ct);
            return NoContent();
        }
        catch (WmsFeatureFlagChangeException ex)
        {
            return Problem(ex);
        }
    }

    private ActionResult Problem(WmsFeatureFlagChangeException ex)
    {
        var payload = Error(ex.Code);
        return ex.Code switch
        {
            "WM-FEATURE-CHANGE-NOT-FOUND" => NotFound(payload),
            "WM-FEATURE-CHANGE-ACTIVE"
                or "WM-FEATURE-CHANGE-STALE"
                or "WM-FEATURE-CHANGE-NOT-PENDING" => Conflict(payload),
            "WM-FEATURE-CHANGE-CANCEL-FORBIDDEN" => StatusCode(
                StatusCodes.Status403Forbidden, payload),
            _ => BadRequest(payload),
        };
    }

    private static object Error(string code) => new { code, message = code };
}
