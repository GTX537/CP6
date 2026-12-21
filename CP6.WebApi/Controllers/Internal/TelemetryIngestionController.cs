using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Internal;

// 由专用服务方案鉴权，禁止用普通用户会话解析租户或投递读数。
[ApiController, AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), OrderOwnerResult]
[Route("api/wms/specials/v1/automation/ingest/readings-batches")]
public sealed class TelemetryIngestionController : ControllerBase
{
    [HttpPost, RequestSizeLimit(2097152)]
    public Task<IActionResult> Ingest(TelemetryBatchV1 input, CancellationToken ct) =>
        Run(owner => owner.IngestAsync(input, ct), ct);

    [HttpGet("{stream:guid}/{operation:guid}")]
    public Task<IActionResult> Original(Guid stream, Guid operation, CancellationToken ct) =>
        Run(owner => owner.BatchResultAsync(stream, operation, ct), ct);

    private async Task<IActionResult> Run(Func<TelemetryOwnerV1, Task<TelemetryBatchResultV1>> body, CancellationToken ct)
    {
        try
        {
            var services = HttpContext.RequestServices;
            await services.GetRequiredService<TelemetryAuthorityV1>().Bind(HttpContext, ct);
            if (Request.Query.Count != 0) return BadRequest(new { code = 400, message = "TELEMETRY_SHAPE" });
            return Ok(new { code = 0, data = await body(services.GetRequiredService<TelemetryOwnerV1>()) });
        }
        catch (ScopeAuthorizationExceptionV1 e)
        {
            return e.Status == 503 ? StatusCode(503, new { code = 503, message = "TELEMETRY_UNAVAILABLE" })
                : NotFound(new { code = 404, message = "TELEMETRY_NOT_FOUND" });
        }
    }
}
