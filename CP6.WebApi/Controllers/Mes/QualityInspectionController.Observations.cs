using CP6.Core.Auth;
using CP6.Core.Services.Mes;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Mes;

public partial class QualityInspectionController
{
    private const string IpqcTaskRoute = "ipqc/{root:guid}/tasks/{task:guid}";

    [HttpGet(IpqcTaskRoute + "/eligibility")]
    [RequirePermission("mes-quality-inspection", "query", HideDeniedResource = true)]
    public async Task<IActionResult> IpqcEligibility(Guid root, Guid task, string slotId, long revision, DateTimeOffset observedAt,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) =>
        Ok(await owner.EligibilityAsync(root, task, slotId, revision, observedAt, ct));

    [HttpPost(IpqcTaskRoute + "/observations")]
    public async Task<IActionResult> IpqcObserve(Guid root, Guid task, [FromBody] IpqcBatchV1 command,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) => Ok(await owner.ObserveAsync(root, task, command, ct));

    [HttpPost(IpqcTaskRoute + "/observations/{observation:guid}/corrections")]
    public async Task<IActionResult> IpqcCorrect(Guid root, Guid task, Guid observation, [FromBody] IpqcCorrectionV1 command,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) =>
        Ok(await owner.CorrectAsync(root, task, observation, command, ct));

    [HttpPost(IpqcTaskRoute + "/reviews")]
    public async Task<IActionResult> IpqcReview(Guid root, Guid task, [FromBody] IpqcReviewV1 command,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) => Ok(await owner.ReviewAsync(root, task, command, ct));

    [HttpGet(IpqcTaskRoute + "/operations/{kind}/{operation:guid}")]
    [RequirePermission("mes-quality-inspection", "query", HideDeniedResource = true)]
    public async Task<IActionResult> IpqcObservationOriginal(Guid root, Guid task, string kind, Guid operation,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) =>
        Ok(await owner.ObservationOriginalAsync(root, task, kind, operation, ct));

    [HttpGet(IpqcTaskRoute + "/observations/revisions/{revision:long}")]
    [RequirePermission("mes-quality-inspection", "query", HideDeniedResource = true)]
    public async Task<IActionResult> IpqcObservationRevision(Guid root, Guid task, long revision,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) =>
        Ok(await owner.ObservationRevisionAsync(root, task, revision, ct));

    [HttpGet(IpqcTaskRoute + "/operations/{kind}/{operation:guid}/check")]
    [RequirePermission("mes-quality-inspection", "query", HideDeniedResource = true)]
    public async Task<IActionResult> IpqcObservationCheck(Guid root, Guid task, string kind, Guid operation, long expectedRevision,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) =>
        Ok(await owner.CheckObservationAsync(root, task, kind, operation, expectedRevision, ct));
}
