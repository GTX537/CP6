using System.ComponentModel.DataAnnotations;
using CP6.Core.Auth;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.WebApi.Filters;
using CP6.WebApi.OpenApi;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Space;

[ApiController]
[Authorize]
[SpaceDesignV1Contract]
[ImportNoStore]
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
    StatusCodes.Status503ServiceUnavailable,
    "application/problem+json")]
[ProducesResponseType(
    typeof(SpaceDesignProblemDetails),
    StatusCodes.Status500InternalServerError,
    "application/problem+json")]
public sealed class SpaceExcelCadMatchController(
    ISpaceExcelCadMatchService service,
    ISpaceExcelCadApplyService applyService) : ControllerBase
{
    [HttpPost("versions/{versionId:guid}/excel-cad-matches")]
    [SpaceAuditOperation(
        "space.excel-cad-match.start",
        "ModelVersion",
        ResourceIdArgument = "versionId",
        PermissionCode = "space:model:edit")]
    [RequirePermission("space", "model:edit", HideDeniedResource = true)]
    [ImportDisclosure]
    [ProducesResponseType<StartSpaceExcelCadMatchResponse>(
        StatusCodes.Status202Accepted)]
    public async Task<IActionResult> StartMatch(
        Guid versionId,
        [FromHeader(Name = "Idempotency-Key"), Required]
        string idempotencyKey,
        [FromBody, Required] StartSpaceExcelCadMatchRequest request,
        CancellationToken cancellationToken)
    {
        var result = await service.StartAsync(
            versionId,
            request,
            idempotencyKey,
            cancellationToken);
        Response.Headers["Idempotent-Replay"] =
            result.IdempotentReplay ? "true" : "false";
        return Accepted(result.JobStatusUrl, result);
    }

    [HttpGet("versions/{versionId:guid}/excel-cad-matches/{jobId:guid}")]
    [SpaceAuditOperation(
        "space.excel-cad-match.read",
        "Job",
        ResourceIdArgument = "jobId",
        PermissionCode = "space:model:read",
        AuditRead = true)]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    [ImportDisclosure]
    [ProducesResponseType<SpaceExcelCadMatchDto>(StatusCodes.Status200OK)]
    public Task<SpaceExcelCadMatchDto> GetMatch(
        Guid versionId,
        Guid jobId,
        [FromQuery] string? disposition = null,
        [FromQuery] string? rackCode = null,
        [FromQuery] string? sourceRef = null,
        [FromQuery] bool onlyLocatable = false,
        [FromQuery] int limit = 0,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default) =>
        service.GetAsync(
            versionId,
            jobId,
            disposition,
            rackCode,
            sourceRef,
            onlyLocatable,
            limit,
            cursor,
            cancellationToken);

    [HttpGet("versions/{versionId:guid}/excel-cad-matches/{jobId:guid}/review-operations/{operationId:guid}")]
    [SpaceAuditOperation("space.excel-cad-match.review.read", "Job", ResourceIdArgument = "jobId",
        PermissionCode = "space:model:read", AuditRead = true)]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    [ImportDisclosure]
    public Task<SpaceImportReviewLookup> LookupReview(Guid versionId, Guid jobId, Guid operationId, CancellationToken ct)
        => service.LookupReviewAsync(versionId, jobId, operationId, ct);

    [HttpGet("versions/{versionId:guid}/excel-cad-matches/{jobId:guid}/files/{fileId:guid}")]
    [SpaceAuditOperation("space.excel-cad-match.download", "Job", ResourceIdArgument = "jobId",
        PermissionCode = "space:model:read", AuditRead = true)]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    [ImportDisclosure]
    public async Task<IActionResult> Download(Guid versionId, Guid jobId, Guid fileId, CancellationToken ct)
    {
        var file = await service.DownloadAsync(versionId, jobId, fileId, ct);
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(file.Content, "application/octet-stream", file.FileName);
    }

    [HttpPost(
        "versions/{versionId:guid}/excel-cad-matches/{matchJobId:guid}/confirmations")]
    [SpaceAuditOperation(
        "space.excel-cad-match.confirm",
        "Job",
        ResourceIdArgument = "matchJobId",
        PermissionCode = "space:model:edit")]
    [RequirePermission("space", "model:edit", UseProblemDetails = true)]
    [ProducesResponseType<ConfirmSpaceExcelCadMatchResponse>(
        StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ConfirmMatch(
        Guid versionId,
        Guid matchJobId,
        [FromHeader(Name = "Idempotency-Key"), Required]
        string idempotencyKey,
        [FromBody, Required] ConfirmSpaceExcelCadMatchRequest request,
        CancellationToken cancellationToken)
    {
        var result = await applyService.ConfirmAsync(
            versionId,
            matchJobId,
            request,
            idempotencyKey,
            cancellationToken);
        Response.Headers["Idempotent-Replay"] =
            result.IdempotentReplay ? "true" : "false";
        return Accepted(result.JobStatusUrl, result);
    }

    [HttpGet(
        "versions/{versionId:guid}/excel-cad-matches/{matchJobId:guid}/" +
        "confirmations/{applyJobId:guid}")]
    [SpaceAuditOperation(
        "space.excel-cad-match.confirmation.read",
        "Job",
        ResourceIdArgument = "applyJobId",
        PermissionCode = "space:model:read",
        AuditRead = true)]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    [ImportDisclosure]
    [ProducesResponseType<SpaceExcelCadApplyDto>(StatusCodes.Status200OK)]
    public Task<SpaceExcelCadApplyDto> GetConfirmation(
        Guid versionId,
        Guid matchJobId,
        Guid applyJobId,
        CancellationToken cancellationToken = default) =>
        applyService.GetAsync(
            versionId,
            matchJobId,
            applyJobId,
            cancellationToken);

    [HttpPost(
        "versions/{versionId:guid}/excel-cad-matches/{matchJobId:guid}/" +
        "confirmations/{applyJobId:guid}:compensate")]
    [SpaceAuditOperation(
        "space.excel-cad-match.confirmation.compensate",
        "Job",
        ResourceIdArgument = "applyJobId",
        PermissionCode = "space:model:edit")]
    [RequirePermission("space", "model:edit", UseProblemDetails = true)]
    [ProducesResponseType<CompensateSpaceExcelCadApplyResponse>(
        StatusCodes.Status200OK)]
    public async Task<ActionResult<CompensateSpaceExcelCadApplyResponse>>
        CompensateConfirmation(
            Guid versionId,
            Guid matchJobId,
            Guid applyJobId,
            [FromHeader(Name = "Idempotency-Key"), Required]
            string idempotencyKey,
            [FromBody, Required] CompensateSpaceExcelCadApplyRequest request,
            CancellationToken cancellationToken)
    {
        var result = await applyService.CompensateAsync(
            versionId,
            matchJobId,
            applyJobId,
            request,
            idempotencyKey,
            cancellationToken);
        Response.Headers["Idempotent-Replay"] =
            result.IdempotentReplay ? "true" : "false";
        return Ok(result);
    }
}

// 统一错误中间件会清空既有响应头。发出响应前统一设置，覆盖模型校验、拒绝和文件响应。
internal sealed class ImportNoStoreAttribute : Attribute, Microsoft.AspNetCore.Mvc.Filters.IResourceFilter
{
    public void OnResourceExecuting(Microsoft.AspNetCore.Mvc.Filters.ResourceExecutingContext context)
    {
        var response = context.HttpContext.Response;
        response.OnStarting(() =>
        {
            response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
    }

    public void OnResourceExecuted(Microsoft.AspNetCore.Mvc.Filters.ResourceExecutedContext context) { }
}

internal sealed class ImportDisclosureAttribute : Microsoft.AspNetCore.Mvc.Filters.ExceptionFilterAttribute
{
    public override void OnException(Microsoft.AspNetCore.Mvc.Filters.ExceptionContext context)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        if (context.Exception is not SpaceProblemException { StatusCode: 403 or 404 }) return;
        context.Result = new ObjectResult(new { code = 404, message = "RESOURCE_NOT_FOUND" }) { StatusCode = 404 };
        context.ExceptionHandled = true;
    }
}
