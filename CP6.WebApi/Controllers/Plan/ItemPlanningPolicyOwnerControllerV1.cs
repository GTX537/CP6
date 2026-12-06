using CP6.Core.Services.Erp;
using CP6.Core.Services.Plan;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Plan;

[ApiController, Authorize]
[Route("api/plan/item-policy/owner-v1")]
public sealed class ItemPlanningPolicyOwnerControllerV1(ItemPlanningPolicyOwnerV1 owner) : ControllerBase
{
    [HttpGet("choices/{productId:guid}")]
    public Task<IActionResult> Choices(Guid productId, [FromQuery] string version, CancellationToken ct) =>
        Reply(() => owner.Choices(productId, version, ct));

    [HttpPost("history")]
    public Task<IActionResult> History([FromBody] ItemPlanningPolicyScopeV1 scope, [FromQuery] Guid? before, CancellationToken ct) =>
        Reply(() => owner.History(scope, before, ct));

    [HttpGet("versions/{id:guid}")]
    public Task<IActionResult> Detail(Guid id, CancellationToken ct) => Reply(() => owner.Detail(id, ct));

    [HttpPost("preview")]
    public Task<IActionResult> Preview([FromBody] ItemPlanningPolicyPointV1 point, CancellationToken ct) =>
        Reply(() => owner.Preview(point, ct));

    [HttpPost("drafts")]
    public Task<IActionResult> Save([FromBody] ItemPlanningPolicySaveV1 request, CancellationToken ct) =>
        Reply(() => owner.Save(request, ct));

    [HttpPost("freezes")]
    public Task<IActionResult> Freeze([FromBody] ItemPlanningPolicyFreezeV1 request, CancellationToken ct) =>
        Reply(() => owner.Freeze(request, ct));

    [HttpPost("runs")]
    public Task<IActionResult> Run([FromBody] ItemPlanningPolicyRunV1 request, CancellationToken ct) =>
        Reply(() => owner.Capture(request, ct));

    [HttpGet("operations/{id:guid}")]
    public Task<IActionResult> Original(Guid id, CancellationToken ct) => Reply(() => owner.Original(id, ct));

    private async Task<IActionResult> Reply<T>(Func<Task<T>> body)
    {
        Response.Headers.CacheControl = "no-store";
        try { return Ok(new { code = 0, message = "OK", data = await body() }); }
        catch (OrderPriceCorrectionException error)
        { return StatusCode(error.Status, new { code = error.Status, message = error.Message }); }
    }
}
