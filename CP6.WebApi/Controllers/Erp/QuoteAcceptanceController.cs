using CP6.Core.Auth;
using CP6.Core.Services.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CP6.WebApi.Controllers.Erp;

[ApiController, Authorize, Route("api/main/v1/quotations"), AcceptanceNoStore]
public sealed class QuoteAcceptanceController(FormalQuoteOwnerV1 owner) : ControllerBase
{
    [HttpPost("{id:guid}/versions/{versionNo:long}/order-source-preview")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "order-source.preview", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> PreviewOrderSource(Guid id, long versionNo, [FromBody] QuoteOrderSourcePreviewInputV1 input,
        CancellationToken ct) => Reply(() => owner.PreviewOrderSource(id, versionNo, input, Headers(), ct), preview: true);

    [HttpPost("{id:guid}/versions/{versionNo:long}/order-intents")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "order-source.prepare", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> PrepareIntent(Guid id, long versionNo, [FromBody] QuoteOrderIntentInputV1 input, CancellationToken ct) =>
        Reply(() => owner.PrepareOrderIntent(id, versionNo, input, Headers(), ct));

    [HttpGet("{id:guid}/order-intents/{intentId:guid}")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "order-source.read", HideDeniedResource = true)]
    public Task<IActionResult> Intent(Guid id, Guid intentId, CancellationToken ct) =>
        Reply(() => owner.ReadOrderIntent(id, intentId, ct));

    [HttpPost("{id:guid}/order-intents/{intentId:guid}/cancel")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "order-source.prepare", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> CancelIntent(Guid id, Guid intentId, [FromBody] QuoteIntentCancelInputV1 input, CancellationToken ct) =>
        Reply(() => owner.CancelOrderIntent(id, intentId, input, Headers(), ct));

    [HttpPost("{id:guid}/customer-evidence/query")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "customer.evidence.read", HideDeniedResource = true)]
    public Task<IActionResult> Evidence(Guid id, [FromBody] QuoteEvidenceQueryV1 input, CancellationToken ct) =>
        Reply(() => owner.CustomerEvidence(id, input, ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/customer-decision-preview")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "customer.decide", HideDeniedResource = true)]
    public Task<IActionResult> Preview(Guid id, long versionNo, [FromBody] QuoteAcceptancePreviewInputV1 input, CancellationToken ct) =>
        Reply(() =>
        {
            var tags = Values("If-Match");
            if (tags.Length != 1 || tags[0].Contains(',')) throw new OrderPriceCorrectionException("QUOTE_COMMAND_INVALID", 400);
            return owner.PreviewAcceptance(id, versionNo, input, tags[0].Trim(' ', '\t'), ct);
        });

    [HttpPost("{id:guid}/versions/{versionNo:long}/customer-decisions")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "customer.decide", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Accept(Guid id, long versionNo, [FromBody] QuoteAcceptanceInputV1 input, CancellationToken ct) =>
        input?.Evidence?.Action is "REJECT" or "REVOKE_ACCEPTANCE"
            ? Reply(() => owner.ApplyAction(id, versionNo, input.Evidence.Action, input, null, Headers(), false, ct))
            : Reply(() => owner.AcceptQuote(id, versionNo, input!, Headers(), false, ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/customer-decisions/check")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "command.read", HideDeniedResource = true)]
    public Task<IActionResult> Check(Guid id, long versionNo, [FromBody] QuoteAcceptanceInputV1 input, CancellationToken ct) =>
        input?.Evidence?.Action is "REJECT" or "REVOKE_ACCEPTANCE"
            ? Reply(() => owner.CheckAction(id, versionNo, input.Evidence.Action, input, null, Headers(), ct))
            : Reply(() => owner.CheckAcceptance(id, versionNo, input!, Headers(), ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/control")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "control", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Withdraw(Guid id, long versionNo, [FromBody] QuoteReasonV1 input, CancellationToken ct) =>
        Reply(() => owner.ApplyAction(id, versionNo, "WITHDRAW", null, input.Reason, Headers(), false, ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/control/check")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "command.read", HideDeniedResource = true)]
    public Task<IActionResult> CheckWithdraw(Guid id, long versionNo, [FromBody] QuoteReasonV1 input, CancellationToken ct) =>
        Reply(() => owner.CheckAction(id, versionNo, "WITHDRAW", null, input.Reason, Headers(), ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/negotiations")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "negotiate", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Negotiate(Guid id, long versionNo, [FromBody] QuoteReasonV1 input, CancellationToken ct) =>
        Reply(() => owner.ApplyAction(id, versionNo, "NEGOTIATE", null, input.Reason, Headers(), false, ct));

    [HttpPost("{id:guid}/versions/{versionNo:long}/negotiations/check")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "command.read", HideDeniedResource = true)]
    public Task<IActionResult> CheckNegotiate(Guid id, long versionNo, [FromBody] QuoteReasonV1 input, CancellationToken ct) =>
        Reply(() => owner.CheckAction(id, versionNo, "NEGOTIATE", null, input.Reason, Headers(), ct));

    [HttpPost("{id:guid}/readiness/query")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "query", HideDeniedResource = true)]
    public Task<IActionResult> Current(Guid id, [FromBody] QuoteCurrentQueryV1 input, CancellationToken ct) =>
        Reply(() => owner.CurrentAcceptance(id, input.VersionNo, ct));

    [HttpPost("{id:guid}/acceptance-fact-corrections/query")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "acceptance-fact.correct", HideDeniedResource = true)]
    public Task<IActionResult> Assessment(Guid id, [FromBody] QuoteAssessmentQueryV1 input, CancellationToken ct) =>
        Reply(() => owner.Assessment(id, input, ct));

    [HttpPost("{id:guid}/acceptance-fact-corrections/preview")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "acceptance-fact.correct", HideDeniedResource = true)]
    public Task<IActionResult> PreviewCorrection(Guid id, [FromBody] QuoteCorrectionPreviewV1 input, CancellationToken ct) =>
        Reply(() => owner.PreviewCorrection(id, input, ct));

    [HttpPost("{id:guid}/acceptance-fact-corrections")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "acceptance-fact.correct", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> Correct(Guid id, [FromBody] QuoteFactCorrectionInputV1 input, CancellationToken ct) =>
        Reply(() => owner.Correct(id, input, Headers(), false, ct));

    [HttpPost("{id:guid}/acceptance-fact-corrections/check")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "command.read", HideDeniedResource = true)]
    public Task<IActionResult> CheckCorrection(Guid id, [FromBody] QuoteFactCorrectionInputV1 input, CancellationToken ct) =>
        Reply(() => owner.CheckCorrection(id, input, Headers(), ct));

    private string[] Values(string name) => Request.Headers[name].Select(v => v ?? "").ToArray();
    private QuoteOfferHeadersV1 Headers() => new(Values("If-Match"), Values("X-Intent-If-Match"),
        Values("X-Acceptance-Fact-If-Match"), Values("Idempotency-Key"));

    private IActionResult Hidden() => StatusCode(404, new { code = 404, message = "RESOURCE_NOT_FOUND" });

    private static string PreviewReason(string code) => code switch
    {
        "QUOTE_SALES_CREATION_UNPROVEN" => "尚不能预览。请销售订单负责人核实报价转单的建单资格证明。",
        "QUOTE_SALES_CREATION_DENIED" => "销售方已拒绝本次建单资格，请销售订单负责人核实该意图的建单条件。",
        "QUOTE_SALES_CREATION_CHANGED" or "QUOTE_SALES_CREATION_EXPIRED" => "建单资格已变化或过期，请销售负责人核实后重新预览。",
        "QUOTE_INTENT_NOT_PREPARED" => "该意图已不在准备状态，请销售经办人查看意图和原订单。",
        "QUOTE_NOT_ACCEPTED" or "QUOTE_EXPIRED" => "该版本未处于有效接受期，请报价经办人核对客户决定和有效期。",
        "QUOTE_PREVIEW_FACT_CHANGED" or "CUSTOMER_EVIDENCE_CHANGED" or "ACCEPTANCE_EVIDENCE_REQUIRED"
            or "CUSTOMER_EVIDENCE_UNAVAILABLE" or "ASSESSMENT_UNAVAILABLE" => "请客户证据负责人核实当前接受证据和更正记录，再重新预览。",
        "QUOTE_PREVIEW_AUTHORITY_CHANGED" => "授权依据已变化，请经办人核实当前权限并重新预览。",
        "QUOTE_SOURCE_STALE" or "QUOTE_SOURCE_UNAVAILABLE" or "QUOTE_PREVIEW_BASIS_CHANGED" =>
            "报价来源当前无法确认，请报价负责人核实来源版本后重新预览。",
        "QUOTE_ESTIMATE_MISMATCH" => "估价依据已变化，请估价负责人核对原版本和用途。",
        "QUOTE_ENGINEERING_CHANGED" => "技术依据已变化，请工程负责人核实后重新预览。",
        "QUOTE_RATE_CHANGED" => "原汇率依据已变化，请财务负责人核对适用日期和版本。",
        "BP_FROZEN" => "客户已冻结，请客户档案负责人核实交易资格。",
        "OWNER_PARTICIPANT_UNPROVEN" or "LOCK_PLAN_UNPROVEN" =>
            "无法同时核实本次交易依据，请报价负责人核实来源保护后再试。",
        "QUOTE_STALE" => "报价或控制版本已变化，请经办人核对当前版本后重新预览。",
        "QUOTE_PREVIEW_APPROVAL_CHANGED" or "QUOTE_DECISION_CHANGED" or "QUOTE_APPLICATION_REQUIRED" =>
            "审批依据已变化，请报价审批人核实原批准记录后重新预览。",
        "QUOTE_PREVIEW_ALLOCATION_CHANGED" or "QUOTE_ALLOCATION_EXCEEDED" or "QUOTE_ALLOCATION_RANGE_LIMIT" =>
            "可分配区间已变化或无法满足本次数量，请销售经办人核对占用后重新准备或预览。",
        "QUOTE_ADOPTIONS_UNPROVEN" or "QUOTE_ALLOCATION_EVIDENCE_UNAVAILABLE" =>
            "无法核实完整分配记录，请报价和销售负责人核对原订单及占用。",
        "COMMAND_KEY_REUSED" => "命令号已用于其他请求，请原经办人按原号查回。",
        "OPERATIONS_OUTCOME_UNKNOWN" => "提交结果未明，请原经办人保留原请求并按原号查回。",
        "QUOTE_COMMAND_INVALID" => "请经办人检查意图编号、销售组织和请求头。",
        _ => "尚不能预览。请报价负责人按错误码核实该项依据，确认后重新预览。"
    };

    private async Task<IActionResult> Reply<T>(Func<Task<T>> run, bool preview = false)
    {
        Response.Headers.CacheControl = "no-store";
        try { return Ok(new { code = 0, data = await run() }); }
        catch (FormalQuoteOwnerV1.OfferRolledBack failed)
        {
            var error = failed.Refusal;
            if (error.Status is 401 or 403 or 404) return Hidden();
            if (preview) return StatusCode(error.Status, new { code = error.Message, message = PreviewReason(error.Message),
                commandKey = failed.CommandKey, noEffectProven = true });
            return StatusCode(error.Status, new { code = error.Message, commandKey = failed.CommandKey, noEffectProven = true });
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 401 or 403 or 404) { return Hidden(); }
        catch (OrderPriceCorrectionException e) when (preview)
        {
            return StatusCode(e.Status, new { code = e.Message, message = PreviewReason(e.Message) });
        }
        catch (OrderPriceCorrectionException e) { return StatusCode(e.Status, new { code = e.Message }); }
    }
}

internal sealed class AcceptanceNoStoreAttribute : Attribute, IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context) => context.HttpContext.Response.Headers.CacheControl = "no-store";
    public void OnResultExecuted(ResultExecutedContext context) { }
}
