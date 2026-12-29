using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

public partial class QcInspectionController
{
    private const string DispositionRoute = "purchase/v1/tasks/{task:guid}/disposition";

    private const string StockRoute = DispositionRoute + "/stock/{message:guid}";

    [HttpGet(StockRoute)]
    public Task<IActionResult> StockApplication([FromServices] StockIqcApplicationV1 stock, Guid task, Guid message,
        CancellationToken ct) => PurchaseResult(async () => Ok(await stock.ReadAsync(task, message, ct)));

    [HttpPost(StockRoute + "/ingest")]
    [RequestSizeLimit(1024)]
    public Task<IActionResult> IngestStockDecision([FromServices] StockIqcApplicationV1 stock, Guid task, Guid message,
        JsonElement input, CancellationToken ct) => StockCommand(input, message, () => stock.IngestAsync(task, message, ct));

    [HttpPost(StockRoute + "/resume")]
    [RequestSizeLimit(1024)]
    public Task<IActionResult> ResumeStockDecision([FromServices] StockIqcApplicationV1 stock, Guid task, Guid message,
        JsonElement input, CancellationToken ct) => StockCommand(input, message, () => stock.RecoverAsync(task, message, ct));

    private Task<IActionResult> StockCommand(JsonElement input, Guid message,
        Func<Task<CP6.Core.Services.Wms.StockKernel.StockIqcReceiptV1>> apply) => PurchaseResult(async () =>
    {
        if (PurchaseKey() != message || input.ValueKind != JsonValueKind.Object || input.EnumerateObject().Any())
            return BadRequest(new { code = "STOCK_QUALITY_INPUT_INVALID" });
        return Ok(await apply());
    });

    [HttpGet(DispositionRoute)]
    public Task<IActionResult> ReadDisposition([FromServices] IqcInspectionOwnerV1 owner, Guid task, CancellationToken ct) =>
        PurchaseResult(async () =>
        {
            var result = await owner.DispositionAsync(task, ct);
            Response.Headers.ETag = result.Etag;
            return Ok(result);
        });

    [HttpGet(DispositionRoute + "/deliveries/{message:guid}")]
    public Task<IActionResult> ReadDispositionDelivery([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        Guid message, CancellationToken ct) => PurchaseResult(async () =>
    {
        var row = await owner.DeliveryAsync(task, message, ct);
        return File(row.Body, "application/json");
    });

    [HttpGet(DispositionRoute + "/decisions/{decision:guid}/scope-proof")]
    public Task<IActionResult> ReadDispositionScopeProof([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        Guid decision, CancellationToken ct) => PurchaseResult(async () => Ok(await owner.ScopeProofAsync(task, decision, ct)));

    [HttpPost(DispositionRoute + "/packets")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> FreezeDisposition([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input,
        CancellationToken ct) => PurchaseResult(async () => Ok(await owner.FreezeAsync(PurchaseKey(), task,
            PurchaseTag(), PurchaseInput<IqcFreezeInputV1>(input), ct)));

    [HttpPost(DispositionRoute + "/reviews")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> ReviewDisposition([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input,
        CancellationToken ct) => PurchaseResult(async () => Ok(await owner.ReviewPacketAsync(PurchaseKey(), task,
            PurchaseTag(), PurchaseInput<IqcPacketReviewInputV1>(input), ct)));

    [HttpPost(DispositionRoute + "/decisions")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> DecideDisposition([FromServices] IqcInspectionOwnerV1 owner, Guid task, JsonElement input,
        CancellationToken ct) => ReassessmentResult(async () =>
    {
        try { return Ok(await owner.DecideAsync(PurchaseKey(), task, PurchaseTag(), PurchaseInput<IqcDecideInputV1>(input), ct)); }
        catch (OrderPriceCorrectionException e) when (e.Status == 403 && e.Message == "IQC_PROFESSIONAL_AUTHORITY_REVOKED")
        {
            return StatusCode(403, new { code = e.Message });
        }
    });
}
