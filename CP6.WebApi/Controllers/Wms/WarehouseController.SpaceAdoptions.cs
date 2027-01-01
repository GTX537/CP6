using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class SpaceAdoptionNoStoreAttribute : Attribute;

public partial class WarehouseController
{
    private const string AdoptionRoute = "{warehouse:guid}/space-adoptions-v1";
    private const string NonReceiptRoute = AdoptionRoute + "/non-receipts";

    [HttpPost(NonReceiptRoute), SpaceAdoptionNoStore, RequestSizeLimit(16384)]
    public async Task<IActionResult> CertifyNonReceipt(Guid warehouse, SpaceNonReceiptCommandV1 command,
        [FromServices] SpaceTargetAdoptionService service, CancellationToken ct) =>
        Ok(new { code = 0, data = await service.CertifyAsync(warehouse, NonReceiptRequest(command), ct) });

    [HttpPost(NonReceiptRoute + "/resolve"), SpaceAdoptionNoStore, RequestSizeLimit(16384)]
    public async Task<IActionResult> ResolveNonReceipt(Guid warehouse, SpaceNonReceiptCommandV1 command,
        [FromServices] SpaceTargetAdoptionService service, CancellationToken ct) =>
        Ok(new { code = 0, data = await service.ResolveNonReceiptAsync(warehouse, NonReceiptRequest(command), ct) });

    [HttpGet(NonReceiptRoute + "/{operation:guid}"), SpaceAdoptionNoStore]
    public async Task<IActionResult> NonReceipt(Guid warehouse, Guid operation,
        [FromServices] SpaceTargetAdoptionService service, CancellationToken ct) =>
        Ok(new { code = 0, data = await service.NonReceiptAsync(warehouse, operation, ct) });

    private SpaceNonReceiptCommandV1 NonReceiptRequest(SpaceNonReceiptCommandV1 command)
    {
        var header = AdoptionHeaders(Guid.Empty);
        if (command == null || header.OperationId == Guid.Empty || header.OperationId != command.OperationId)
            throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("SPACE_ADOPTION_INVALID", 400);
        return command;
    }

    [HttpGet(AdoptionRoute), SpaceAdoptionNoStore]
    public async Task<IActionResult> AdoptionInbox(Guid warehouse, [FromServices] SpaceTargetAdoptionService service,
        [FromQuery] int page = 1, CancellationToken ct = default) =>
        Ok(new { code = 0, data = new { warehouseId = warehouse, page, ids = await service.ListAsync(warehouse, page, ct) } });

    [HttpGet(AdoptionRoute + "/{canonical:guid}/precheck"), SpaceAdoptionNoStore]
    public async Task<IActionResult> PrecheckSpaceAdoption(Guid warehouse, Guid canonical,
        [FromServices] SpaceTargetAdoptionService service, CancellationToken ct) =>
        Ok(new { code = 0, data = await service.PrecheckAsync(warehouse, canonical, ct) });

    [HttpPost(AdoptionRoute + "/{canonical:guid}/commands"), SpaceAdoptionNoStore, RequestSizeLimit(16384)]
    public async Task<IActionResult> SpaceAdoptionCommand(Guid warehouse, Guid canonical, SpaceAdoptionCommandV1 command,
        [FromServices] SpaceTargetAdoptionService service, CancellationToken ct) =>
        Ok(new { code = 0, data = await service.CommandAsync(warehouse, command, ct, AdoptionHeaders(canonical)) });

    [HttpPost(AdoptionRoute + "/{canonical:guid}/resolve"), SpaceAdoptionNoStore, RequestSizeLimit(16384)]
    public async Task<IActionResult> ResolveSpaceAdoption(Guid warehouse, Guid canonical, SpaceAdoptionCommandV1 command,
        [FromServices] SpaceTargetAdoptionService service, CancellationToken ct) =>
        Ok(new { code = 0, data = await service.ResolveAsync(warehouse, command, AdoptionHeaders(canonical), ct) });

    private SpaceAdoptionHeadersV1 AdoptionHeaders(Guid canonical)
    {
        var keys = Request.Headers["Idempotency-Key"];
        var operation = keys.Count == 1 && Guid.TryParseExact(keys[0], "D", out var id) ? id : Guid.Empty;
        var tags = Request.Headers.IfMatch;
        return new(canonical, operation, tags.Count switch { 0 => null, 1 => tags[0], _ => "" });
    }

    [HttpGet(AdoptionRoute + "/operations/{operation:guid}"), SpaceAdoptionNoStore]
    public async Task<IActionResult> SpaceAdoptionOperation(Guid warehouse, Guid operation,
        [FromServices] SpaceTargetAdoptionService service, CancellationToken ct) =>
        Ok(new { code = 0, data = await service.OperationAsync(warehouse, operation, ct) });
}
