using CP6.Core.Auth;
using CP6.Core.Services.Plan;
using CP6.Entity.DomainModels.Plan;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Plan;

/// <summary>计划主数据 REST —— spec §3.2。/api/plan/item-policy。品目计划策略维护。</summary>
[ApiController]
[Route("api/plan/item-policy")]
[Authorize]
public class ItemPlanningPolicyController : ControllerBase
{
    private readonly IItemPlanningPolicyService _svc;
    public ItemPlanningPolicyController(IItemPlanningPolicyService svc) => _svc = svc;

    private IActionResult Ok2(object? data = null) => Ok(new { code = 0, message = "OK", data });
    private IActionResult Retired() => StatusCode(410, new { code = 410, message = "PLAN_POLICY_WRITER_RETIRED" });

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? keyword)
        => Ok2(await _svc.ListAsync(keyword));

    [HttpGet("{itemCd}")]
    public async Task<IActionResult> Get(string itemCd)
    {
        var policy = await _svc.GetPolicyAsync(itemCd);
        return policy.IsDefault ? NotFound(new { code = 404, message = "PLAN_POLICY_NOT_FOUND" }) : Ok2(policy);
    }

    [HttpPost]
    [RequirePermission("plan-item-policy", "add")]
    public Task<IActionResult> Upsert([FromBody] Plan_ItemPlanningPolicy dto) => Task.FromResult(Retired());

    [HttpDelete("{itemCd}")]
    [RequirePermission("plan-item-policy", "delete")]
    public Task<IActionResult> Delete(string itemCd) => Task.FromResult(Retired());
}
