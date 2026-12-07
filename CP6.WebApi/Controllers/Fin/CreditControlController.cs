using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Fin;

/// <summary>
/// 信用控制 REST —— 财务章04 §3。/api/fin/ar/credit。出货/受注前查客户应收余额+本单是否超额度。
/// 返回明细供前端硬拦截或仅警告（Exceeded 标记），是财务反向约束业务的查询入口。
/// </summary>
[ApiController]
[Route("api/fin/ar/credit")]
[Authorize]
public class CreditControlController : ControllerBase
{
    private readonly ICreditControlService _svc;

    public CreditControlController(ICreditControlService svc) => _svc = svc;

    private IActionResult Ok2(object? data = null) => Ok(new { code = 0, message = "OK", data });

    /// <summary>信用校验：客户当前应收余额 + 本单金额 vs 信用额度。</summary>
    [HttpGet("check")]
    public async Task<IActionResult> Check([FromQuery] string customerId, [FromQuery] decimal orderAmount)
        => Ok2(await _svc.CheckCreditAsync(customerId, orderAmount));

    /// <summary>按当前财务上下文观察有效政策。</summary>
    [HttpGet("/api/fin/credit/v1/policies/effective")]
    [OrderOwnerResult]
    public async Task<IActionResult> EffectivePolicy([FromServices] CreditPolicyOwnerV1 policies,
        [FromHeader(Name = "X-Finance-Context")] Guid context, [FromQuery] string? legalEntityId,
        [FromQuery] string? action, [FromQuery] string? asOf, CancellationToken ct)
    {
        try
        {
            var policy = await policies.ReadEffectiveAsync(context, legalEntityId, action, asOf, ct);
            Response.Headers.ETag = policy.Etag;
            return Ok(policy);
        }
        catch (OrderPriceCorrectionException error)
        {
            var (code, path) = error.Message switch
            {
                "CREDIT_ACTION_INVALID" => ("INVALID_FIELD", "/action"),
                "CREDIT_AS_OF_INVALID" => ("INVALID_FIELD", "/asOf"),
                "CREDIT_LEGAL_ENTITY_INVALID" => ("INVALID_FIELD", "/legalEntityId"),
                "NOT_FOUND_OR_NOT_VISIBLE" => ("CREDIT_RESOURCE_NOT_FOUND", null),
                "POLICY_UNAVAILABLE" => (error.Message, null),
                _ when error.Status == 503 => ("OWNER_UNAVAILABLE", null),
                _ => (error.Message, null)
            };
            return StatusCode(error.Status, new
            {
                code, messageKey = code, fieldPath = path, retryable = error.Status == 503,
                operationId = (string?)null, commandQueryRef = (object?)null,
                currentRefs = Array.Empty<CreditRefV1>(), redactedFields = Array.Empty<string>()
            });
        }
    }

    /// <summary>按原操作键查询身份适配回执。</summary>
    [HttpGet("/api/fin/credit/v1/bindings/uses")]
    [OrderOwnerResult]
    public Task<CreditBindingUseV1> BindingUse([FromServices] CreditPolicyOwnerV1 policies,
        [FromHeader(Name = "X-Finance-Context")] Guid context, [FromQuery] string operationKey, CancellationToken ct)
        => policies.ReadUseAsync(context, operationKey, ct);
}
