using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Plm;

[ApiController, Authorize, Route("api/engineering-deviations/owner-v1"), OrderOwnerResult, RequirementSetReviewAvailability]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class EngineeringDeviationPolicyController(EngineeringDeviationPolicyService owner) : ControllerBase
{
    private IActionResult Data(object value) => Ok(new { code = 0, data = value });

    [HttpGet("scope")]
    public async Task<IActionResult> Scope(CancellationToken ct) => Data(await owner.Session(ct));

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int page = 1, CancellationToken ct = default) => Data(await owner.List(page, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Read(Guid id, [FromQuery] int? version, CancellationToken ct) => Data(await owner.Read(id, version, ct));

    [HttpPost("{id:guid}/applicability"), RequestSizeLimit(8192)]
    public async Task<IActionResult> Applicability(Guid id, [FromBody] DeviationScope scope, CancellationToken ct) =>
        Data(await owner.Applicability(id, scope, ct));

    [HttpPost("commands"), RequestSizeLimit(32768)]
    public async Task<IActionResult> Command([FromBody] DeviationCommand command, CancellationToken ct) => Data(await owner.Command(command, ct));

    [HttpGet("operations/{id:guid}")]
    public async Task<IActionResult> Operation(Guid id, CancellationToken ct) => Data(await owner.Operation(id, null, ct));

    [HttpPost("operations/{id:guid}/close")]
    public async Task<IActionResult> Close(Guid id, [FromBody] DeviationClose close, CancellationToken ct) => Data(await owner.Operation(id, close, ct));
}
