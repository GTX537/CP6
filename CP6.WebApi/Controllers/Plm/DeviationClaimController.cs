using CP6.Core.Auth;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Plm;

[ApiController, Authorize, Route("api/deviation-claims/owner-v1"), OrderOwnerResult, RequirementSetReviewAvailability]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DeviationClaimController(DeviationClaimService owner) : ControllerBase
{
    [HttpGet("original")]
    public async Task<IActionResult> Original([FromQuery] string executionRequestKey, CancellationToken ct)
    {
        var result = await owner.ReadAsync(executionRequestKey, ct);
        return result == null ? NotFound(new { state = "NOT_OBSERVED", provesNoEffect = false })
            : Ok(new { code = 0, data = result });
    }

    [HttpPost("preview"), RequirePermission("plm-engineering-deviation","query"), RequestSizeLimit(2048)]
    public async Task<IActionResult> Preview([FromBody] ExecutionIntentIdentity intent, CancellationToken ct) =>
        Ok(new { code = 0, data = await owner.PreviewAsync(intent, ct) });

    [HttpPost("claim"), RequirePermission("plm-engineering-deviation","query"), Consumes("application/json"), RequestSizeLimit(32768)]
    public async Task<IActionResult> Claim(CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        // 确定的限额拒绝也是已提交的原决定。输入冲突等 4xx 在事务内回滚。
        return Ok(new { code = 0, data = await owner.ClaimAsync(buffer.ToArray(), ct) });
    }
}
