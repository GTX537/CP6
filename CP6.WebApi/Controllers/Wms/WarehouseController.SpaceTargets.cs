using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

public partial class WarehouseController
{
    [HttpGet("{warehouse:guid}/space-targets-v1")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> SpaceTargets(Guid warehouse, [FromServices] SpaceTargetDefinitionService owner,
        [FromQuery] int page = 1, CancellationToken ct = default) =>
        Ok(new { code = 0, data = await owner.ListAsync(warehouse, page, ct) });

    [HttpGet("{warehouse:guid}/space-targets-v1/{target:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> SpaceTarget(Guid warehouse, Guid target, [FromServices] SpaceTargetDefinitionService owner,
        [FromQuery] long? version, CancellationToken ct) =>
        Ok(new { code = 0, data = await owner.ReadAsync(warehouse, target, version, ct) });

    [HttpPost("{warehouse:guid}/space-targets-v1/{target:guid}")]
    [RequestSizeLimit(2097152)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> PublishSpaceTarget(Guid warehouse, Guid target, SpaceTargetPublishV1 request,
        [FromServices] SpaceTargetDefinitionService owner, CancellationToken ct) =>
        Ok(new { code = 0, data = await owner.PublishAsync(warehouse, target, request, ct) });

    [HttpPost("{warehouse:guid}/space-targets-v1/{target:guid}/prechecks")]
    [RequestSizeLimit(2097152)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CreateSpaceTargetPrecheck(Guid warehouse, Guid target, SpaceTargetPrecheckCommandV1 request,
        [FromServices] SpaceTargetDefinitionService owner, CancellationToken ct) =>
        Ok(new { code = 0, data = await owner.CheckAsync(warehouse, target, request, ct) });

    [HttpGet("{warehouse:guid}/space-targets-v1/{target:guid}/prechecks/{operation:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> SpaceTargetPrecheck(Guid warehouse, Guid target, Guid operation,
        [FromServices] SpaceTargetDefinitionService owner, CancellationToken ct) =>
        Ok(new { code = 0, data = await owner.CurrentPrecheckAsync(warehouse, target, operation, ct) });

    [HttpGet("{warehouse:guid}/space-targets-v1/operations/{operation:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> SpaceTargetOperation(Guid warehouse, Guid operation,
        [FromServices] SpaceTargetDefinitionService owner, CancellationToken ct) =>
        Ok(new { code = 0, data = await owner.OperationAsync(warehouse, operation, ct) });
}
