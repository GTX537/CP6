using System.Text.Json;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

public partial class QcInspectionController
{
    private const string DispositionRoute = "purchase/v1/tasks/{task:guid}/disposition";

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
        CancellationToken ct) => PurchaseResult(async () => Ok(await owner.DecideAsync(PurchaseKey(), task,
            PurchaseTag(), PurchaseInput<IqcDecideInputV1>(input), ct)));
}
