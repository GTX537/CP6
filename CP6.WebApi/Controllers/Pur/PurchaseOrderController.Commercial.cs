using System.Data.Common;
using System.Diagnostics;
using System.Text;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.WebApi.Controllers.Pur;

public partial class PurchaseOrderController
{
    private PurchaseOrderCommercialOwner Commercial => HttpContext.RequestServices.GetRequiredService<PurchaseOrderCommercialOwner>();

    [HttpGet("v1/options")]
    public Task<IActionResult> CommercialOptions(CancellationToken ct) => Respond(async () => new JsonResult(await Commercial.Options(ct)), ct);

    [HttpGet("v1/orders/{id}")]
    public Task<IActionResult> CommercialOrder(string id, CancellationToken ct) =>
        Respond(async () => new JsonResult(await Commercial.Order(RfqCommercialWire.Id(id), ct)), ct);

    [HttpGet("v1/commands/{id}")]
    public Task<IActionResult> CommercialOriginal(string id, CancellationToken ct) =>
        Respond(async () => Body(await Commercial.Original(RfqCommercialWire.Id(id), ct)), ct);

    [HttpGet("v1/creation-results/{id}")]
    public Task<IActionResult> CommercialCreationResult(string id, CancellationToken ct) =>
        Respond(async () => new JsonResult(await Commercial.CreationResult(RfqCommercialWire.Id(id), ct)), ct);

    [HttpGet("v1/preparations/{id}")]
    public Task<IActionResult> CommercialPreparation(string id, CancellationToken ct) =>
        Respond(async () => new JsonResult(await Commercial.Preparation(RfqCommercialWire.Id(id), ct)), ct);

    [HttpPost("v1/preparations"), RequestSizeLimit(2097152)]
    public Task<IActionResult> CreateCommercialPreparation(CancellationToken ct) => Command("preparation.create", null, "preparations", ct);

    [HttpPatch("v1/preparations/{id}"), RequestSizeLimit(2097152)]
    public Task<IActionResult> EditCommercialPreparation(string id, CancellationToken ct) => Command("preparation.edit", id, $"preparations/{id}", ct);

    [HttpPost("v1/preparations/{id}/validate"), RequestSizeLimit(2097152)]
    public Task<IActionResult> ValidateCommercialPreparation(string id, CancellationToken ct) => Command("preparation.validate", id, $"preparations/{id}/validate", ct);

    [HttpPost("v1/groups/{id}/revoke-before-execution"), RequestSizeLimit(2097152)]
    public Task<IActionResult> RevokeUnexecutedGroup(string id, CancellationToken ct) =>
        Command("creation.revoke", id, $"groups/{id}/revoke-before-execution", ct);

    [HttpPost("v1/groups/{id}/create-order"), RequestSizeLimit(2097152)]
    public Task<IActionResult> CreateFromGroup(string id, CancellationToken ct) =>
        Command("create.execute", id, $"groups/{id}/create-order", ct);

    [HttpPost("v1/preparations/{id}/create-order"), RequestSizeLimit(2097152)]
    public Task<IActionResult> CreateFromAuthorizedPreparation(string id, CancellationToken ct) =>
        Command("create.execute", id, $"preparations/{id}/create-order", ct);

    [HttpPost("v1/approvals"), RequestSizeLimit(2097152)]
    public Task<IActionResult> SubmitCommercialApproval(CancellationToken ct) => Command("approval.submit", null, "approvals", ct);

    [HttpPost("v1/orders/{id}/revisions/{revisionId}/release"), RequestSizeLimit(2097152)]
    public Task<IActionResult> ReleaseCommercialOrder(string id, string revisionId, CancellationToken ct) =>
        Command("release", id, $"orders/{id}/revisions/{revisionId}/release", ct);

    [HttpPost("v1/orders/{id}/acknowledgements"), RequestSizeLimit(2097152)]
    public Task<IActionResult> RecordSupplierResponse(string id, CancellationToken ct) =>
        Command("confirmation.record", id, $"orders/{id}/acknowledgements", ct);

    [HttpPost("v1/orders/{id}/confirmations"), RequestSizeLimit(2097152)]
    public Task<IActionResult> ConfirmSchedules(string id, CancellationToken ct) =>
        Command("confirmation.apply", id, $"orders/{id}/confirmations", ct);

    [HttpPost("v1/commands/{id}/fence-unobserved"), RequestSizeLimit(2097152)]
    public Task<IActionResult> FenceCommercialCommand(string id, CancellationToken ct) =>
        Command("command.fence", id, $"commands/{id}/fence-unobserved", ct);

    private Task<IActionResult> Command(string action, string? id, string path, CancellationToken ct) => Respond(async () =>
    {
        var values = Request.Headers["Idempotency-Key"];
        if (values.Count != 1) throw new OrderPriceCorrectionException("PO_COMMAND_KEY_REQUIRED", 400);
        var key = RfqCommercialWire.Id(values[0]!);
        Guid? target = id == null ? null : RfqCommercialWire.Id(id);
        using var stream = new MemoryStream();
        await Request.Body.CopyToAsync(stream, ct);
        var result = action == "command.fence" ? await Commercial.Fence(target!.Value, key, stream.ToArray(), ct)
            : await Commercial.Write(action, target, "/api/pur/po/v1/" + path, key, stream.ToArray(), ct);
        return Body(result);
    }, ct);

    private static ContentResult Body(RfqReply reply) => new()
    {
        StatusCode = reply.Status,
        ContentType = "application/json; charset=utf-8",
        Content = Encoding.UTF8.GetString(reply.Body)
    };

    private async Task<IActionResult> Respond(Func<Task<IActionResult>> run, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var started = Stopwatch.GetTimestamp();
        try { return await run(); }
        catch (Exception e) when (e is OrderPriceCorrectionException { Status: 403 or 404 } or IamAdministrationExceptionV1 { Status: 403 or 404 })
        {
            var remaining = TimeSpan.FromMilliseconds(250) - Stopwatch.GetElapsedTime(started);
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining, ct);
            return new ContentResult
            {
                StatusCode = 404,
                ContentType = "application/json; charset=utf-8",
                Content = "{\"code\":\"PO_NOT_FOUND\",\"message\":\"当前范围内未找到原件。\"}"
            };
        }
        catch (OrderPriceCorrectionException e) { return Failure(e.Status, e.Message); }
        catch (IamAdministrationExceptionV1 e) { return Failure(e.Status, e.Message); }
        catch (CurrentPermissionUnavailableException) { return Failure(503, "AUTHORITY_FENCE_UNAVAILABLE"); }
        catch (PostgresException e) when (e.SqlState == "P0001" && e.MessageText == "PO_AUTHORITY_EXPIRED") { return Failure(503, "TECHNICAL_RETRY"); }
        catch (Exception e) when (e is DbException or DbUpdateException) { return Failure(503, "PO_OWNER_UNAVAILABLE"); }
    }

    private static JsonResult Failure(int status, string code) => new(new
    {
        code,
        message = code=="PR_SHARE_SUPERSEDED" ? "申请已拆分或合并，请改用新申请" : status switch
        {
            400 => "请核对订单字段和原命令键。",
            401 => "请重新验证身份。",
            409 => "原命令、单据或来源版本已变化。",
            422 => "请核对来源、商业条件及供应商凭证。",
            _ => "当前无法确认操作结果。"
        }
    })
    { StatusCode = status };
}
