using CP6.Core.Services.Wms;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

[ApiController, Authorize, OrderOwnerResult, Route("api/wms/specials/v1/automation/sensors")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TelemetryController(TelemetryOwnerV1 owner) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Sensors(string mode, CancellationToken ct) =>
        Ok(new { code = 0, data = await owner.SensorsAsync(mode, ct) });

    [HttpGet("{stream:guid}/readings")]
    public async Task<IActionResult> Readings(Guid stream, Guid? cut, int? offset, int? limit, DateTimeOffset? from,
        DateTimeOffset? to, string? quality, string? policy, CancellationToken ct) =>
        Ok(new { code = 0, data = await owner.HistoryAsync(stream, cut, offset ?? 0, limit ?? 200, from, to, quality, policy, ct) });

    [HttpGet("{stream:guid}/operations/{operation:guid}")]
    public async Task<IActionResult> Operation(Guid stream, Guid operation, CancellationToken ct) =>
        Ok(new { code = 0, data = await owner.ResultAsync(stream, operation, ct) });

    [HttpPost("{stream:guid}/alarms/{alarm:guid}/ack"), RequestSizeLimit(4096)]
    public Task<IActionResult> Ack(Guid stream, Guid alarm, TelemetryReasonV1 body, CancellationToken ct) =>
        Decide(stream, alarm, "ACK", body, ct);

    [HttpPost("{stream:guid}/alarms/{alarm:guid}/close"), RequestSizeLimit(4096)]
    public Task<IActionResult> Close(Guid stream, Guid alarm, TelemetryReasonV1 body, CancellationToken ct) =>
        Decide(stream, alarm, "CLOSE", body, ct);

    private async Task<IActionResult> Decide(Guid stream, Guid alarm, string action, TelemetryReasonV1 body, CancellationToken ct)
    {
        var tag = Request.Headers.IfMatch;
        var request = new TelemetryDecisionV1(body.OperationId, stream, alarm, action,
            tag.Count == 1 ? tag.ToString() : "", body.Reason);
        return Ok(new { code = 0, data = await owner.DecideAsync(request, ct) });
    }
}
