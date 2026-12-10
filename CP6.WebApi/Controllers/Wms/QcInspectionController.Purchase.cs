using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

public partial class QcInspectionController
{
    private static readonly JsonSerializerOptions PurchaseJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict
    };

    // 正式来料检验入口通过 Owner 的当前对象读门统一处理不存在和撤权。
    [HttpGet("purchase/v1/sites")]
    public Task<IActionResult> PurchaseSites([FromServices] IqcInspectionOwnerV1 owner, CancellationToken ct) =>
        PurchaseResult(async () => Ok(await owner.SitesAsync(ct)));

    [HttpGet("purchase/v1/sources")]
    public Task<IActionResult> PurchaseSources([FromServices] IqcInspectionOwnerV1 owner, [FromQuery] string site,
        [FromQuery] string? supplier, [FromQuery] string? item, [FromQuery] int limit = 20, [FromQuery] string? cursor = null,
        CancellationToken ct = default) =>
        PurchaseResult(async () => Ok(await owner.DiscoverAsync(new GoodsReceiptDiscoveryQueryV1(site, supplier, item, limit, cursor), ct)));

    [HttpGet("purchase/v1/sources/{receipt:guid}/{part:guid}")]
    public Task<IActionResult> ReadPurchaseSource([FromServices] IqcInspectionOwnerV1 owner, [FromQuery] string site,
        Guid receipt, Guid part, CancellationToken ct) =>
        PurchaseResult(async () => Ok(await owner.ReadCandidateAsync(site, receipt, part, ct)));

    [HttpGet("purchase/v1/tasks/{task:guid}")]
    public Task<IActionResult> ReadPurchaseTask([FromServices] IqcInspectionOwnerV1 owner, Guid task, CancellationToken ct) =>
        PurchaseResult(async () =>
        {
            var result = await owner.ReadAsync(task, ct);
            Response.Headers.ETag = result.Etag;
            return Ok(result);
        });

    [HttpGet("purchase/v1/operations/{key:guid}")]
    public Task<IActionResult> ReadPurchaseOperation([FromServices] IqcInspectionOwnerV1 owner, Guid key, CancellationToken ct) =>
        PurchaseResult(async () => Ok(await owner.QueryAsync(key, ct)));

    [HttpPost("purchase/v1/tasks")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> RegisterPurchaseTask([FromServices] IqcInspectionOwnerV1 owner, JsonElement input, CancellationToken ct) =>
        PurchaseResult(async () => Ok(await owner.RegisterAsync(PurchaseKey(), PurchaseInput<IqcRegistrationV1>(input), ct)));

    [HttpPost("purchase/v1/tasks/{task:guid}/assignments")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> AssignPurchaseTask([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input, CancellationToken ct) =>
        PurchaseResult(async () => Ok(await owner.AssignAsync(PurchaseKey(), task, PurchaseTag(), PurchaseInput<IqcAssignmentInputV1>(input), ct)));

    [HttpPost("purchase/v1/tasks/{task:guid}/start")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> StartPurchaseTask([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input, CancellationToken ct) =>
        PurchaseResult(async () => Ok(await owner.StartAsync(PurchaseKey(), task, PurchaseTag(), PurchaseInput<IqcTaskActionInputV1>(input), ct)));

    [HttpPost("purchase/v1/tasks/{task:guid}/cancellations")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> CancelPurchaseTask([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input, CancellationToken ct) =>
        PurchaseResult(async () => Ok(await owner.CancelAsync(PurchaseKey(), task, PurchaseTag(), PurchaseInput<IqcTaskActionInputV1>(input), ct)));

    [HttpPost("purchase/v1/tasks/{task:guid}/sampling")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> RecordPurchaseSample([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input, CancellationToken ct) =>
        PurchaseResult(async () => Ok(await owner.SampleAsync(PurchaseKey(), task, PurchaseTag(), PurchaseInput<IqcSamplingV1>(input), ct)));

    [HttpPost("purchase/v1/tasks/{task:guid}/measurements")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> RecordPurchaseMeasurement([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input,
        CancellationToken ct) => PurchaseResult(async () => Ok(await owner.MeasureAsync(PurchaseKey(), task, PurchaseTag(),
            PurchaseInput<IqcMeasurementInputV1>(input), ct)));

    [HttpPost("purchase/v1/tasks/{task:guid}/measurement-batches")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> RecordPurchaseMeasurementBatch([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        JsonElement input, CancellationToken ct) =>
        PurchaseResult(async () => Ok(await owner.MeasureBatchAsync(PurchaseKey(), task, PurchaseTag(), PurchaseInput<IqcMeasurementBatchV1>(input), ct)));

    [HttpPost("purchase/v1/tasks/{task:guid}/reviews")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> ReviewPurchaseMeasurement([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input,
        CancellationToken ct) => PurchaseResult(async () => Ok(await owner.ReviewAsync(PurchaseKey(), task, PurchaseTag(),
            PurchaseInput<IqcReviewInputV1>(input), ct)));

    [HttpPost("purchase/v1/tasks/{task:guid}/submissions")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> SubmitPurchaseSnapshot([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input,
        CancellationToken ct) => PurchaseResult(async () => Ok(await owner.SubmitAsync(PurchaseKey(), task, PurchaseTag(),
            PurchaseInput<IqcSubmitInputV1>(input), ct)));

    [HttpPost("purchase/v1/tasks/{task:guid}/episodes")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> ActivatePurchaseEpisode([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input,
        CancellationToken ct) => PurchaseResult(async () => Ok(await owner.ActivateEpisodeAsync(PurchaseKey(), task, PurchaseTag(),
            PurchaseInput<IqcEpisodeInputV1>(input), ct)));

    [HttpPost("purchase/v1/tasks/{task:guid}/rulings")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> RulePurchaseEpisode([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input,
        CancellationToken ct) => PurchaseResult(async () => Ok(await owner.RuleEpisodeAsync(PurchaseKey(), task, PurchaseTag(),
            PurchaseInput<IqcRulingInputV1>(input), ct)));

    private static T PurchaseInput<T>(JsonElement body)
    {
        try
        {
            if (body.ValueKind == JsonValueKind.Object && Normalized(body))
                return body.Deserialize<T>(PurchaseJson) ?? throw new JsonException();
        }
        catch (JsonException error) { throw new OrderPriceCorrectionException("IQC_REQUEST_INVALID", 400, error); }
        throw new OrderPriceCorrectionException("IQC_REQUEST_INVALID", 400);

        static bool Normalized(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Object => value.EnumerateObject().All(p => p.Name.IsNormalized(NormalizationForm.FormC) && Normalized(p.Value)),
            JsonValueKind.Array => value.EnumerateArray().All(Normalized),
            JsonValueKind.String => value.GetString()!.IsNormalized(NormalizationForm.FormC),
            _ => true
        };
    }

    private Guid PurchaseKey()
    {
        var keys = Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !Guid.TryParseExact(keys[0], "D", out var key) || key == Guid.Empty || key.ToString("D") != keys[0])
            throw new OrderPriceCorrectionException("IQC_REQUEST_KEY_REQUIRED", 400);
        return key;
    }

    private string? PurchaseTag() => Request.Headers.IfMatch is { Count: 1 } tags ? tags[0] : null;

    private async Task<IActionResult> PurchaseResult(Func<Task<IActionResult>> work)
    {
        try { return await work(); }
        catch (OrderPriceCorrectionException error) { return PurchaseError(error.Status, error.Message); }
        catch (ScopeAuthorizationExceptionV1 error) { return PurchaseError(error.Status, error.Message); }
        catch (CurrentPermissionUnavailableException) { return PurchaseError(503, "AUTHORITY_FENCE_UNAVAILABLE"); }
    }

    private IActionResult PurchaseError(int status, string code) => status is 403 or 404
        ? NotFound(new { code = "NOT_FOUND_OR_NOT_VISIBLE" })
        : StatusCode(status, new { code });
}
