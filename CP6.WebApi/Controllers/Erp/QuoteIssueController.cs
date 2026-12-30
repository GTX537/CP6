using CP6.Core.Auth;
using CP6.Core.Services.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CP6.WebApi.Controllers.Erp;

[ApiController, Authorize, Route("api/main/v1/quotations")]
public sealed class QuoteIssueController(FormalQuoteOwnerV1 owner, IQuoteTemplateSourceV1? templates = null) : ControllerBase
{
    // 模型绑定失败会早于 Reply 短路，仍须禁止缓存。
    private sealed class DocumentNoStoreAttribute : Attribute, IAlwaysRunResultFilter
    {
        public void OnResultExecuting(ResultExecutingContext context) => context.HttpContext.Response.Headers.CacheControl = "no-store";
        public void OnResultExecuted(ResultExecutedContext context) { }
    }

    [DocumentNoStore]
    [HttpPost("{id:guid}/document-templates/query"), RequirePermission(FormalQuoteOwnerV1.Resource, "issue", HideDeniedResource = true)]
    public Task<IActionResult> Templates(Guid id, [FromBody] QuoteTemplateQueryV1 input, CancellationToken ct) =>
        Reply(() => owner.DocumentTemplates(id, input.VersionNo, Tag(), templates, ct));

    [DocumentNoStore]
    [HttpPost("{id:guid}/versions/{versionNo:long}/issue-preview"), RequirePermission(FormalQuoteOwnerV1.Resource, "issue", HideDeniedResource = true)]
    public Task<IActionResult> IssuePreview(Guid id, long versionNo, [FromBody] QuotePreviewInputV1 input, CancellationToken ct) =>
        Reply(() => owner.PreviewDocument(id, versionNo, input, Headers(), templates, false, ct));

    [DocumentNoStore]
    [HttpPost("{id:guid}/versions/{versionNo:long}/issue-preview/check"), RequirePermission(FormalQuoteOwnerV1.Resource, "issue", HideDeniedResource = true)]
    public Task<IActionResult> CheckPreview(Guid id, long versionNo, [FromBody] QuotePreviewInputV1 input, CancellationToken ct) =>
        Reply(() => owner.PreviewDocument(id, versionNo, input, Headers(), templates, true, ct));

    private string Tag()
    {
        var tags = Request.Headers.IfMatch;
        if (tags.Count != 1 || tags[0] is not { } value || value.Contains(',') || !value.Trim(' ', '\t').StartsWith("\"QTN1:", StringComparison.Ordinal))
            throw new OrderPriceCorrectionException("QUOTE_COMMAND_INVALID", 400);
        return value.Trim(' ', '\t');
    }

    private async Task<IActionResult> Reply<T>(Func<Task<T>> work, bool write = false, bool issue = false)
    {
        Response.Headers.CacheControl = "no-store";
        try { return Ok(new { code = 0, data = await work() }); }
        catch (FormalQuoteOwnerV1.OfferRolledBack rollback) when (write)
        {
            var error = rollback.Refusal;
            var commandKey = rollback.CommandKey;
            if (issue && error.Status is 401 or 403 or 404)
                return StatusCode(404, new { code = 404, message = "RESOURCE_NOT_FOUND" });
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

    [DocumentNoStore]
    [HttpGet("commands/{key:guid}")]
    public Task<IActionResult> Recover(Guid key, CancellationToken ct) => Reply(() => owner.RecoverCommand(key, ct));

    [DocumentNoStore]
    [HttpPost("{id:guid}/versions/{versionNo:long}/issues"), RequirePermission(FormalQuoteOwnerV1.Resource, "issue", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Issue(Guid id, long versionNo, [FromBody] QuoteIssueInputV1 input, CancellationToken ct) =>
        Reply(() => owner.Issue(id, versionNo, input, Headers(), templates, false, ct), write: true, issue: true);

    [DocumentNoStore]
    [HttpPost("{id:guid}/versions/{versionNo:long}/issues/check"), RequirePermission(FormalQuoteOwnerV1.Resource, "command.read", HideDeniedResource = true)]
    public Task<IActionResult> CheckIssue(Guid id, long versionNo, [FromBody] QuoteIssueInputV1 input, CancellationToken ct) =>
        Reply(() => owner.CheckIssue(id, versionNo, input, Headers(), templates, ct));

    [DocumentNoStore]
    [HttpPost("{id:guid}/history/query"), RequirePermission(FormalQuoteOwnerV1.Resource, "audit.read", HideDeniedResource = true)]
    public Task<IActionResult> History(Guid id, [FromBody] QuoteTemplateQueryV1 input, CancellationToken ct) =>
        Request.Query["includeControl"] == "true" ? Reply(() => owner.ControlHistory(id, input.VersionNo, ct)) :
        Request.Query["includeDecisions"] == "true"
            ? Reply(() => owner.CustomerHistory(id, input.VersionNo, ct))
            : Reply(() => owner.IssueHistory(id, input.VersionNo, ct));

    [DocumentNoStore]
    [HttpGet("{id:guid}/versions/{versionNo:long}/document"), RequirePermission(FormalQuoteOwnerV1.Resource, "document.read", HideDeniedResource = true)]
    public Task<IActionResult> VersionDocument(Guid id, long versionNo, CancellationToken ct) =>
        Reply(() => owner.VersionDocument(id, versionNo, ct));

    [DocumentNoStore]
    [HttpGet("{id:guid}/documents/{documentId:guid}"), RequirePermission(FormalQuoteOwnerV1.Resource, "document.read", HideDeniedResource = true)]
    public Task<IActionResult> Document(Guid id, Guid documentId, CancellationToken ct) =>
        Reply(() => owner.Document(id, documentId, ct));

    [DocumentNoStore]
    [HttpPost("{id:guid}/documents/{documentId:guid}/download"), RequirePermission(FormalQuoteOwnerV1.Resource, "document.read", HideDeniedResource = true)]
    public async Task<IActionResult> Download(Guid id, Guid documentId, [FromBody] QuoteDownloadRequestV1 input, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try { return File(await owner.Download(id, documentId, input, ct), "application/pdf", $"报价单-{documentId:D}.pdf"); }
        catch (OrderPriceCorrectionException error) when (error.Status is 401 or 403 or 404)
        { return StatusCode(404, new { code = 404, message = "RESOURCE_NOT_FOUND" }); }
        catch (OrderPriceCorrectionException error) { return StatusCode(error.Status, new { code = error.Message }); }
    }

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
