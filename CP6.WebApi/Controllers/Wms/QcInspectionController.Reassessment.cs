using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

public partial class QcInspectionController
{
    private const string ReassessmentRoute = "purchase/v1/tasks/{task:guid}/reassessments";

    [HttpGet(ReassessmentRoute + "/options")]
    public Task<IActionResult> ReassessmentOptions([FromServices] IqcInspectionOwnerV1 owner, Guid task, CancellationToken ct) =>
        ReassessmentResult(async () =>
        {
            var result = await owner.ReassessmentOptionsAsync(task, ct);
            Response.Headers.ETag = result.Etag;
            return Ok(result);
        });

    [HttpGet(ReassessmentRoute + "/versions/{revision:long}")]
    public Task<IActionResult> ReadReassessment([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        long revision, CancellationToken ct) => ReassessmentResult(async () =>
    {
        var version = await owner.ReadReassessmentAsync(task, revision, ct);
        Response.Headers.ETag = version.Receipt.Etag;
        return Ok(version);
    });

    [HttpGet("purchase/v1/reassessments/operations/{key:guid}")]
    public Task<IActionResult> QueryReassessment([FromServices] IqcInspectionOwnerV1 owner, Guid key,
        CancellationToken ct) => ReassessmentResult(async () => Ok(await owner.QueryReassessmentAsync(key, ct)));

    [HttpPost(ReassessmentRoute + "/check/{state}")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> CheckReassessment([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        string state, JsonElement input, CancellationToken ct) => ReassessmentResult(async () =>
        Ok(await owner.CheckReassessmentAsync(state, PurchaseKey(), task, PurchaseTag(),
            PurchaseInput<IqcReassessmentInputV1>(input), ct)));

    [HttpPost(ReassessmentRoute + "/drafts")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> DraftReassessment([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        JsonElement input, CancellationToken ct) => WriteReassessment(task, input, owner.DraftReassessmentAsync, ct);

    [HttpPost(ReassessmentRoute + "/validations")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> ValidateReassessment([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        JsonElement input, CancellationToken ct) => WriteReassessment(task, input, owner.ValidateReassessmentAsync, ct);

    [HttpPost(ReassessmentRoute + "/freezes")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> FreezeReassessment([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        JsonElement input, CancellationToken ct) => WriteReassessment(task, input, owner.FreezeReassessmentAsync, ct);

    [HttpPost(ReassessmentRoute + "/approvals")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<IActionResult> ApproveReassessment([FromServices] IqcInspectionOwnerV1 owner, Guid task,
        JsonElement input, CancellationToken ct) => WriteReassessment(task, input, owner.ApproveReassessmentAsync, ct);

    private Task<IActionResult> WriteReassessment(Guid task, JsonElement body,
        Func<Guid, Guid, string?, IqcReassessmentInputV1, CancellationToken, Task<IqcReassessmentReceiptV1>> write,
        CancellationToken ct) => ReassessmentResult(async () =>
    {
        var receipt = await write(PurchaseKey(), task, PurchaseTag(), PurchaseInput<IqcReassessmentInputV1>(body), ct);
        Response.Headers.ETag = receipt.Etag;
        return Ok(receipt);
    });

    private Task<IActionResult> ReassessmentResult(Func<Task<IActionResult>> work)
    {
        Response.Headers.CacheControl = "no-store";
        return PurchaseResult(async () =>
        {
            try { return await work(); }
            catch (OrderPriceCorrectionException error) when (error.Status == 422 && IqcRetestIssueV1.From(error) is { } issue)
            {
                return StatusCode(422, new { code = error.Message, memberId = issue.MemberId, message = issue.Message });
            }
        });
    }
}
