using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Auth;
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
        try { return Ok(await operation()); }
        catch (SpaceProblemException error) when (error.StatusCode == 404)
        {
            return new ObjectResult(new { code = 404, message = "RESOURCE_NOT_FOUND" }) { StatusCode = 404 };
        }
    }
}
