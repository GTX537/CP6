using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Auth;
using CP6.Core.Services.Space;
using CP6.Space.Application;
using CP6.Space.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Space;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReservePublicationRequest(string PreviewId, string PreviewDigest);

public sealed class PublicationPageQuery
{
    public string? ObjectType { get; init; }
    public string? Action { get; init; }
    public Guid? FloorLogicalId { get; init; }
    public bool BlockingOnly { get; init; }
    public int Limit { get; init; } = 50;
    public string? Cursor { get; init; }
    internal PublicationFilter Filter => new(ObjectType, Action, FloorLogicalId, BlockingOnly, Limit, Cursor);
}

[ApiController]
[Authorize]
[Route("api/space/publications/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SpacePublicationController(SpacePublicationFreezeService service, ISpaceExecutionContext execution,
    IDataProtectionProvider protection) : ControllerBase
{
    private sealed record Ticket(Guid Tenant, Guid Actor, Guid? Organization, SpacePublicationInput Input, string Digest);
    private readonly ITimeLimitedDataProtector protector = protection
        .CreateProtector("CP6.Space.PublicationPreview.v1").ToTimeLimitedDataProtector();

    [HttpPost("previews")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public Task<IActionResult> Preview([FromBody] SpacePublicationInput input, [FromQuery] PublicationPageQuery page,
        CancellationToken ct) => Respond(async () =>
        {
            var preview = await service.PreviewAsync(input, page.Filter, null, ct);
            var ticket = new Ticket(execution.TenantId, execution.ActorId, execution.OrganizationContextId,
                preview.Input, preview.PreviewDigest);
            return preview with { PreviewId = protector.Protect(JsonSerializer.Serialize(ticket), TimeSpan.FromMinutes(15)) };
        });

    [HttpGet("previews/{id}/items")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public Task<IActionResult> Items(string id, [FromQuery] PublicationPageQuery page, CancellationToken ct) =>
        Respond(async () =>
        {
            var ticket = Open(id);
            return (await service.PreviewAsync(ticket.Input, page.Filter, ticket.Digest, ct)) with { PreviewId = id };
        });

    [HttpPost("reservations")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    [RequirePermission("space", "source:publish", HideDeniedResource = true)]
    public Task<IActionResult> Reserve([FromBody] ReservePublicationRequest request, CancellationToken ct) =>
        Respond(async () =>
        {
            var ticket = Open(request.PreviewId);
            if (ticket.Digest != request.PreviewDigest) throw SpacePublicationFreezeService.Stale();
            return await service.ReserveAsync(ticket.Input, ticket.Digest, ct);
        });

    [HttpGet("versions/{versionId:guid}/reservation")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public Task<IActionResult> Reservation(Guid versionId, CancellationToken ct) =>
        Respond(() => service.ReservationAsync(versionId, ct));

    // 原键重放只看当前读权。新增命令的两项写权在服务入口及同一决定事务内分别复核。
    [HttpPost("publications")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public Task<IActionResult> Seal([FromBody] PublicationSealRequest request, CancellationToken ct) =>
        Respond(() =>
        {
            var values = Request.Headers["Idempotency-Key"];
            return service.SealAsync(values.Count == 1 ? values[0]! : "", request, () =>
            {
                var ticket = Open(request.PreviewId);
                if (ticket.Digest != request.PreviewDigest) throw SpacePublicationFreezeService.Stale();
                return ticket.Input;
            }, ct);
        });

    [HttpGet("operations/lookup")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public Task<IActionResult> Lookup([FromQuery] string operationKind, [FromQuery] string targetKey,
        [FromQuery] string operationKey, CancellationToken ct) =>
        operationKind switch
        {
            "SOURCE_DELIVER" => RespondDelivery(() => service.LookupDeliveryAsync(targetKey, operationKey, ct)),
            "SOURCE_DELIVERY_RESUME" => RespondDelivery(() => service.LookupResumeAsync(targetKey, operationKey, ct)),
            _ => Respond(() => service.LookupAsync(operationKind, targetKey, operationKey, ct))
        };

    // 已登记的原请求只需当前读权。新登记在服务内另核两项写权，等待授权不能答复已激活。
    [HttpPost("publications/{id:guid}/deliveries")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public Task<IActionResult> PrepareDelivery(Guid id, [FromBody] PublicationDeliveryRequest request,
        CancellationToken ct) => RespondDelivery(() =>
        {
            var values = Request.Headers["Idempotency-Key"];
            return service.PrepareDeliveryAsync(id, values.Count == 1 ? values[0]! : "", request, ct);
        });

    [HttpGet("deliveries/{id:guid}")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public Task<IActionResult> Delivery(Guid id, CancellationToken ct, [FromQuery] string? view = null) =>
        view == "progress" ? RespondDelivery(() => service.DeliveryProgressAsync(id, ct))
            : RespondDelivery(() => service.DeliveryAsync(id, ct));

    [HttpPost("deliveries/{id:guid}/resume")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public Task<IActionResult> ResumeDelivery(Guid id, [FromBody] PublicationResumeRequest request,
        CancellationToken ct) => RespondDelivery(() =>
        {
            var values = Request.Headers["Idempotency-Key"];
            return service.ResumeDeliveryAsync(id, values.Count == 1 ? values[0]! : "", request, ct);
        });

    private Task<IActionResult> RespondDelivery<T>(Func<Task<T>> operation)
    {
        // 问题详情中间件会清除响应头，原件和拒绝都不得缓存。
        Response.OnStarting(() =>
        {
            Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
        return Respond(operation);
    }

    [HttpGet("publications/{id:guid}")]
    [RequirePermission("space", "model:read", HideDeniedResource = true)]
    public Task<IActionResult> Original(Guid id, CancellationToken ct) => Respond(() => service.OriginalAsync(id, ct));

    private Ticket Open(string id)
    {
        try
        {
            var ticket = JsonSerializer.Deserialize<Ticket>(protector.Unprotect(id));
            if (ticket == null || ticket.Tenant != execution.TenantId)
                throw new SpaceProblemException("RESOURCE_NOT_FOUND", 404, "找不到该预览。");
            if (ticket.Actor != execution.ActorId || ticket.Organization != execution.OrganizationContextId)
                throw SpacePublicationFreezeService.Stale();
            return ticket;
        }
        catch (Exception error) when (error is CryptographicException or JsonException)
        {
            throw SpacePublicationFreezeService.Stale();
        }
    }

    private async Task<IActionResult> Respond<T>(Func<Task<T>> operation)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await operation();
            if (result is PublicationSealResponse seal)
                return StatusCode(seal.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK, seal.Result);
            if (result is PublicationDeliveryResult { NewlyQueued: true })
                return StatusCode(StatusCodes.Status202Accepted, result);
            return Ok(result);
        }
        catch (SpaceProblemException error) when (error.StatusCode == 404)
        {
            return new ObjectResult(new { code = 404, message = "RESOURCE_NOT_FOUND" }) { StatusCode = 404 };
        }
    }
}
