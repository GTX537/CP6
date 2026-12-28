using System.Security.Claims;
using CP6.Core.Auth;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Erp;

[ApiController]
[Authorize]
[Route("api/quotations/formal")]
public sealed class FormalQuoteController(FormalQuoteOwnerV1 owner) : ControllerBase
{
    [HttpGet("{id:guid}/summary")]
    public async Task<IActionResult> Summary(Guid id, [FromQuery] long? version, CancellationToken ct)
    {
        try
        {
            Response.Headers.CacheControl = "no-store";
            return Ok(new { code = 0, data = await owner.SummaryAsync(id, version, ct) });
        }
        catch (OrderPriceCorrectionException error) { return Refuse(error.Message, error.Status); }
        catch (ScopeAuthorizationExceptionV1 error) { return Refuse(error.Message, error.Status); }
    }

    [HttpGet("{id:guid}")]
    public Task<IActionResult> Read(Guid id, [FromQuery] long? version, CancellationToken ct) =>
        Reply(() => owner.ReadAsync(id, version, ct));

    [HttpGet("operations/{operation:guid}")]
    public Task<IActionResult> Recover(Guid operation, CancellationToken ct) =>
        Reply(() => owner.RecoverAsync(operation, ct), includeRequest: true);

    [HttpPost("{id:guid}/candidates")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "edit", HideDeniedResource = true)]
    public async Task<IActionResult> Candidates(Guid id, [FromBody] QuoteBodyV1 body, CancellationToken ct)
    {
        try
        {
            var items = await owner.CandidatesAsync(id, Request.Headers.IfMatch.ToString(), body, ct);
            Response.Headers.CacheControl = "no-store";
            return Ok(new { code = 0, data = new { quoteId = id, eTag = Request.Headers.IfMatch.ToString(), request = body, items } });
        }
        catch (OrderPriceCorrectionException error) { return Refuse(error.Message, error.Status); }
        catch (ScopeAuthorizationExceptionV1 error) { return Refuse(error.Message, error.Status); }
    }

    [HttpPost("{id:guid}/selection")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "edit", HideDeniedResource = true)]
    public async Task<IActionResult> Select(Guid id, [FromBody] QuoteBodyV1 body, CancellationToken ct)
    {
        try
        {
            var selected = await owner.SelectAsync(id, Request.Headers.IfMatch.ToString(), body, ct);
            Response.Headers.CacheControl = "no-store";
            return Ok(new { code = 0, data = new { quoteId = id, eTag = Request.Headers.IfMatch.ToString(), request = body,
                selected.Context, selected.ExpiresAt, selected.Subject, selected.Sources, selected.Totals } });
        }
        catch (OrderPriceCorrectionException error) { return Refuse(error.Message, error.Status); }
        catch (ScopeAuthorizationExceptionV1 error) { return Refuse(error.Message, error.Status); }
    }

    [HttpPost("drafts")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "add", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Create([FromBody] QuoteCommandV1 command, CancellationToken ct) =>
        Write(command, command.Action is "CREATE" or "COPY", ct);

    [HttpPost("changes")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "edit", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Change([FromBody] QuoteCommandV1 command, CancellationToken ct) =>
        Write(command, command.Action is "SAVE" or "REVISE" or "SUBMIT" or "WITHDRAW", ct);

    [HttpPost("reviews")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "confirm", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Review([FromBody] QuoteCommandV1 command, CancellationToken ct) =>
        Write(command, command.Action is "RECEIVE" or "APPLY" or "SEAL", ct);

    private Task<IActionResult> Write(QuoteCommandV1 command, bool allowed, CancellationToken ct) =>
        Reply(() => allowed && Request.Headers.IfMatch.ToString() == (command.IfMatch ?? string.Empty)
            ? owner.ExecuteAsync(command, ct)
            : throw new OrderPriceCorrectionException("QUOTE_COMMAND_INVALID", 400), includeRequest: true);

    // 报价读门已核实租户与环境。恢复地址只能取本次请求主体，不能取报价创建人或浏览器显示名。
    private object? RecoveryScope(QuoteStateV1 state)
    {
        if (state.EvidenceMode != "REAL" || User?.Identity?.IsAuthenticated != true ||
            !Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var actorId) ||
            actorId == Guid.Empty) return null;
        var impersonatorId = "SELF";
        if (User.FindFirstValue("impersonator_id") is { } claim)
        {
            if (!Guid.TryParse(claim, out var id) || id == Guid.Empty) return null;
            impersonatorId = id.ToString("D");
        }
        return new { state.TenantId, state.EnvironmentId, actorId, impersonatorId };
    }

    private async Task<IActionResult> Reply(Func<Task<QuoteReceiptV1>> run, bool includeRequest = false)
    {
        try
        {
            var receipt = await run();
            var state = receipt.State;
            Response.Headers.ETag = receipt.ETag;
            Response.Headers.CacheControl = "no-store";
            return Ok(new
            {
                code = 0,
                data = new
                {
                    receipt.OperationId, receipt.Action, receipt.IntentDigest, receipt.ETag, receipt.Outcome, state.QuoteId,
                    state.Revision, state.Phase, state.VersionNo, state.EvidenceMode, state.Body, state.Sources,
                    recoveryScope = RecoveryScope(state),
                    submissionId = state.Review?.SubmissionId, decisionId = state.Review?.DecisionId,
                    decision = state.Review?.Decision, applicationId = state.Review?.ApplicationId,
                    state.CopiedFrom, state.CopiedVersion, state.Legacy, state.LegacyFields,
                    request = includeRequest ? receipt.OriginalRequest : null,
                    totals = state.Version?.Content.Totals, versionDigest = state.Version?.Digest,
                    disclosures = state.Version?.Content.Disclosures, conditions = state.Version?.Content.Engineering.Basis?.Conditions
                }
            });
        }
        catch (OrderPriceCorrectionException error) { return Refuse(error.Message, error.Status); }
        catch (ScopeAuthorizationExceptionV1 error) { return Refuse(error.Message, error.Status); }
    }

    private ObjectResult Refuse(string reason, int status) => status is 401 or 403 or 404
        ? StatusCode(404, new { code = 404, message = "RESOURCE_NOT_FOUND" }) : StatusCode(status, new { code = reason });
}
