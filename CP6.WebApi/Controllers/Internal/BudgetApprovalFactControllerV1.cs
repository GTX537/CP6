using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.WebApi.Controllers.Internal;

[ApiController, AllowAnonymous, ApiExplorerSettings(IgnoreApi = true)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class BudgetApprovalFactControllerV1 : ControllerBase
{
    [HttpPost(BudgetDecisionRoute), RequestSizeLimit(GlSourceWireV1.OriginalLimit)]
    public Task<IActionResult> Receive() => Run(async (receiver, ct) =>
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await Request.Body.ReadAsync(buffer, ct)) != 0)
        {
            if (bytes.Length + count > GlSourceWireV1.OriginalLimit)
                throw new ScopeAuthorizationExceptionV1("DECISION_SHAPE_INVALID", 422);
            await bytes.WriteAsync(buffer.AsMemory(0, count), ct);
        }
        var result = await receiver.ReceiveAsync(bytes.ToArray(), ct);
        return Json(result.Status, result.Body);
    });

    [HttpGet(BudgetDecisionRoute + "/{eventId:guid}")]
    public Task<IActionResult> Read(Guid eventId) => Run(async (receiver, ct) =>
    {
        var result = await receiver.ReadAsync(eventId, ct);
        return Json(result.Status, result.Body);
    });

    [HttpGet(BudgetApplicationRoute + "{stream:guid}/result")]
    public Task<IActionResult> Application(Guid stream) => Run(async (receiver, ct) =>
        Json(200, await receiver.ApplicationAsync(stream, ct)));

    [HttpGet(BudgetApplicationRoute + "{stream:guid}/receipts")]
    public Task<IActionResult> Chain(Guid stream, [FromQuery] string afterRevision = "0", [FromQuery] int limit = 20,
        [FromQuery] string? cursor = null) => Run(async (receiver, ct) =>
        Json(200, await receiver.ChainAsync(stream, afterRevision, limit, cursor, ct)), true);

    private async Task<IActionResult> Run(Func<BudgetApprovalFactReceiverV1, CancellationToken, Task<IActionResult>> action, bool chain = false)
    {
        Response.Headers.CacheControl = "no-store";
        var ct = HttpContext.RequestAborted;
        try
        {
            await ApprovalFactReceiverServiceAuthorityV2.BindTenant(HttpContext, ct);
            if (Request.Query.Any(x => !chain || x.Key is not ("afterRevision" or "limit" or "cursor") || x.Value.Count != 1))
                throw new ScopeAuthorizationExceptionV1("DECISION_SHAPE_INVALID", 422);
            return await action(HttpContext.RequestServices.GetRequiredService<BudgetApprovalFactReceiverV1>(), ct);
        }
        catch (ScopeAuthorizationExceptionV1 error) { return StatusCode(error.Status, new { code = error.Message }); }
        catch (CP6.Core.Services.Erp.OrderPriceCorrectionException error) { return StatusCode(error.Status, new { code = error.Message }); }
        catch (Exception error) when (error is System.Data.Common.DbException or CurrentPermissionUnavailableException or TimeoutException)
        { return StatusCode(503, new { code = "BUDGET_APPROVAL_EVIDENCE_UNAVAILABLE" }); }
    }

    private ContentResult Json(int status, object body) => new()
    {
        StatusCode = status,
        ContentType = "application/json",
        Content = System.Text.Encoding.UTF8.GetString(BudgetApprovalFactReceiverV1.ResponseBytes(body)),
    };
}
