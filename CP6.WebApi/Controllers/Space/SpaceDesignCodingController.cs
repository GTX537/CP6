using System.ComponentModel.DataAnnotations;
using CP6.Core.Auth;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.WebApi.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Space;

[ApiController]
[Authorize]
[SpaceDesignV1Contract]
[Route("api/space/design/v1")]
[ProducesResponseType(
    typeof(SpaceDesignProblemDetails),
    StatusCodes.Status400BadRequest,
    "application/problem+json")]
[ProducesResponseType(
    typeof(SpaceDesignProblemDetails),
    StatusCodes.Status401Unauthorized,
    "application/problem+json")]
[ProducesResponseType(
    typeof(SpaceDesignProblemDetails),
    StatusCodes.Status403Forbidden,
    "application/problem+json")]
[ProducesResponseType(
    typeof(SpaceDesignProblemDetails),
    StatusCodes.Status404NotFound,
    "application/problem+json")]
[ProducesResponseType(
    typeof(SpaceDesignProblemDetails),
    StatusCodes.Status409Conflict,
    "application/problem+json")]
[ProducesResponseType(
    typeof(SpaceDesignProblemDetails),
    StatusCodes.Status422UnprocessableEntity,
    "application/problem+json")]
[ProducesResponseType(
    typeof(SpaceDesignProblemDetails),
    StatusCodes.Status500InternalServerError,
    "application/problem+json")]
public sealed class SpaceDesignCodingController(
    ISpaceDesignCodingService service) : ControllerBase
{
    [HttpPost("versions/{versionId:guid}/floors/{floorLogicalId:guid}/master-commands:preview")]
    [RequirePermission("space", "model:edit", UseProblemDetails = true)]
    public Task<SpaceMasterProposal> PreviewMaster(Guid versionId, Guid floorLogicalId,
        [FromBody, Required] SpaceMasterCommand command, CancellationToken ct) =>
        service.PreviewMasterAsync(versionId, floorLogicalId, command, ct);

    [HttpPost("versions/{versionId:guid}/floors/{floorLogicalId:guid}/master-commands:apply")]
    [RequirePermission("space", "model:edit", UseProblemDetails = true)]
    public Task<System.Text.Json.JsonElement> ApplyMaster(Guid versionId, Guid floorLogicalId,
        [FromBody, Required] SpaceMasterCommand command, CancellationToken ct) =>
        service.ApplyMasterAsync(versionId, floorLogicalId, command, ct);

    [HttpGet("versions/{versionId:guid}/floors/{floorLogicalId:guid}/command-batches/context")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public async Task<IActionResult> ReadCommandContext(Guid versionId, Guid floorLogicalId, CancellationToken ct)
    {
        var result = await service.ReadMasterContextAsync(versionId, floorLogicalId, ct);
        return result.HasValue ? Ok(result.Value) : NotFound(new { code = 404, message = "RESOURCE_NOT_FOUND" });
    }

    // 正文可能包含整批图元，不能放进 URL。只核对原命令，不提交设计变更。
    [HttpPost("versions/{versionId:guid}/floors/{floorLogicalId:guid}/command-batches/{commandBatchId:guid}/registration")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public async Task<IActionResult> CheckCommandRegistration(Guid versionId, Guid floorLogicalId, Guid commandBatchId,
        [FromBody, Required] SpaceMasterCheck request, CancellationToken ct)
    {
        var result = await service.CheckMasterRegistrationAsync(versionId, floorLogicalId, commandBatchId, request, ct);
        return result.HasValue ? Ok(result.Value) : NotFound(new { code = 404, message = "RESOURCE_NOT_FOUND" });
    }

    [HttpGet("versions/{versionId:guid}/floors/{floorLogicalId:guid}/command-batches/{commandBatchId:guid}")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public async Task<IActionResult> ReadCommandBatch(Guid versionId, Guid floorLogicalId, Guid commandBatchId, CancellationToken ct)
    {
        var result = await service.ReadMasterResultAsync(versionId, floorLogicalId, commandBatchId, ct);
        return result.HasValue ? Ok(result.Value) : NotFound(new { code = 404, message = "RESOURCE_NOT_FOUND" });
    }

    [HttpGet("versions/{versionId:guid}/floors/{floorLogicalId:guid}/command-batches/{commandBatchId:guid}/registration")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public async Task<IActionResult> ReadCommandRegistration(Guid versionId, Guid floorLogicalId, Guid commandBatchId, CancellationToken ct)
    {
        var registered = await service.ReadMasterRegistrationAsync(versionId, floorLogicalId, commandBatchId, ct);
        if (!registered.HasValue) return NotFound(new { code = 404, message = "RESOURCE_NOT_FOUND" });
        return Ok(new { modelVersionId = versionId, floorLogicalId, commandBatchId,
            registration = registered.Value ? "REGISTERED" : "NOT_REGISTERED" });
    }

    [HttpPost(
        "versions/{versionId:guid}/floors/{floorLogicalId:guid}/location-codes:preview")]
    [RequirePermission("space", "model:edit", UseProblemDetails = true)]
    [ProducesResponseType<PreviewSpaceLocationCodesResponse>(
        StatusCodes.Status200OK)]
    public Task<PreviewSpaceLocationCodesResponse> PreviewLocationCodes(
        Guid versionId,
        Guid floorLogicalId,
        [FromBody, Required] PreviewSpaceLocationCodesRequest request,
        CancellationToken cancellationToken) =>
        service.PreviewLocationCodesAsync(
            versionId,
            floorLogicalId,
            request,
            cancellationToken);

    [HttpPost(
        "versions/{versionId:guid}/floors/{floorLogicalId:guid}/location-codes:apply")]
    [RequirePermission("space", "model:edit", UseProblemDetails = true)]
    [ProducesResponseType<ApplySpaceLocationCodesResponse>(
        StatusCodes.Status200OK)]
    public Task<ApplySpaceLocationCodesResponse> ApplyLocationCodes(
        Guid versionId,
        Guid floorLogicalId,
        [FromBody, Required] ApplySpaceLocationCodesRequest request,
        CancellationToken cancellationToken) =>
        service.ApplyLocationCodesAsync(
            versionId,
            floorLogicalId,
            request,
            cancellationToken);
}
