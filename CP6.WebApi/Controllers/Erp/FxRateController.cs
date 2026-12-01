using CP6.Core.Auth;
using CP6.Core.Services;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Erp;

/// <summary>历史汇率资料，已登记币种由专业版本流程维护。</summary>
[ApiController, Authorize, OrderOwnerResult]
[Route("api/erp/fx-rate")]
public class FxRateController(IFxRateService service, FxPublicationOwnerV1 owner) : ControllerBase
{
    private Task<Guid> Actor(CancellationToken ct) => IamAdministrationHttpV1.CurrentActor(HttpContext, ct);

    [HttpGet]
    public Task<object> List(string? currencyCd, CancellationToken ct) =>
        owner.Legacy("read", null, currencyCd, null, async () =>
            new { code = 0, message = "OK", data = await service.ListAsync(currencyCd, ct) }, Actor, ct);

    [HttpGet("resolve")]
    public Task<object> Resolve(string currencyCd, DateTime? asOf, CancellationToken ct) =>
        owner.Legacy("resolve", null, currencyCd, null, async () =>
        {
            if (string.IsNullOrWhiteSpace(currencyCd)) throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("INVALID_CURRENCY", 422);
            decimal? rate = null;
            var day = (asOf ?? DateTime.Today).Date;
            var candidates = (await service.ListAsync(currencyCd, ct)).Where(row => row.RateDate.Date <= day).ToArray();
            if (candidates.Length > 0)
            {
                var valueDay = candidates.Max(row => row.RateDate.Date);
                var dated = candidates.Where(row => row.RateDate.Date == valueDay).ToArray();
                if (dated.Length != 1) throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("AMBIGUOUS_RATE", 409);
                rate = dated.Single().Rate;
            }
            return new { code = 0, message = "OK", data = rate, legacy = true, isExecutionPermit = false };
        }, Actor, ct);

    [HttpPost, RequirePermission("erp-fx-rate", "add")]
    public Task<object> Create(FxRate rate, CancellationToken ct) =>
        owner.Legacy("add", null, rate.CurrencyCd, rate, async () =>
        {
            var input = new FxRate { Id = rate.Id, CurrencyCd = rate.CurrencyCd, RateDate = rate.RateDate, Rate = rate.Rate, Remarks = rate.Remarks };
            return new { code = 0, message = "PA-MSG-FX-CREATED", data = await service.CreateAsync(input, User.Identity?.Name, ct) };
        }, Actor, ct);

    [HttpPut("{id:guid}"), RequirePermission("erp-fx-rate", "edit")]
    public Task<object> Update(Guid id, FxRate rate, CancellationToken ct) =>
        owner.Legacy("edit", id, rate.CurrencyCd, rate, async () =>
        {
            await service.UpdateAsync(id, rate, User.Identity?.Name, ct);
            return new { code = 0, message = "PA-MSG-FX-UPDATED" };
        }, Actor, ct);

    [HttpDelete("{id:guid}"), RequirePermission("erp-fx-rate", "del")]
    public Task<object> Delete(Guid id, CancellationToken ct) =>
        owner.Legacy("del", id, null, null, async () =>
        {
            await service.DeleteAsync(id, User.Identity?.Name, ct);
            return new { code = 0, message = "PA-MSG-FX-DELETED" };
        }, Actor, ct);
}
