using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Plm;

[ApiController, Authorize, Route("api/release-use/owner-v1"), OrderOwnerResult, RequirementSetReviewAvailability]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReleaseUseAuthorizationController(ReleaseUseAuthorizationService owner) : ControllerBase
{
    private IActionResult Data(object value) => Ok(new { code = 0, data = value });

    [HttpGet("scope")]
    public async Task<IActionResult> Session(CancellationToken ct) => Data(await owner.Session(ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Read(Guid id, [FromQuery] int? version, CancellationToken ct) =>
        Data(await owner.Read(id,version,ct));

    [HttpGet("authorizations/{id:guid}")]
    public async Task<IActionResult> Authorization(Guid id, [FromQuery] int version, CancellationToken ct) =>
        Data(await owner.Authorization(id,version,ct));

    [HttpPost("commands"), RequestSizeLimit(32768)]
    public async Task<IActionResult> Command([FromBody] ReleaseUseCommand command, CancellationToken ct) =>
        Data(await owner.Command(command,ct));

    [HttpGet("operations/{id:guid}")]
    public async Task<IActionResult> Original(Guid id, CancellationToken ct) => Data(await owner.Operation(id,ct));

    [HttpPost("operations/{id:guid}/close"), RequestSizeLimit(2048)]
    public async Task<IActionResult> Close(Guid id, [FromBody] ReleaseUseClose close, CancellationToken ct) =>
        Data(await owner.Operation(id,ct,close));

    [HttpPost("{id:guid}/check"), RequestSizeLimit(32768)]
    public async Task<IActionResult> Check(Guid id, [FromBody] ReleaseUseCheck scope, CancellationToken ct) =>
        Data(await owner.Check(id,scope,ct));
}
