using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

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
    [HttpGet("/api/fin/credit/v1/partners/{bpId}/credit-context")]
    [OrderOwnerResult]
    public Task<IActionResult> PartnerContext([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string bpId, [FromQuery] string? action,
        [FromQuery] string? asOf, CancellationToken ct) =>
        CreditResult(() => owner.PartnerAsync(context, VisibleId(bpId), action ?? "", asOf, ct));

    [HttpGet("/api/fin/credit/v1/orders/{orderId}/credit-context")]
    [OrderOwnerResult]
    public async Task<IActionResult> OrderContext([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string orderId, [FromQuery] string? action, CancellationToken ct) =>
        await CreditResult(async () =>
        {
            var result = await owner.OrderAsync(context, VisibleId(orderId), action ?? "", ct);
            if (result.OrderEtag is not null) Response.Headers.ETag = result.OrderEtag;
            return result;
        });

    [HttpGet("/api/fin/credit/v1/partners/{bpId}/adoption-manifest")]
    [OrderOwnerResult]
    public Task<IActionResult> AdoptionManifest([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string bpId, CancellationToken ct) =>
        CreditResult(() => owner.AdoptionManifestAsync(context, VisibleId(bpId), ct));

    [HttpPost(CreditExposureOwnerV1.EvaluationRoute)]
    [OrderOwnerResult]
    public Task<IActionResult> Evaluate([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, [FromBody] JsonElement body, CancellationToken ct) =>
        EvaluateResult(owner, context, body, ct);

    [HttpGet("/api/fin/credit/v1/evaluations/{id}")]
    [OrderOwnerResult]
    public Task<IActionResult> Evaluation([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string id, CancellationToken ct) =>
        CreditResult(() => owner.EvaluationAsync(context, VisibleId(id), ct));

    [HttpGet("/api/fin/credit/v1/commands/{commandId}")]
    [OrderOwnerResult]
    public Task<IActionResult> Command([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string commandId, [FromQuery] string? method,
        [FromQuery] string? canonicalRoute, CancellationToken ct) =>
        canonicalRoute == CreditExposureOwnerV1.EvaluationRoute
            ? CreditResult(() => owner.CommandAsync(context, commandId, method, canonicalRoute, ct))
            : CreditResult(() => owner.WriteResultAsync(context, commandId, method, canonicalRoute, ct));

    [HttpGet(CreditExposureOwnerV1.Api + "/options")]
    [OrderOwnerResult]
    public Task<IActionResult> Options([FromServices] CreditExposureOwnerV1 owner, [FromQuery] string? number, CancellationToken ct)
        => CreditResult(() => owner.OptionsAsync(number, ct));

    [HttpPost(CreditExposureOwnerV1.ReservationRoute)]
    [OrderOwnerResult]
    public Task<IActionResult> Reserve([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, [FromBody] JsonElement body, CancellationToken ct)
        => Booking<CreditReserveV1>(body, command => owner.ReserveAsync(context, command, ct));

    [HttpGet(CreditExposureOwnerV1.ReservationRoute + "/{id}")]
    [OrderOwnerResult]
    public Task<IActionResult> Reservation([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string id, CancellationToken ct)
        => CreditResult(() => owner.ReservationAsync(context, VisibleId(id), ct));

    [HttpPost(CreditExposureOwnerV1.ReservationRoute + "/{id}/release")]
    [OrderOwnerResult]
    public Task<IActionResult> Release([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string id, [FromBody] JsonElement body, CancellationToken ct)
        => Booking<CreditCommandV1>(body, command => owner.ReleaseAsync(context, VisibleId(id), command, MatchHeader(), ct));

    [HttpPost(CreditExposureOwnerV1.ExceptionRoute)]
    [OrderOwnerResult]
    public Task<IActionResult> RequestException([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, [FromBody] JsonElement body, CancellationToken ct)
        => Booking<CreditRequestV1>(body, command => owner.RequestAsync(context, command, ct));

    [HttpGet(CreditExposureOwnerV1.ExceptionRoute + "/{id}")]
    [OrderOwnerResult]
    public Task<IActionResult> ExceptionResult([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string id, CancellationToken ct)
        => CreditResult(() => owner.ExceptionAsync(context, VisibleId(id), ct));

    [HttpPost(CreditExposureOwnerV1.ExceptionRoute + "/{id}/decisions")]
    [OrderOwnerResult]
    public Task<IActionResult> Decide([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string id, [FromBody] JsonElement body, CancellationToken ct)
        => Booking<CreditDecisionV1>(body, command => owner.DecideAsync(context, VisibleId(id), command, MatchHeader(), ct));

    [HttpPost(CreditExposureOwnerV1.ExceptionRoute + "/{id}/revoke")]
    [OrderOwnerResult]
    public Task<IActionResult> Revoke([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string id, [FromBody] JsonElement body, CancellationToken ct)
        => Booking<CreditCommandV1>(body, command => owner.RevokeAsync(context, VisibleId(id), command, MatchHeader(), ct));

    [HttpPost(CreditExposureOwnerV1.AdminRoute + "/{step}")]
    [OrderOwnerResult]
    public Task<IActionResult> Cutover([FromServices] CreditExposureOwnerV1 owner,
        [FromHeader(Name = "X-Finance-Context")] Guid context, string step, [FromBody] JsonElement body, CancellationToken ct)
        => Booking<CreditAdminV1>(body, command => owner.CutoverAsync(context, step, command, MatchHeader(), ct));

    private string? MatchHeader() => Request.Headers.IfMatch.Count == 0 ? null : Request.Headers.IfMatch.ToString();

    private async Task<IActionResult> Booking<T>(JsonElement body, Func<T, Task<CreditWriteResultV1>> apply) where T : class
    {
        if (body.ValueKind != JsonValueKind.Object) return CreditError(400, "INVALID_FIELD");
        if (DuplicateMember(body, "") is { } field) return CreditError(400, "INVALID_FIELD", field);
        if (!body.TryGetProperty("commandId", out var key) || key.ValueKind != JsonValueKind.String)
            return CreditError(428, "IDEMPOTENCY_OR_PRECONDITION_REQUIRED");
        T command;
        try { command = body.Deserialize<T>(EvaluationJson) ?? throw new JsonException(); }
        catch (JsonException error) { return CreditError(400, "INVALID_FIELD", JsonPointer(error.Path)); }
        return await CreditResult(() => apply(command), new(key.GetString()!, "POST", Request.Path.Value!));
    }

    private static readonly JsonSerializerOptions EvaluationJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    private async Task<IActionResult> EvaluateResult(CreditExposureOwnerV1 owner, Guid context,
        JsonElement body, CancellationToken ct)
    {
        if (body.ValueKind != JsonValueKind.Object) return CreditError(400, "INVALID_FIELD");
        if (DuplicateMember(body, "") is { } member) return CreditError(400, "INVALID_FIELD", member);
        if (!body.TryGetProperty("commandId", out _) || !body.TryGetProperty("expectedOrderVersion", out _)
                || !body.TryGetProperty("expectedPartnerVersion", out _) || !body.TryGetProperty("expectedPolicyRef", out _)
                || !body.TryGetProperty("permissionSnapshotRef", out _))
            return CreditError(428, "IDEMPOTENCY_OR_PRECONDITION_REQUIRED");
        CreditEvaluateCommandV1 command;
        try { command = body.Deserialize<CreditEvaluateCommandV1>(EvaluationJson) ?? throw new JsonException(); }
        catch (JsonException error) { return CreditError(400, "INVALID_FIELD", JsonPointer(error.Path)); }
        return await CreditResult(() => owner.EvaluateAsync(context, command, ct),
            new(command.CommandId, "POST", CreditExposureOwnerV1.EvaluationRoute));
    }

    private static Guid VisibleId(string id) => CreditExposureOwnerV1.CanonicalGuid(id, out var value)
        ? value : throw new OrderPriceCorrectionException("NOT_FOUND_OR_NOT_VISIBLE", 404);

    private async Task<IActionResult> CreditResult<T>(Func<Task<T>> call, CreditCommandQueryRefV1? command = null)
    {
        try
        {
            var result = await call();
            if (result is CreditReservationV1 reservation) Response.Headers.ETag = reservation.ETag;
            if (result is CreditExceptionV1 exception) Response.Headers.ETag = exception.ETag;
            return Ok(result);
        }
        catch (OrderPriceCorrectionException error)
        {
            if (error.Status == 404) return CreditError(404, "CREDIT_RESOURCE_NOT_FOUND");
            return error.Message switch
            {
                "CREDIT_ACTION_INVALID" => CreditError(400, "INVALID_FIELD", "/action"),
                "CREDIT_AS_OF_INVALID" => CreditError(400, "INVALID_FIELD", "/asOf"),
                "CREDIT_SUBJECT_INVALID" => CreditError(400, "INVALID_FIELD", "/subject"),
                "CREDIT_PREDECESSOR_INVALID" => CreditError(400, "INVALID_FIELD", "/predecessorEvaluationRef"),
                "CREDIT_BODY_HASH_INVALID" => CreditError(400, "INVALID_FIELD", "/bodyHash"),
                "IAM_OPERATION_UNKNOWN" => CreditError(503, "OWNER_UNAVAILABLE", command: command),
                var money when money.StartsWith("INVALID_MONEY ", StringComparison.Ordinal) =>
                    CreditError(400, "INVALID_MONEY", money["INVALID_MONEY ".Length..]),
                _ => CreditError(error.Status, error.Message),
            };
        }
    }

    private IActionResult CreditError(int status, string code, string? path = null, CreditCommandQueryRefV1? command = null) =>
        StatusCode(status, new
        {
            code, messageKey = "finCredit.errors." + code, fieldPath = path, retryable = status == 503,
            operationId = (string?)null, commandQueryRef = command,
            currentRefs = Array.Empty<CreditRefV1>(), redactedFields = Array.Empty<string>()
        });

    private static string? JsonPointer(string? path)
    {
        if (string.IsNullOrEmpty(path) || path == "$") return null;
        var segments = path[1..].Replace("[", ".", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal)
            .Split('.', StringSplitOptions.RemoveEmptyEntries);
        return "/" + string.Join("/", segments.Select(segment => segment.Replace("~", "~0").Replace("/", "~1")));
    }

    private static string? DuplicateMember(JsonElement body, string path)
    {
        if (body.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in body.EnumerateObject())
            {
                var pointer = path + "/" + property.Name.Replace("~", "~0").Replace("/", "~1");
                if (!names.Add(property.Name)) return pointer;
                if (DuplicateMember(property.Value, pointer) is { } nested) return nested;
            }
        }
        else if (body.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in body.EnumerateArray())
                if (DuplicateMember(item, path + "/" + index++) is { } nested) return nested;
        }
        return null;
    }
}
