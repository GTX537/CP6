using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Space;

public partial class SpaceMasterController
{
    private const string SourcePath = "site/{site:guid}/source-identities-v1";

    [HttpGet(SourcePath)]
    [OrderOwnerResult]
    public async Task<IActionResult> SourceIdentities(Guid site, [FromServices] CP6Context db,
        [FromServices] OperationsOwnerV1 owner, [FromServices] SpaceTargetDefinitionService targets,
        [FromQuery] int page = 1, CancellationToken ct = default) =>
        Ok2(await new SpaceSourceIdentityService(db, owner, targets).ListAsync(site, page, ct));

    [HttpGet(SourcePath + "/{source:guid}/revisions/{revision}")]
    [OrderOwnerResult]
    public async Task<IActionResult> SourceRevision(Guid site, Guid source, string revision, [FromServices] CP6Context db,
        [FromServices] OperationsOwnerV1 owner, [FromServices] SpaceTargetDefinitionService targets, CancellationToken ct) =>
        Ok2(await new SpaceSourceIdentityService(db, owner, targets).RevisionAsync(site, source, revision, ct));

    [HttpGet(SourcePath + "/{source:guid}/operations/{operation:guid}")]
    [OrderOwnerResult]
    public async Task<IActionResult> SourceOriginal(Guid site, Guid source, Guid operation, [FromServices] CP6Context db,
        [FromServices] OperationsOwnerV1 owner, [FromServices] SpaceTargetDefinitionService targets, CancellationToken ct) =>
        Ok2(await new SpaceSourceIdentityService(db, owner, targets).OriginalAsync(site, source, operation, ct));
}
