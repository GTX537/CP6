using CP6.Core.Auth;
using CP6.Core.Services;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Erp;

/// <summary>历史汇率资料，已登记币种由专业版本流程维护。</summary>
[ApiController, Authorize]
[Route("api/erp/fx-rate")]
public class FxRateController(IFxRateService service, FxPublicationOwnerV1 owner) : ControllerBase
{
    private async Task<IActionResult> Legacy(string action, Guid? id, string? currency, FxRate? input,
        Func<Task<object>> body, CancellationToken ct)
    {
        try
        {
            return Ok(await owner.Legacy(action, id, currency, input, body,
                token => IamAdministrationHttpV1.CurrentActor(HttpContext, token), ct));
        }
        catch (OrderPriceCorrectionException error)
        {
            Response.Headers.CacheControl = "no-store";
            return StatusCode(error.Status, new { code = error.Status, message = error.Message });
        }
        catch (InvalidOperationException error) when (action is "add" or "edit" or "del")
        {
            return BadRequest(new { code = 400, message = error.Message });
        }
    }

    [HttpGet]
    public Task<IActionResult> List([FromQuery] string? currencyCd, CancellationToken ct) =>
        Legacy("read", null, currencyCd, null, async () =>
            new { code = 0, message = "OK", data = await service.ListAsync(currencyCd, ct) }, ct);

    [HttpGet("resolve")]
    public Task<IActionResult> Resolve([FromQuery] string currencyCd, [FromQuery] DateTime? asOf, CancellationToken ct) =>
        Legacy("resolve", null, currencyCd, null, async () => new
        {
            code = 0, message = "OK", data = await service.ResolveRateAsync(currencyCd ?? "", asOf ?? DateTime.Today, ct)
        }, ct);

    [HttpPost, RequirePermission("erp-fx-rate", "add")]
    public Task<IActionResult> Create([FromBody] FxRate rate, CancellationToken ct) =>
        Legacy("add", null, rate.CurrencyCd, rate, async () => new
        {
            code = 0, message = "PA-MSG-FX-CREATED", data = await service.CreateAsync(rate, User.Identity?.Name, ct)
        }, ct);

    [HttpPut("{id:guid}"), RequirePermission("erp-fx-rate", "edit")]
    public Task<IActionResult> Update(Guid id, [FromBody] FxRate rate, CancellationToken ct) =>
        Legacy("edit", id, rate.CurrencyCd, rate, async () =>
        {
            await service.UpdateAsync(id, rate, User.Identity?.Name, ct);
            return new { code = 0, message = "PA-MSG-FX-UPDATED" };
        }, ct);

    [HttpDelete("{id:guid}"), RequirePermission("erp-fx-rate", "del")]
    public Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        Legacy("del", id, null, null, async () =>
        {
            await service.DeleteAsync(id, User.Identity?.Name, ct);
            return new { code = 0, message = "PA-MSG-FX-DELETED" };
        }, ct);
}
