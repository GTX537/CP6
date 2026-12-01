using CP6.Core.Auth;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Plm;

[ApiController, Authorize, Route("api/release-reservations/owner-v1"), OrderOwnerResult, RequirementSetReviewAvailability]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequirePermission("plm-release-use", "query")]
public sealed class ReleaseReservationController(ReleaseReservationService owner) : ControllerBase
{
    private IActionResult Data(object value) => Ok(new { code = 0, data = value });

    [HttpGet("original")]
    public async Task<IActionResult> Original([FromQuery] string executionRequestKey, [FromQuery] Guid reservedRoot,
        [FromQuery] string requestDigest, CancellationToken ct)
    {
        try
        {
            return Data(await owner.ReadAsync(new ExecutionIntentIdentity(executionRequestKey, reservedRoot, requestDigest), ct));
        }
        catch (OrderPriceCorrectionException error) when (error.Status == StatusCodes.Status409Conflict
            && error.Message == "EXECUTION_INTENT_NOT_OBSERVED")
        {
            throw new OrderPriceCorrectionException(error.Message, StatusCodes.Status404NotFound, error);
        }
    }

    private async Task<byte[]> Input(CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    [HttpPost("check"), Consumes("application/json"), RequestSizeLimit(32768)]
    public async Task<IActionResult> Check(CancellationToken ct) => Data(await owner.ReserveAsync(await Input(ct), ct, preview: true));

    [HttpPost("bind"), Consumes("application/json"), RequestSizeLimit(32768)]
    public async Task<IActionResult> Bind(CancellationToken ct) => Data(await owner.BindAsync(await Input(ct), ct));

    [HttpPost("reserve"), Consumes("application/json"), RequestSizeLimit(32768)]
    public async Task<IActionResult> Register(CancellationToken ct) => Data(await owner.ReserveAsync(await Input(ct), ct));

    [HttpPost("close"), RequestSizeLimit(2048)]
    public async Task<IActionResult> Close([FromBody] ReleaseReservationExpected expected, CancellationToken ct) =>
        Data(await owner.CloseAsync(expected, ct));
}
