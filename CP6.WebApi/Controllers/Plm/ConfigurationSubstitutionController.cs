using CP6.Core.Services.Plm;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Plm;

[ApiController, Authorize, Route("api/configuration-substitutions/owner-v1"), OrderOwnerResult]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ConfigurationSubstitutionController(ConfigurationSubstitutionService owner) : ControllerBase
{
    [HttpGet("scope")]
    public async Task<IActionResult> Scope(CancellationToken ct) => Result(await owner.ScopeAsync(ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Read(Guid id, [FromQuery] string? version, CancellationToken ct)
    {
        var catalogue = await owner.ReadAsync(id, version, ct);
        Response.Headers.ETag = catalogue.Tag;
        return Result(catalogue);
    }

    [HttpPost("publications"), RequestSizeLimit(2097152)]
    public async Task<IActionResult> Publish(SubstitutionPublicationV1 command, CancellationToken ct) =>
        Result(await owner.PublishAsync(command, ct));

    [HttpPost("resolutions"), RequestSizeLimit(2097152)]
    public async Task<IActionResult> Resolve(SubstitutionResolveV1 query, CancellationToken ct) =>
        Result(await owner.ResolveAsync(query, ct));

    [HttpGet("{id:guid}/operations/{operation:guid}")]
    public async Task<IActionResult> Operation(Guid id, Guid operation, CancellationToken ct) =>
        Result(await owner.OperationAsync(id, operation, ct));

    [HttpPost("{id:guid}/operations/{operation:guid}/close")]
    public async Task<IActionResult> Close(Guid id, Guid operation, SubstitutionCloseV1 command, CancellationToken ct) =>
        Result(await owner.CloseAsync(id, operation, command, ct));

    private IActionResult Result<T>(T value) => Ok(new { code = 0, data = value });
}
