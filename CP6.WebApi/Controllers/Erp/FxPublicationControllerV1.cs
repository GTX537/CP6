using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Auth;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Erp;

[ApiController, Authorize, OrderOwnerResult]
[Route("api/fin/fx/v1")]
public sealed class FxPublicationControllerV1(FxPublicationOwnerV1 owner) : ControllerBase
{
    private Guid ContextToken => Guid.TryParse(Request.Headers["X-Finance-Context"], out var token) ? token : Guid.Empty;
    private Task<Guid> Actor(CancellationToken ct) => IamAdministrationHttpV1.CurrentActor(HttpContext, ct);

    [HttpGet("options")]
    public Task<object> Options(CancellationToken ct) => owner.Options(Actor, ct);
    [HttpGet("rates")]
    public Task<object> Rates(CancellationToken ct, string? baseCurrency = null, string? quoteCurrency = null, string? rateType = null,
        string? provider = null, string? cursor = null, int limit = 100) =>
        owner.Rates(ContextToken, baseCurrency, quoteCurrency, rateType, provider, cursor, limit, Actor, ct);
    [HttpGet("rates/{id:guid}/versions")]
    public Task<object> Versions(Guid id, CancellationToken ct) => owner.Versions(ContextToken, id, Actor, ct);
    [HttpGet("rates/{id:guid}")]
    public Task<object> Detail(Guid id, CancellationToken ct) => owner.Detail(ContextToken, id, Actor, ct);
    [HttpPost("rate-creation-contexts")]
    public Task<object> Creation(FxCreationQuery query, CancellationToken ct) => owner.Creation(ContextToken, query, Actor, ct);
    [HttpGet("rates/{id:guid}/workflow-context")]
    public Task<object> Workflow(Guid id, CancellationToken ct, string purpose = "CONTENT", Guid? policyId = null) =>
        owner.WorkflowContext(ContextToken, id, purpose, policyId, Actor, ct);
    [HttpPost("rates/{id:guid}/release-preview")]
    public Task<object> Preview(Guid id, FxCommand command, CancellationToken ct) => owner.Preview(ContextToken, id, command, Actor, ct);
    [HttpGet("restore-requests")]
    public Task<object> Requests(Guid? seriesId, CancellationToken ct, Guid? cursor = null, int limit = 100) =>
        owner.Requests(ContextToken, seriesId, cursor, limit, Actor, ct);
    [HttpGet("restore-requests/{id:guid}/review-context")]
    public Task<object> RequestContext(Guid id, CancellationToken ct, bool execute = false) =>
        owner.RequestContext(ContextToken, id, execute, Actor, ct);
    [HttpPost("resolutions")]
    public Task<object> Resolve(FxResolutionQuery query, CancellationToken ct) => owner.Resolve(ContextToken, query, Actor, ct);
    [HttpPost("use-selections"), RequirePermission(FxPublicationOwnerV1.Resource, "resolve")]
    public Task<object> SelectForUse(FxResolutionQuery query, CancellationToken ct) => owner.SelectForUse(ContextToken, query, Actor, ct);
    [HttpGet("order-uses/{id:guid}")]
    public Task<object> OriginalOrderUse(Guid id, [FromServices] OrderReadOwnerV1 orderRead, CancellationToken ct) =>
        owner.OriginalOrderUse(ContextToken, id, orderRead, Actor, ct);
    [HttpGet("commands/{id:guid}")]
    public Task<object> Original(Guid id, string originalRouteKey, CancellationToken ct) =>
        owner.Original(ContextToken, id, originalRouteKey, Actor, ct);

    [HttpPost("rates/drafts")]
    public Task<IActionResult> Draft(FxCommand command, CancellationToken ct) => Write("create", null, command, ct);
    [HttpPost("rates/{id:guid}/revisions")]
    public Task<IActionResult> Revise(Guid id, FxCommand command, CancellationToken ct) => Write("revise", id, command, ct);
    [HttpPost("proposals/{id:guid}/submit")]
    public Task<IActionResult> Submit(Guid id, FxCommand command, CancellationToken ct) => Write("submit", id, command, ct);
    [HttpPost("proposals/{id:guid}/decisions")]
    public Task<IActionResult> Review(Guid id, FxCommand command, CancellationToken ct) => Write("review", id, command, ct);
    [HttpPost("rates/{id:guid}/release")]
    public Task<IActionResult> Release(Guid id, FxCommand command, CancellationToken ct) => Write("release", id, command, ct);
    [HttpPost("rates/{id:guid}/control")]
    public Task<IActionResult> Control(Guid id, FxCommand command, CancellationToken ct) =>
        Write(command.Action switch
        {
            "SUSPEND" => "suspend",
            "RETIRE" => "retire",
            "RESTORE" => "restore-execute",
            _ => throw new OrderPriceCorrectionException("INVALID_CONTROL_ACTION", 400)
        }, id, command, ct);
    [HttpPost("rates/{id:guid}/restore-requests")]
    public Task<IActionResult> RequestRestore(Guid id, FxCommand command, CancellationToken ct) => Write("restore-request", id, command, ct);
    [HttpPost("restore-requests/{id:guid}/decisions")]
    public Task<IActionResult> ReviewRestore(Guid id, FxCommand command, CancellationToken ct) => Write("restore-review", id, command, ct);

    private async Task<IActionResult> Write(string route, Guid? target, FxCommand command, CancellationToken ct)
    {
        try
        {
            var result = await owner.Execute(ContextToken, route, target, command, Actor, ct);
            if (result is FxReceipt { ErrorStatus: int status, ErrorCode: string error })
                return StatusCode(status, new { code = status, message = error, command.CommandId });
            return Ok(result);
        }
        catch (OrderPriceCorrectionException e) when (e.Message == "IAM_OPERATION_UNKNOWN")
        {
            return Accepted(new { kind = "OUTCOME_UNKNOWN", command.CommandId, originalRouteKey = route, provesPermanentNoEffect = false });
        }
    }
}
