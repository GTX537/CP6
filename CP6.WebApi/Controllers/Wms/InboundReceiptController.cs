using CP6.Core.Auth;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

/// <summary>
/// MSBBWM040 — 入庫実績 Web API
/// </summary>
[ApiController]
[Route("api/wms/inbound-receipt")]
[Authorize]
[CP6.WebApi.Controllers.Erp.OrderOwnerResult]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class InboundReceiptController : ControllerBase
{
    private readonly IInboundService _svc;
    public InboundReceiptController(IInboundService svc) => _svc = svc;

    private string? CurrentUser => User?.Identity?.Name;

    private InboundReceiptProtocolV1 Protocol => (_svc as InboundService)?.ReceiptProtocol
        ?? throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);

    [HttpPost("/api/wms/inbound/v1/production-receipts")]
    [Consumes("application/json")]
    [RequestSizeLimit(16384)]
    public async Task<IActionResult> RegisterProduction(CancellationToken ct)
    {
        using var original = new MemoryStream();
        await Request.Body.CopyToAsync(original, ct);
        var draft = await Protocol.RegisterProductionAsync(original.ToArray(), OriginalCommand(), ct);
        Response.Headers.ETag = draft.EntityTag;
        return CreatedAtAction(nameof(ReadProduction), new { id = Guid.Parse(draft.Ref.Id) }, draft);
    }

    [HttpGet("/api/wms/inbound/v1/production-receipts/{id:guid}")]
    public async Task<IActionResult> ReadProduction(Guid id, CancellationToken ct)
    {
        var draft = await Protocol.ReadProductionAsync(id, ct);
        Response.Headers.ETag = draft.EntityTag;
        return Ok(draft);
    }

    [HttpPost("/api/wms/inbound/v1/production-receipts/{id:guid}/prepare")]
    public async Task<IActionResult> PrepareProduction(Guid id, InboundProductionPrepareV1 input, CancellationToken ct)
    {
        var tags = Request.Headers.IfMatch;
        var result = await Protocol.PrepareProductionAsync(id, tags.Count == 1 ? tags[0] : null, OriginalCommand(), input, ct);
        return result.Status is "FENCED" or "UNKNOWN" ? Accepted(result) : Ok(result);
    }

    [HttpGet("/api/wms/inbound/v1/works/{id:guid}")]
    public async Task<IActionResult> ReadOriginalWork(Guid id, CancellationToken ct) =>
        Ok(await Protocol.ReadWorkAsync(id, ct));

    [HttpPost("/api/wms/inbound/v1/receipt-results/query")]
    public async Task<IActionResult> QueryOriginal(InboundReceiptLookupV1 input, CancellationToken ct) =>
        Ok(await Protocol.QueryAsync(input.RequestKey, ct));

    [HttpPost("/api/wms/inbound/v1/purchase-receipts/{id:guid}/prepare")]
    public async Task<IActionResult> PreparePurchase(Guid id, CancellationToken ct)
    {
        var tags = Request.Headers.IfMatch;
        var result = await Protocol.PreparePurchaseAsync(id, OriginalCommand(), tags.Count == 1 ? tags[0] : null, ct);
        var purchase = new { receiptId = id, original = result };
        return result.Status is "FENCED" or "UNKNOWN" ? Accepted(purchase) : Ok(purchase);
    }

    [HttpPost("/api/wms/inbound/v1/purchase-receipts/{id:guid}/post")]
    public async Task<IActionResult> PostPurchase(Guid id, CancellationToken ct)
    {
        var result = await Protocol.PostPurchaseAsync(id, OriginalCommand(), ct);
        var purchase = new { receiptId = id, original = result };
        return result.Status is "FENCED" or "UNKNOWN" ? Accepted(purchase) : Ok(purchase);
    }

    [HttpGet("/api/wms/inbound/v1/purchase-receipts/{id:guid}/results/{permit:guid}")]
    public async Task<IActionResult> QueryPurchase(Guid id, Guid permit, CancellationToken ct) =>
        Ok(new { receiptId = id, original = await Protocol.QueryPurchaseAsync(id, permit, ct) });

    private Guid OriginalCommand()
    {
        var keys = Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !Guid.TryParseExact(keys[0], "D", out var key) || key == Guid.Empty || key.ToString("D") != keys[0])
            throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("IN_REQUEST_KEY_MISMATCH", 400);
        return key;
    }

    [HttpGet]
    [RequirePermission("wms-inbound-receipt", "query")]
    public async Task<IActionResult> Search([FromQuery] InboundReceiptSearchQuery q)
    {
        var list = await _svc.SearchReceiptsAsync(q);
        return Ok(new { code = 0, message = "OK", data = list });
    }

    [HttpGet("{no}")]
    [RequirePermission("wms-inbound-receipt", "query")]
    public async Task<IActionResult> Get(string no)
    {
        var dto = await _svc.GetReceiptAsync(no);
        if (dto == null) return NotFound(new { code = 404, message = "WM-MSG-070" });
        return Ok(new { code = 0, message = "OK", data = dto });
    }

    /// <summary>受入登録（同時に確定 + 在庫反映）</summary>
    [HttpPost]
    [RequirePermission("wms-inbound-receipt", "post")]
    public async Task<IActionResult> Confirm([FromBody] InboundReceiptDto dto)
    {
        try
        {
            var no = await _svc.ConfirmReceiptAsync(dto, CurrentUser);
            return Ok(new { code = 0, message = "WM-MSG-071", data = new { receiptNo = no } });
        }
        catch (InsufficientStockException ex) { return BadRequest(new { code = 400, message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex is not CP6.Core.Services.Erp.OrderPriceCorrectionException)  { return BadRequest(new { code = 400, message = ex.Message }); }
        catch (ArgumentException ex)          { return BadRequest(new { code = 400, message = ex.Message }); }
    }
}
