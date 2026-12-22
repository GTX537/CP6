using CP6.Core.Auth;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Plm;

[ApiController, Authorize, Route("api/technical-releases/owner-v1"), OrderOwnerResult]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TechnicalReleaseDeliveryController(TechnicalReleaseDeliveryService owner, TechnicalDeliveryWorkerV1 worker) : ControllerBase
{
    private IActionResult Data(object value) => Ok(new { code = 0, data = value });

    [HttpPost("revisions"), RequestSizeLimit(262144)]
    [RequirePermission("plm-release-use", "query", HideDeniedResource = true)]
    public async Task<IActionResult> Issue(TechnicalReleaseCommandV1 command, CancellationToken ct) =>
        Data(await owner.IssueAsync(command, ct));

    [HttpGet("{release:guid}/revisions/{revision:int}")]
    [RequirePermission("plm-release-use", "query", HideDeniedResource = true)]
    public async Task<IActionResult> Read(Guid release, int revision, CancellationToken ct) =>
        Data(await owner.ReadAsync(release, revision, ct));

    [HttpGet("{release:guid}/operations/{operation:guid}")]
    [RequirePermission("plm-release-use", "query", HideDeniedResource = true)]
    public async Task<IActionResult> Original(Guid release, Guid operation, CancellationToken ct) =>
        Data(await owner.OriginalAsync(release, operation, ct));

    [HttpPost("attempts"), RequestSizeLimit(4096)]
    [RequirePermission("plm-release-use", "query", HideDeniedResource = true)]
    public async Task<IActionResult> Deliver(TechnicalAttemptCommandV1 command, CancellationToken ct) =>
        Data(await worker.RunAsync(command, ct));

    [HttpGet("{release:guid}/revisions/{revision:int}/attempts/{operation:guid}")]
    [RequirePermission("plm-release-use", "query", HideDeniedResource = true)]
    public async Task<IActionResult> Attempt(Guid release, int revision, Guid operation, CancellationToken ct) =>
        Data(await owner.AttemptAsync(release, revision, operation, ct));
}
