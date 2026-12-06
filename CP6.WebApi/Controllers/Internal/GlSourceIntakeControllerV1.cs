using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.WebApi.Controllers.Internal;

/// <summary>GL 使用独立的来源客户端登记，认证沿用现有 Main 服务身份。</summary>
public sealed class GlSourceIntakeOptionsV1
{
    public bool Enabled { get; set; }
    public string Version { get; set; } = "";
    public Guid EnvironmentId { get; set; }
    public string Mode { get; set; } = "REAL";
    public List<GlSourceClientV1> Clients { get; set; } = [];
}

public sealed class GlSourceClientV1
{
    public string ClientId { get; set; } = "";
    public Guid TenantId { get; set; }
    public Guid PrincipalId { get; set; }
    public string SourceOwner { get; set; } = "";
    public string LegalEntityKey { get; set; } = "";
    public string LedgerKey { get; set; } = "";
    public bool CanSubmit { get; set; }
}

public sealed class GlSourceClientRegistryV1
{
    internal ApprovalIntakeRegistryV2 Identity { get; }
    internal IReadOnlyDictionary<string, GlSourceProducerV1> Producers { get; }

    public GlSourceClientRegistryV1(GlSourceIntakeOptionsV1 options, CrmOidcOptions oidc, bool development)
    {
        if (options.Enabled && options.Clients.Any(client => !GlSourceWireV1.Key(client.LegalEntityKey)
            || !GlSourceWireV1.Key(client.LedgerKey) || client.SourceOwner is not
                ("Finance Inventory" or "Finance Costing" or "Finance AP" or "Finance AR")))
            throw new InvalidOperationException("GL 来源客户端登记无效。");
        Identity = new(new ApprovalIntakeOptionsV2
        {
            Enabled = options.Enabled,
            Version = options.Version,
            EnvironmentId = options.EnvironmentId,
            EvidenceMode = options.Mode,
            Clients = options.Clients.Select(client => new ApprovalIntakeClientV2
            {
                ClientId = client.ClientId, TenantId = client.TenantId, PrincipalId = client.PrincipalId,
                CanSubmit = client.CanSubmit,
            }).ToList(),
        }, oidc, development);
        Producers = options.Clients.ToDictionary(client => client.ClientId, client => new GlSourceProducerV1(client.PrincipalId,
            new FinanceScopeV1(options.EnvironmentId.ToString("D"), client.TenantId,
                client.LegalEntityKey, client.LedgerKey, options.Mode), client.SourceOwner), StringComparer.Ordinal);
    }
}

[ApiController, AllowAnonymous, ApiExplorerSettings(IgnoreApi = true)]
[Route("internal/finance-gl/sources/v1"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GlSourceIntakeControllerV1(GlSourceClientRegistryV1 registry, CrmOidcOptions oidc,
    IHttpContextAccessor http) : ControllerBase
{
    [HttpPost, RequestSizeLimit(GlSourceWireV1.OriginalLimit)]
    public Task<IActionResult> Receive() => Run(null, write: true);

    [HttpGet("{transportEventId:guid}")]
    public Task<IActionResult> Original(Guid transportEventId) => Run(transportEventId, write: false);

    private async Task<IActionResult> Run(Guid? transportEventId, bool write)
    {
        var ct = HttpContext.RequestAborted;
        try
        {
            var auth = await ApprovalIntakeServiceAuthorityV2.Authenticate(HttpContext, registry.Identity, oidc, ct);
            HttpContext.RequestServices.GetRequiredService<ITenantContext>().CurrentTenantId = auth.Client.Tenant;
            var db = HttpContext.RequestServices.GetRequiredService<CP6Context>();
            var owner = HttpContext.RequestServices.GetRequiredService<GlSourceApplication>();
            var authority = new ApprovalIntakeServiceAuthorityV2(db, http, registry.Identity, oidc);
            if (!db.Database.IsNpgsql()) return Failure(503, "GL_UOW_REQUIRED");
            var original = write ? await ReadOriginal(ct) : null;
            if (Request.Query.Count != 0) return Failure(422, "GL_REQUEST_INVALID");

            for (var attempt = 1; ; attempt++)
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var committing = false;
                try
                {
                    await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
                    var identity = await authority.CurrentAsync(ct);
                    var producer = registry.Producers[identity.Client];
                    if (write) transportEventId = GlSourceWireV1.Envelope(original!).Envelope.TransportEventId;
                    var result = write
                        ? await owner.ReceiveInUowAsync(producer, original!, ct, identity.CanSubmit)
                        : await owner.SourceOriginalInUowAsync(producer, transportEventId!.Value, ct);
                    var final = await ApprovalIntakeServiceAuthorityV2.Authenticate(HttpContext, registry.Identity, oidc, ct);
                    if (final != auth) return Failure(403, "PRODUCER_NOT_ALLOWED");
                    committing = true;
                    await transaction.CommitAsync(ct);
                    if (result.ConflictCode is { } conflict) return Failure(409, conflict);
                    var queryRef = $"/internal/finance-gl/sources/v1/{result.TransportEventId:D}";
                    if (result.Kind == "PENDING_VALIDATION")
                        return Accepted(new { result.Kind, result.TransportEventId, queryRef });
                    return StatusCode(write && !result.IsReplay ? 201 : 200, new
                    {
                        result.Kind, result.SourceReceiptRef, result.CanonicalReceiptRef, result.AliasReceiptRef,
                        result.EventId, state = "PENDING", queryRef,
                    });
                }
                catch (PostgresException error) when (error.SqlState is "40001" or "40P01")
                {
                    if (attempt == 3) return Failure(503, "TECHNICAL_RETRY");
                }
                catch (Exception error) when (committing && write && error is DbException or TimeoutException or OperationCanceledException)
                {
                    return Accepted(new { kind = "OUTCOME_UNKNOWN", transportEventId,
                        queryPath = $"/internal/finance-gl/sources/v1/{transportEventId:D}" });
                }
            }
        }
        catch (ScopeAuthorizationExceptionV1 error) { return Failure(error.Status, error.Message); }
        catch (OrderPriceCorrectionException error) { return Failure(error.Status, error.Message); }
        catch (DbException) { return Failure(503, "GL_SOURCE_UNAVAILABLE"); }
    }

    private async Task<byte[]> ReadOriginal(CancellationToken ct)
    {
        using var original = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await Request.Body.ReadAsync(buffer, ct)) != 0)
        {
            if (original.Length + read > GlSourceWireV1.OriginalLimit)
                throw GlSourceWireV1.Error("SOURCE_ENVELOPE_INVALID", 413);
            await original.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return original.ToArray();
    }

    private ObjectResult Failure(int status, string code) => StatusCode(status, new { code = status, message = code });
}
