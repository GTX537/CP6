using CP6.Core.Auth;
using CP6.Core.Services.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Erp;

[ApiController, Authorize, Route("api/main/v1/quotations")]
public sealed class QuoteIssueController(FormalQuoteOwnerV1 owner) : ControllerBase
{
    private string Tag()
    {
        var tags = Request.Headers.IfMatch;
        if (tags.Count != 1 || tags[0] is not { } value || value.Contains(',') || !value.Trim(' ', '\t').StartsWith("\"QTN1:", StringComparison.Ordinal))
            throw new OrderPriceCorrectionException("QUOTE_COMMAND_INVALID", 400);
        return value.Trim(' ', '\t');
    }

    private async Task<IActionResult> Reply<T>(Func<Task<T>> work, bool write = false)
    {
        Response.Headers.CacheControl = "no-store";
        try { return Ok(new { code = 0, data = await work() }); }
        catch (FormalQuoteOwnerV1.OfferRolledBack rollback) when (write)
        {
            var error = rollback.Refusal;
            var commandKey = rollback.CommandKey;
            if (error.Status is 401 or 403 or 404)
                return StatusCode(404, new { code = 404, message = "RESOURCE_NOT_FOUND", commandKey, noEffectProven = true });
            return StatusCode(error.Status, new { code = error.Message, commandKey, noEffectProven = true });
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 401 or 403 or 404)
        { return StatusCode(404, new { code = 404, message = "RESOURCE_NOT_FOUND" }); }
        catch (OrderPriceCorrectionException error) { return StatusCode(error.Status, new { code = error.Message }); }
    }

    [HttpPost("{id:guid}/lookups"), RequirePermission(FormalQuoteOwnerV1.Resource, "edit", HideDeniedResource = true)]
    public Task<IActionResult> Lookups(Guid id, [FromBody] QuoteOfferLookupV1 input, CancellationToken ct) =>
        Reply(() => owner.LookupOfferAsync(id, Tag(), input, ct));

    [HttpPost("copies/preview"), RequirePermission(FormalQuoteOwnerV1.Resource, "add", HideDeniedResource = true)]
    public Task<IActionResult> Preview([FromBody] QuoteOfferRequestV1 input, CancellationToken ct) =>
        Reply(() => owner.PreviewOfferAsync(Tag(), input, ct));

    [HttpPost("copies"), RequirePermission(FormalQuoteOwnerV1.Resource, "add", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Copy([FromBody] QuoteOfferRequestV1 input, CancellationToken ct) =>
        Submit(input, "COPY", input.QuoteId, ct);

    [HttpPut("{id:guid}/draft"), RequirePermission(FormalQuoteOwnerV1.Resource, "edit", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Save(Guid id, [FromBody] QuoteOfferRequestV1 input, CancellationToken ct) =>
        Submit(input, "SAVE", id, ct);

    [HttpPost("{id:guid}/versions"), RequirePermission(FormalQuoteOwnerV1.Resource, "confirm", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Seal(Guid id, [FromBody] QuoteOfferRequestV1 input, CancellationToken ct) =>
        Submit(input, "SEAL", id, ct);

    [HttpGet("commands/{key:guid}")]
    public Task<IActionResult> Recover(Guid key, CancellationToken ct) => Reply(() => owner.RecoverOfferAsync(key, ct));

    private string[] Values(string name) => Request.Headers[name].Select(v => v ?? "").ToArray();
    private QuoteOfferHeadersV1 Headers() => new(Values("If-Match"), Values("X-Intent-If-Match"),
        Values("X-Acceptance-Fact-If-Match"), Values("Idempotency-Key"));

    [HttpPost("commands/{key:guid}/check"), RequirePermission(FormalQuoteOwnerV1.Resource, "edit", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Check(Guid key, [FromBody] QuoteOfferRequestV1 input, CancellationToken ct) =>
        Reply(() => owner.CheckOffer(key, Tag(), input, Headers() with { Keys = [key.ToString("D")] }, ct));

    private Task<IActionResult> Submit(QuoteOfferRequestV1 request, string action, Guid root, CancellationToken ct) =>
        Reply(() =>
        {
            var headers = Headers();
            if (request.Action != action || request.QuoteId != root || headers.Keys.Length != 1 ||
                !Guid.TryParseExact(headers.Keys[0], "D", out var key))
                throw new OrderPriceCorrectionException("QUOTE_COMMAND_INVALID", 400);
            return owner.WriteOffer(key, Tag(), request, headers, false, ct);
        }, write: true);
}
