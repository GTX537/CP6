using CP6.Core.Services.Erp;
using CP6.Entity.DTOs.Wms;
using CP6.Core.Auth;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

/// <summary>MSBBWM140 — キッティング・組立 Web API</summary>
[ApiController]
[Route("api/wms/kit")]
[Authorize]
[CP6.WebApi.Controllers.Erp.OrderOwnerResult]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class KittingController : ControllerBase
{
    private readonly IKittingService _svc;
    public KittingController(IKittingService svc) => _svc = svc;

    private string? CurrentUser => User?.Identity?.Name;

    [HttpGet("v1/plans")]
    [RequirePermission("wms-kitting", "query", HideDeniedResource = true)]
    public Task<KitSummaryV1[]> Plans([FromServices] KitPlanningOwnerV1 plans, [FromQuery] string? sku,
        CancellationToken ct, [FromQuery] int page = 1) => plans.ListAsync(sku, page, ct);

    [HttpGet("v1/options")]
    [RequirePermission("wms-kitting", "query", HideDeniedResource = true)]
    public Task<KitOptionsV1> Options([FromServices] KitPlanningOwnerV1 plans, CancellationToken ct,
        [FromQuery] int page = 1) => plans.OptionsAsync(page, ct);

    [HttpGet("v1/plans/{id:guid}")]
    [RequirePermission("wms-kitting", "query", HideDeniedResource = true)]
    public Task<KitRecordV1> Plan([FromServices] KitPlanningOwnerV1 plans, Guid id, [FromQuery] string? version,
        CancellationToken ct) => plans.ReadAsync(id, version, ct);

    [HttpGet("v1/operations/{id:guid}")]
    [RequirePermission("wms-kitting", "query", HideDeniedResource = true)]
    public Task<KitOriginalV1> Original([FromServices] KitPlanningOwnerV1 plans, Guid id, CancellationToken ct)
        => plans.OriginalAsync(id, ct);

    [HttpPost("v1/ranges")]
    [RequirePermission("wms-kitting", "query", HideDeniedResource = true)]
    public Task<KitStockV1> Ranges([FromServices] KitPlanningOwnerV1 plans, [FromBody] KitSelectionV1 input,
        CancellationToken ct) => plans.SelectAsync(input, ct);

    [HttpPost("v1/preview")]
    [RequirePermission("wms-kitting", "query", HideDeniedResource = true)]
    public Task<KitCompositionPlanV1> Preview([FromServices] KitPlanningOwnerV1 plans, [FromBody] KitCommandV1 input,
        CancellationToken ct) => plans.PreviewAsync(input, ct);

    // 同键已提交时只需当前披露权。新效果由 Owner 在同一事务内按具体动作重新授权。
    [HttpPost("v1/commands")]
    [RequirePermission("wms-kitting", "query", HideDeniedResource = true)]
    public Task<KitOriginalV1> Command([FromServices] KitPlanningOwnerV1 plans, [FromBody] KitCommandV1 input,
        CancellationToken ct) => plans.CommandAsync(input, ct);

    [HttpGet("owner-v1/masters")]
    [RequirePermission("wms-kitting", "query")]
    public async Task<IActionResult> SearchMastersOwner([FromQuery] KitQueryV1 query)
        => Ok(new { code = 0, data = await _svc.SearchMastersOwnerAsync(query) });
    [HttpGet("owner-v1/masters/{sku}")]
    [RequirePermission("wms-kitting", "query")]
    public async Task<IActionResult> GetMasterOwner(string sku)
    {
        var result = await _svc.GetMasterOwnerAsync(sku);
        return result == null ? NotFound(new { code = "OBJECT_NOT_FOUND" }) : Ok(new { code = 0, data = result });
    }
    [HttpGet("owner-v1/orders")]
    [RequirePermission("wms-kitting", "query")]
    public async Task<IActionResult> SearchOrdersOwner([FromQuery] KitQueryV1 query)
        => Ok(new { code = 0, data = await _svc.SearchOrdersOwnerAsync(query) });
    [HttpGet("owner-v1/orders/{no}")]
    [RequirePermission("wms-kitting", "query")]
    public async Task<IActionResult> GetOrderOwner(string no)
    {
        var result = await _svc.GetOrderOwnerAsync(no);
        return result == null ? NotFound(new { code = "OBJECT_NOT_FOUND" }) : Ok(new { code = 0, data = result });
    }

    // ─── マスタ ───
    [HttpGet("masters")]
    [RequirePermission("wms-kitting", "query")]
    public async Task<IActionResult> SearchMasters([FromQuery] string? keyword)
        => Ok(new { code = 0, message = "OK", data = await _svc.SearchMastersAsync(keyword) });

    [HttpGet("masters/{kitSku}")]
    [RequirePermission("wms-kitting", "query")]
    public async Task<IActionResult> GetMaster(string kitSku)
    {
        var dto = await _svc.GetMasterAsync(kitSku);
        if (dto == null) return NotFound(new { code = 404, message = "WM-MSG-070" });
        return Ok(new { code = 0, message = "OK", data = dto });
    }

    [HttpPost("masters")]
    [RequirePermission("wms-kitting", "add")]
    public async Task<IActionResult> CreateMaster([FromBody] KitMasterDto dto)
    {
        try { await _svc.CreateMasterAsync(dto, CurrentUser); return Ok(new { code = 0, message = "WM-MSG-071" }); }
        catch (InvalidOperationException ex) when (ex is not OrderPriceCorrectionException) { return BadRequest(new { code = 400, message = ex.Message }); }
    }

    [HttpPut("masters/{kitSku}")]
    [RequirePermission("wms-kitting", "edit")]
    public async Task<IActionResult> UpdateMaster(string kitSku, [FromBody] KitMasterDto dto)
    {
        try { await _svc.UpdateMasterAsync(kitSku, dto, CurrentUser); return Ok(new { code = 0, message = "WM-MSG-071" }); }
        catch (InvalidOperationException ex) when (ex is not OrderPriceCorrectionException) { return BadRequest(new { code = 400, message = ex.Message }); }
    }

    [HttpDelete("masters/{kitSku}")]
    [RequirePermission("wms-kitting", "del")]
    public async Task<IActionResult> DeleteMaster(string kitSku)
    {
        try { await _svc.DeleteMasterAsync(kitSku, CurrentUser); return Ok(new { code = 0, message = "WM-MSG-071" }); }
        catch (InvalidOperationException ex) when (ex is not OrderPriceCorrectionException) { return BadRequest(new { code = 400, message = ex.Message }); }
    }

    // ─── 指示 ───
    [HttpGet("orders")]
    [RequirePermission("wms-kitting", "query")]
    public async Task<IActionResult> SearchOrders([FromQuery] KitOrderSearchQuery q)
        => Ok(new { code = 0, message = "OK", data = await _svc.SearchOrdersAsync(q) });

    [HttpGet("orders/{no}")]
    [RequirePermission("wms-kitting", "query")]
    public async Task<IActionResult> GetOrder(string no)
    {
        var o = await _svc.GetOrderAsync(no);
        if (o == null) return NotFound(new { code = 404, message = "WM-MSG-070" });
        return Ok(new { code = 0, message = "OK", data = o });
    }

    [HttpPost("orders")]
    [RequirePermission("wms-kitting", "add")]
    public async Task<IActionResult> CreateOrder([FromBody] KitOrderDto dto)
    {
        try
        {
            var no = await _svc.CreateOrderAsync(dto, CurrentUser);
            return Ok(new { code = 0, message = "WM-MSG-071", data = new { kitOrderNo = no } });
        }
        catch (InvalidOperationException ex) when (ex is not OrderPriceCorrectionException) { return BadRequest(new { code = 400, message = ex.Message }); }
    }

    [HttpPost("orders/{no}/execute")]
    [RequirePermission("wms-kitting", "execute")]
    public async Task<IActionResult> Execute(string no)
    {
        try { await _svc.ExecuteAsync(no, CurrentUser); return Ok(new { code = 0, message = "WM-MSG-071" }); }
        catch (InsufficientStockException ex) { return BadRequest(new { code = 400, message = ex.Message }); }
        catch (InvalidOperationException ex) when (ex is not OrderPriceCorrectionException) { return BadRequest(new { code = 400, message = ex.Message }); }
    }

    [HttpPost("orders/{no}/cancel")]
    [RequirePermission("wms-kitting", "cancel")]
    public async Task<IActionResult> Cancel(string no)
    {
        try { await _svc.CancelAsync(no, CurrentUser); return Ok(new { code = 0, message = "WM-MSG-071" }); }
        catch (InvalidOperationException ex) when (ex is not OrderPriceCorrectionException) { return BadRequest(new { code = 400, message = ex.Message }); }
    }
}
