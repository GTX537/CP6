using CP6.Core.Auth;
using CP6.Core.Services.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CP6.WebApi.Controllers.Erp;

[ApiController, Authorize, Route("api/main/v1/quotations"), AcceptanceNoStore]
public sealed class QuoteAcceptanceController(FormalQuoteOwnerV1 owner) : ControllerBase
{
    [HttpPost("{id:guid}/versions/{versionNo:long}/order-source-requests")]
    [RequirePermission(FormalQuoteOwnerV1.Resource, "order-source.prepare", HideDeniedResource = true, AllowQuoteRecovery = true)]
    public Task<IActionResult> RequestOrderSource(Guid id, long versionNo, [FromBody] QuoteOrderSourceInputV1 input,
        CancellationToken ct) => Reply(() => owner.RequestOrderSource(id, versionNo, input, Headers(), ct), preview: true);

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

    internal static string PreviewReason(string code) => code switch
    {
        "ORDER_PARTICIPANT_UNPROVEN" or "QUOTE_ORDER_ADMISSION_REQUIRED" =>
            "销售方未能核实建单事务，请销售和报价负责人按原号核对来源、占用和回执。",
        "QUOTE_ORDER_SOURCE_CONFLICT" => "该意图已建单，本次计划或控制版本与原请求不符。请原经办人按原号查回。",
        "QUOTE_ORDER_CREATED_BY_OTHER" => "其他经办人已用该意图建单，请刷新意图核对是否已作废，不要重复建单。",
        "PRECONDITION_REQUIRED" => "请销售经办人刷新报价控制标签和意图标签，带上两项原标签再提交。",
        "QUOTE_SALES_CREATION_UNPROVEN" => "尚不能预览。请销售订单负责人核实报价转单的建单资格证明。",
        "QUOTE_SALES_CREATION_DENIED" => "销售方已拒绝本次建单资格，请销售订单负责人核实该意图的建单条件。",
        "QUOTE_SALES_CREATION_CHANGED" or "QUOTE_SALES_CREATION_EXPIRED" => "建单资格已变化或过期，请销售负责人核实后重新预览。",
        "QUOTE_INTENT_NOT_PREPARED" => "该意图已不在准备状态，请销售经办人查看意图和原订单。",
        "QUOTE_EXPIRED" => "报价已过有效期，请报价经办人找客户重新确认或出新版。",
        "QUOTE_MAPPING_EXPIRED" => "客户关系证明已过期，请客户档案负责人续证，再由有客户决定权限（customer.decide）的经办人带上续证编号预览。",
        "QUOTE_MAPPING_RENEWAL_INVALID" => "无法核实该续证适用于本报价，请经办人核对续证编号、受理来源、客户和关系修订。",
        "QUOTE_MAPPING_RENEWAL_EXPIRED" => "选用的续证已过期，请客户档案负责人重新续证，再带上新编号预览。",
        "QUOTE_MAPPING_UNPROVEN" => "无法核实受理账户和客户的当前关系，请客户档案负责人核对映射决定、修订及使用资格。",
        "QUOTE_PREVIEW_RENEWAL_CHANGED" => "已更换客户关系证明，请经办人核对原结果，使用新续证另行预览。",
        "QUOTE_NOT_ACCEPTED" => "该版本没有有效接受决定，请报价经办人核对客户决定。",
        "QUOTE_NOT_ISSUED" or "QUOTE_REISSUE_REQUIRED" or "DOCUMENT_NOT_REGISTERED" =>
            "无法确认该版签发件，请报价经办人核实封版和签发记录，必要时重新签发。",
        "QUOTE_APPROVER_DISABLED" => "原审批人已停用，请审批负责人核实人员安排，必要时重新送审。",
        "QUOTE_APPROVER_INELIGIBLE" => "原审批人已失去该报价的审批资格，请审批负责人核对权限和范围，必要时重新送审。",
        "QUOTE_SALESPERSON_DISABLED" => "报价业务员在原据点已停用，请销售负责人核实人员档案或换人出新版。",
        "QUOTE_SALESPERSON_CHANGED" => "预览期间业务员档案已变化，请销售负责人核实后重新预览。",
        "QUOTE_PREVIEW_FACT_CHANGED" or "CUSTOMER_EVIDENCE_CHANGED" or "ACCEPTANCE_EVIDENCE_REQUIRED"
            or "CUSTOMER_EVIDENCE_UNAVAILABLE" or "ASSESSMENT_UNAVAILABLE" => "请客户证据负责人核实当前接受证据和更正记录，再重新预览。",
        "QUOTE_PREVIEW_AUTHORITY_CHANGED" => "授权依据已变化，请经办人核实当前权限并重新预览。",
        "QUOTE_SOURCE_EXPIRED" => "报价的商业依据已到期，请报价负责人更新依据并重新报价。",
        "QUOTE_SOURCE_STALE" => "商业来源与封版不再一致，请报价负责人核对当前版本和价格。",
        "QUOTE_SOURCE_UNAVAILABLE" => "无法取得报价来源，请报价负责人核实受理、伙伴及商业来源服务。",
        "QUOTE_PREVIEW_BASIS_CHANGED" => "旧计划的依据已变化，请报价经办人核对当前报价和意图后另行预览。",
        "QUOTE_SOURCES_REQUIRED" or "QUOTE_LINE_SOURCE_INVALID" or "QUOTE_OWNER_PRICE_MISMATCH" or
            "QUOTE_ZERO_FORBIDDEN" or "QUOTE_PRICE_SOURCE_INVALID" =>
            "报价行或定价依据不完整，请报价负责人核对原行、单位、精度、价格及定价政策。",
        "ASSESSMENT_UNPROVEN" or "CORRECTION_PLAN_STALE" =>
            "接受更正依据失效，请更正负责人重新核对评估和更正记录。",
        "PARTIAL_ACCEPTANCE_REQUIRES_NEW_VERSION" or "EVIDENCE_DOCUMENT_MISMATCH" =>
            "证据未覆盖整份签发件，请报价经办人核对客户确认的版本和内容，必要时出新版。",
        "QUOTE_ESTIMATE_MISMATCH" => "估价依据已变化，请估价负责人核对原版本和用途。",
        "QUOTE_ENGINEERING_CHANGED" or "QUOTE_ENGINEERING_COVERAGE_UNPROVEN" =>
            "技术依据已变化或不能覆盖当前报价，请工程负责人核实后重新预览。",
        "QUOTE_RATE_CHANGED" or "QUOTE_FX_INVALID" => "原汇率依据已变化或无效，请财务负责人核对币对、适用日期和版本。",
        "BP_FROZEN" => "客户已冻结，请客户档案负责人核实交易资格。",
        "BP_RETIRED" or "BP_NOT_REGISTERED" or "BP_ROLE_MISSING" or "BP_VERSION_STALE" =>
            "请客户档案负责人核实客户登记、启用状态、销售角色和当前版本，再重新预览。",
        "QUOTE_POLICY_CHANGED" => "审批政策已变化，请审批负责人核对当前政策，必要时重新送审。",
        "QUOTE_PARTNER_CHANGED" => "客户档案或交易依赖已变化，请客户档案负责人核实伙伴版本和交易资格。",
        "SOURCE_OFFER_CLAIM_REQUIRED" or "INCOMPLETE" or "SOURCE_BINDING_CONFLICT" =>
            "受理来源、要约认领或发布记录不一致，请报价负责人和受理方核对原件及发布顺序。",
        "QUOTE_ORIGINAL_UNAVAILABLE" or "REPLAY_EVIDENCE_UNAVAILABLE" =>
            "无法核实报价或命令原件，请报价负责人核对历史记录和审计后再试。",
        "OWNER_PARTICIPANT_UNPROVEN" => "交易参与方无法证明本次资格，请报价负责人联系对应来源方核对原件和当前资格。",
        "LOCK_PLAN_UNPROVEN" => "本次未能持续保护全部交易依据，请平台负责人核实事务和锁状态后再试。",
        "AUDIT_UNAVAILABLE" => "无法登记审计，请平台负责人恢复审计服务后按原号查回。",
        "TECHNICAL_RETRY" => "本次核对暂时失败，请经办人保留原号和正文，核实结果后重试。",
        "QUOTE_STALE" => "报价或控制版本已变化，请经办人核对当前版本后重新预览。",
        "QUOTE_PREVIEW_APPROVAL_CHANGED" or "QUOTE_DECISION_CHANGED" or "QUOTE_APPLICATION_REQUIRED" or
            "QUOTE_DECISION_MISMATCH" or "QUOTE_REVIEW_EVIDENCE_INVALID" or "QUOTE_REVIEW_POLICY_INVALID" or
            "QUOTE_REVIEW_ACTOR_MISMATCH" or "QUOTE_WITHDRAWAL_MISMATCH" =>
            "审批依据已变化，请报价审批人核实原批准记录后重新预览。",
        "QUOTE_ALLOCATION_BATCH_INVALID" => "整批计价行不能拆分，请销售经办人按完整批次重新准备。",
        "QUOTE_ALLOCATION_RANGE_LIMIT" => "单行超过 200 个分配区间，请销售经办人核对占用并调整本次数量。",
        "QUOTE_PREVIEW_ALLOCATION_CHANGED" or "QUOTE_ALLOCATION_EXCEEDED" =>
            "可分配区间已变化或无法满足本次数量，请销售经办人核对占用后重新准备或预览。",
        "QUOTE_ADOPTIONS_UNPROVEN" or "QUOTE_ALLOCATION_EVIDENCE_UNAVAILABLE" or "QUOTE_ALLOCATION_OVERLAP" or
            "QUOTE_ALLOCATION_INVALID" or "QUOTE_ALLOCATION_RANGE_INVALID" =>
            "无法核实完整分配记录，请报价和销售负责人核对原订单及占用。",
        "COMMAND_KEY_REUSED" => "命令号已用于其他请求，请原经办人按原号查回。",
        "OPERATIONS_OUTCOME_UNKNOWN" => "提交结果未明，请原经办人保留原请求并按原号查回。",
        "QUOTE_COMMAND_INVALID" => "请经办人检查意图编号、销售组织、计划号和请求头。只有受理报价可带非空续证编号。",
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
