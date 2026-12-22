using System.Data.Common;
using CP6.Core.Auth;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Pur;
using CP6.WebApi.Filters;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CP6.WebApi.Controllers.Pur;

/// <summary>采购订单 REST —— 采购章02。/api/pur/po。建单带出 + 派生状态机 + 送审/取消。</summary>
[ApiController]
[Route("api/pur/po")]
[Authorize]
public partial class PurchaseOrderController : ControllerBase
{
    private readonly IPurchaseOrderService _svc;
    public PurchaseOrderController(IPurchaseOrderService svc) => _svc = svc;

    private string? CurrentUser => User?.Identity?.Name;

    [HttpGet("v1/orders/{id}/fulfilment")]
    public Task<IActionResult> Fulfilment(string id, CancellationToken ct) => Respond(async () =>
        new JsonResult(await _svc.ReadFulfilmentAsync(RfqCommercialWire.Id(id),ct)),ct);

    [HttpPost("v1/orders/{id}/fulfilment"), RequestSizeLimit(2097152)]
    public Task<IActionResult> ApplyFulfilment(string id, CancellationToken ct) => Respond(async () =>
    {
        var values = Request.Headers["Idempotency-Key"];
        if (values.Count!=1) throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("PO_COMMAND_KEY_REQUIRED",400);
        using var stream = new MemoryStream();
        await Request.Body.CopyToAsync(stream,ct);
        var reply = await _svc.ApplyFulfilmentAsync(RfqCommercialWire.Id(id),RfqCommercialWire.Id(values[0]!),
            stream.ToArray(),ct);
        return Body(new(reply.Status,reply.Body));
    },ct);
    private IActionResult Ok2(object? data = null) => Ok(new { code = 0, message = "OK", data });
    private IActionResult Err(InvalidOperationException e) => BadRequest(new { code = 400, message = e.Message });

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? supplierId, [FromQuery] PoStatus? status)
        => Ok2(await _svc.ListAsync(supplierId, status));

    [HttpGet("{poNo}")]
    public async Task<IActionResult> Get(string poNo)
    {
        var po = await _svc.GetAsync(poNo);
        return po == null ? Err(new InvalidOperationException("E-PUR-027")) : Ok2(po);
    }

    [HttpPost]
    [RequirePermission("pur-po", "add")]
    [CurrentWriteAuthority]
    public async Task<IActionResult> Create([FromBody] PoCreateDto dto)
    {
        try { return Ok2(await _svc.CreateAsync(dto, CurrentUser)); }
        catch (InvalidOperationException e) { return Err(e); }
    }

    /// <summary>送审（草稿 → 审批 → 确认）。</summary>
    [HttpPost("{poNo}/submit")]
    [RequirePermission("pur-po", "submit")]
    public async Task<IActionResult> Submit(string poNo)
    {
        try
        {
            var authority = HttpContext.RequestServices.GetRequiredService<IamAdministrationV1>();
            if (!authority.IsPostgreSql) return Ok2(await _svc.SubmitForApprovalAsync(poNo, CurrentUser));
            return Ok2(await IamAdministrationHttpV1.ExecuteWriteAsync(HttpContext, authority, "pur-po:submit",
                (current, ct) => _svc.SubmitForApprovalAsync(poNo, current.UserName, current.UserId, ct)));
        }
        catch (IamAdministrationExceptionV1 e) { return StatusCode(e.Status, new { code = e.Status, message = e.Message }); }
        catch (Exception e) when (e is DbException or DbUpdateException or CurrentPermissionUnavailableException)
        {
            return StatusCode(503, new { code = 503, message = "AUTHORITY_FENCE_UNAVAILABLE" });
        }
        catch (InvalidOperationException e) { return Err(e); }
    }

    /// <summary>取消（仅草稿/确认且未收货可取消）。</summary>
    [HttpPost("{poNo}/cancel")]
    [RequirePermission("pur-po", "cancel")]
    [CurrentWriteAuthority]
    public async Task<IActionResult> Cancel(string poNo)
    {
        try { await _svc.CancelAsync(poNo, CurrentUser); return Ok2(); }
        catch (InvalidOperationException e) { return Err(e); }
    }
}
