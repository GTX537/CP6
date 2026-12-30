using CP6.Core.Auth;
using CP6.Core.Services.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CP6.WebApi.Controllers.Erp;

[ApiController, Authorize, Route("api/main/v1/quotations"), AcceptanceNoStore]
public sealed class QuoteAcceptanceController(FormalQuoteOwnerV1 owner) : ControllerBase
{
    [HttpPost("{id:guid}/versions/{versionNo:long}/order-intents")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "order-source.prepare", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> PrepareIntent(Guid id, long versionNo, [FromBody] QuoteOrderIntentInputV1 input, CancellationToken ct) =>
        Reply(() => owner.PrepareOrderIntent(id, versionNo, input, Headers(), ct));

    [HttpGet("{id:guid}/order-intents/{intentId:guid}")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "order-source.read", HideDeniedResource = true)]
    public Task<IActionResult> Intent(Guid id, Guid intentId, CancellationToken ct) =>
        Reply(() => owner.ReadOrderIntent(id, intentId, ct));

    [HttpPost("{id:guid}/order-intents/{intentId:guid}/cancel")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "order-source.prepare", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> CancelIntent(Guid id, Guid intentId, [FromBody] QuoteIntentCancelInputV1 input, CancellationToken ct) =>
        Reply(() => owner.CancelOrderIntent(id, intentId, input, Headers(), ct));

    [HttpPost("{id:guid}/customer-evidence/query")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "customer.evidence.read", HideDeniedResource = true)]
    public Task<IActionResult> Evidence(Guid id, [FromBody] QuoteEvidenceQueryV1 input, CancellationToken ct) =>
        Reply(() => owner.CustomerEvidence(id, input, ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/customer-decision-preview")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "customer.decide", HideDeniedResource = true)]
    public Task<IActionResult> Preview(Guid id, long versionNo, [FromBody] QuoteAcceptancePreviewInputV1 input, CancellationToken ct) =>
        Reply(() =>
        {
            var tags = Values("If-Match");
            if (tags.Length != 1 || tags[0].Contains(',')) throw new OrderPriceCorrectionException("QUOTE_COMMAND_INVALID", 400);
            return owner.PreviewAcceptance(id, versionNo, input, tags[0].Trim(' ', '\t'), ct);
        });

    [HttpPost("{id:guid}/versions/{versionNo:long}/customer-decisions")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "customer.decide", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Accept(Guid id, long versionNo, [FromBody] QuoteAcceptanceInputV1 input, CancellationToken ct) =>
        input?.Evidence?.Action is "REJECT" or "REVOKE_ACCEPTANCE"
            ? Reply(() => owner.ApplyAction(id, versionNo, input.Evidence.Action, input, null, Headers(), false, ct))
            : Reply(() => owner.AcceptQuote(id, versionNo, input!, Headers(), false, ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/customer-decisions/check")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "command.read", HideDeniedResource = true)]
    public Task<IActionResult> Check(Guid id, long versionNo, [FromBody] QuoteAcceptanceInputV1 input, CancellationToken ct) =>
        input?.Evidence?.Action is "REJECT" or "REVOKE_ACCEPTANCE"
            ? Reply(() => owner.CheckAction(id, versionNo, input.Evidence.Action, input, null, Headers(), ct))
            : Reply(() => owner.CheckAcceptance(id, versionNo, input!, Headers(), ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/control")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "control", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Withdraw(Guid id, long versionNo, [FromBody] QuoteReasonV1 input, CancellationToken ct) =>
        Reply(() => owner.ApplyAction(id, versionNo, "WITHDRAW", null, input.Reason, Headers(), false, ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/control/check")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "command.read", HideDeniedResource = true)]
    public Task<IActionResult> CheckWithdraw(Guid id, long versionNo, [FromBody] QuoteReasonV1 input, CancellationToken ct) =>
        Reply(() => owner.CheckAction(id, versionNo, "WITHDRAW", null, input.Reason, Headers(), ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/negotiations")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "negotiate", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Negotiate(Guid id, long versionNo, [FromBody] QuoteReasonV1 input, CancellationToken ct) =>
        Reply(() => owner.ApplyAction(id, versionNo, "NEGOTIATE", null, input.Reason, Headers(), false, ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/negotiations/check")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "command.read", HideDeniedResource = true)]
    public Task<IActionResult> CheckNegotiate(Guid id, long versionNo, [FromBody] QuoteReasonV1 input, CancellationToken ct) =>
        Reply(() => owner.CheckAction(id, versionNo, "NEGOTIATE", null, input.Reason, Headers(), ct));

    [HttpPost("{id:guid}/readiness/query")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "query", HideDeniedResource = true)]
    public Task<IActionResult> Current(Guid id, [FromBody] QuoteCurrentQueryV1 input, CancellationToken ct) =>
        Reply(() => owner.CurrentAcceptance(id, input.VersionNo, ct));

    [HttpPost("{id:guid}/acceptance-fact-corrections/query")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "acceptance-fact.correct", HideDeniedResource = true)]
    public Task<IActionResult> Assessment(Guid id, [FromBody] QuoteAssessmentQueryV1 input, CancellationToken ct) =>
        Reply(() => owner.Assessment(id, input, ct));

    [HttpPost("{id:guid}/acceptance-fact-corrections/preview")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "acceptance-fact.correct", HideDeniedResource = true)]
    public Task<IActionResult> PreviewCorrection(Guid id, [FromBody] QuoteCorrectionPreviewV1 input, CancellationToken ct) =>
        Reply(() => owner.PreviewCorrection(id, input, ct));

    [HttpPost("{id:guid}/acceptance-fact-corrections")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "acceptance-fact.correct", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Correct(Guid id, [FromBody] QuoteFactCorrectionInputV1 input, CancellationToken ct) =>
        Reply(() => owner.Correct(id, input, Headers(), false, ct));

    [HttpPost("{id:guid}/acceptance-fact-corrections/check")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "command.read", HideDeniedResource = true)]
    public Task<IActionResult> CheckCorrection(Guid id, [FromBody] QuoteFactCorrectionInputV1 input, CancellationToken ct) =>
        Reply(() => owner.CheckCorrection(id, input, Headers(), ct));

    private string[] Values(string name) => Request.Headers[name].Select(v => v ?? "").ToArray();
    private QuoteOfferHeadersV1 Headers() => new(Values("If-Match"), Values("X-Intent-If-Match"),
        Values("X-Acceptance-Fact-If-Match"), Values("Idempotency-Key"));

    private IActionResult Hidden() => StatusCode(404, new { code = 404, message = "RESOURCE_NOT_FOUND" });

    private async Task<IActionResult> Reply<T>(Func<Task<T>> run)
    {
        Response.Headers.CacheControl = "no-store";
        try { return Ok(new { code = 0, data = await run() }); }
        catch (FormalQuoteOwnerV1.OfferRolledBack failed)
        {
            var error = failed.Refusal;
            if (error.Status is 401 or 403 or 404) return Hidden();
            return StatusCode(error.Status, new { code = error.Message, commandKey = failed.CommandKey, noEffectProven = true });
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 401 or 403 or 404) { return Hidden(); }
        catch (OrderPriceCorrectionException e) { return StatusCode(e.Status, new { code = e.Message }); }
    }
}

internal sealed class AcceptanceNoStoreAttribute : Attribute, IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context) => context.HttpContext.Response.Headers.CacheControl = "no-store";
    public void OnResultExecuted(ResultExecutedContext context) { }
}
