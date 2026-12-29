using System.Text.Json;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

public partial class QcInspectionController
{
    private const string CycleRoute = "purchase/v1/tasks/{task:guid}/cycles";

    [HttpPost(CycleRoute)]
    [RequestSizeLimit(4096)]
    public Task<IActionResult> ActivateCycle([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        JsonElement input, CancellationToken ct) => ReassessmentResult(async () =>
        Ok(await owner.ActivateCycleAsync(PurchaseKey(), task, PurchaseTag(), PurchaseInput<IqcCycleInputV1>(input), ct)));

    [HttpPost(CycleRoute + "/check")]
    [RequestSizeLimit(4096)]
    public Task<IActionResult> CheckCycle([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        JsonElement input, CancellationToken ct) => ReassessmentResult(async () =>
        Ok(await owner.CheckCycleAsync(PurchaseKey(), task, PurchaseTag(), PurchaseInput<IqcCycleInputV1>(input), ct)));
}
