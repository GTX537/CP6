using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Pur;

public partial class GoodsReceiptController
{
    [HttpGet("/api/pur/gr/v1/scope")]
    public Task<IActionResult> ProviderScope([FromServices] GoodsReceiptProviderV1 owner, CancellationToken ct) =>
        Provider(async () => Ok(await owner.ScopeAsync(ct)));

    [HttpPost("/api/pur/gr/v1/arrivals")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> RegisterArrival([FromServices] GoodsReceiptProviderV1 owner, GoodsReceiptArrivalInputV1 input,
        CancellationToken ct) => Provider(async () => Ok(await owner.RegisterArrivalAsync(ProviderKey(), input, ct)));

    [HttpGet("/api/pur/gr/v1/arrivals/{id:guid}")]
    public Task<IActionResult> ReadArrival(Guid id, [FromServices] GoodsReceiptProviderV1 owner, CancellationToken ct) =>
        Provider(async () => Ok(await owner.ReadArrivalAsync(id, ct)));

    [HttpPost("/api/pur/gr/v1/receipts")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> RegisterReceipt([FromServices] GoodsReceiptProviderV1 owner, GoodsReceiptRegistrationV1 input,
        CancellationToken ct) => Provider(async () => Ok(await owner.RegisterReceiptAsync(ProviderKey(), input, ct)));

    [HttpGet("/api/pur/gr/v1/receipts/{id:guid}")]
    public Task<IActionResult> ReadReceipt(Guid id, [FromServices] GoodsReceiptProviderV1 owner, CancellationToken ct) =>
        Provider(async () =>
        {
            var result = await owner.ReadReceiptAsync(id, ct);
            Response.Headers.ETag = GoodsReceiptProviderV1.CurrentScopeTag(result);
            return Ok(result);
        });

    [HttpPost("/api/pur/gr/v1/receipts/{id:guid}/grant")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> IssueGrant(Guid id, [FromServices] GoodsReceiptProviderV1 owner, GoodsReceiptGrantInputV1 input,
        CancellationToken ct) => Provider(async () => Ok(await owner.IssueGrantAsync(ProviderKey(), id, input, ct)));

    [HttpPost("/api/pur/gr/v1/receipts/{id:guid}/void")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> ApplyVoid(Guid id, [FromServices] GoodsReceiptProviderV1 owner, GoodsReceiptVoidInputV1 input,
        CancellationToken ct) => Provider(async () =>
        {
            var tags = Request.Headers.IfMatch;
            return Ok(await owner.ApplyVoidAsync(ProviderKey(), id, tags.Count == 1 ? tags[0] : null, input, ct));
        });

    [HttpGet("/api/pur/gr/v1/commands/{id:guid}")]
    public Task<IActionResult> QueryProviderCommand(Guid id, [FromServices] GoodsReceiptProviderV1 owner, CancellationToken ct) =>
        Provider(async () => Ok(await owner.QueryAsync(id, ct)));

    private Guid ProviderKey()
    {
        var keys = Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !Guid.TryParseExact(keys[0], "D", out var key) || key == Guid.Empty || key.ToString("D") != keys[0])
            throw new OrderPriceCorrectionException("GR_REQUEST_KEY_REQUIRED", 400);
        return key;
    }

    private async Task<IActionResult> Provider(Func<Task<IActionResult>> action)
    {
        Response.Headers.CacheControl = "no-store";
        try { return await action(); }
        catch (OrderPriceCorrectionException e)
        {
            return StatusCode(e.Status, new { code = e.Status, message = e.Status is 403 or 404 ? "GR_ORIGINAL_NOT_FOUND" : e.Message });
        }
        catch (CurrentPermissionUnavailableException)
        {
            return StatusCode(503, new { code = 503, message = "AUTHORITY_FENCE_UNAVAILABLE" });
        }
        catch (ScopeAuthorizationExceptionV1 e)
        {
            return StatusCode(e.Status, new { code = e.Status, message = e.Message });
        }
    }
}
