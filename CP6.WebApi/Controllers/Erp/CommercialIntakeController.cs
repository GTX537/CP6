using System.Globalization;
using System.Net;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.WebApi.Controllers.Internal;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static CP6.Core.Services.ErpIntegration.CommercialIntakeWireV1;

namespace CP6.WebApi.Controllers.Erp;

[ApiController, Authorize, ApiExplorerSettings(IgnoreApi = true)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(CommercialOriginalV1.MaximumBodyBytes)]
public sealed class CommercialIntakeController(ITenantContext tenant) : ControllerBase
{
    private T Require<T>() where T : class => HttpContext.RequestServices.GetService<T>()
        ?? throw new CommercialProtocolException("AUTHORITY_FENCE_UNAVAILABLE");

    [AllowAnonymous, HttpPost("/internal/main/v1/commercial-intakes/receive")]
    public Task<IActionResult> Receive(CancellationToken ct) => Run(async () =>
    {
        var caller = await ServiceAsync();
        var state = await Require<ICommercialIntakeV1>().ReceiveAsync(caller, await Body(ct), ct);
        return state.EndsWith("CONFLICT", StringComparison.Ordinal)
            ? StatusCode(409, new { status = "DROP", code = state }) : StatusCode(202, new { status = "SUCCESS" });
    });

    [AllowAnonymous, HttpPost("/internal/main/v1/crm-handoff-originals/query")]
    public Task<IActionResult> Originals(CancellationToken ct) => Run(async () =>
    {
        var caller = await ServiceAsync();
        var bytes = await Body(ct);
        using var json = JsonDocument.Parse(bytes);
        if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("request", out var key)
            && key.ValueKind == JsonValueKind.Object && key.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String && kind.ValueEquals("ENGINEERING"))
            return Reply(await Require<EngineeringIntakeContextService>().QueryOriginalAsync(caller, bytes, ct));
        return Reply(await Require<ICommercialIntakeV1>().OriginalsAsync(caller, Read<IcOriginalQueryV1>(bytes), ct));
    });

    [AllowAnonymous, HttpPost("/internal/main/v1/crm-handoff-originals/cuts")]
    public Task<IActionResult> Cut(CancellationToken ct) => Run(async () =>
        Reply(await Require<ICommercialIntakeV1>().CutAsync(await ServiceAsync(), Read<IcCutQueryV1>(await Body(ct)), ct)));

    [AllowAnonymous, HttpPost("/internal/main/v1/crm-handoff-originals/cut-pages")]
    public Task<IActionResult> Page(CancellationToken ct) => Run(async () =>
        Reply(await Require<ICommercialIntakeV1>().PageAsync(await ServiceAsync(), Read<IcCutPageQueryV1>(await Body(ct)), ct)));

    [AllowAnonymous, HttpPost("/internal/main/v1/crm-handoff-originals/cut-rechecks")]
    public Task<IActionResult> Recheck(CancellationToken ct) => Run(async () =>
        Reply(await Require<ICommercialIntakeV1>().RecheckAsync(await ServiceAsync(), Read<IcCutRecheckQueryV1>(await Body(ct)), ct)));

    [HttpPost("/api/main/v1/commercial-intakes/query")]
    public Task<IActionResult> Query(CancellationToken ct) => Run(async () =>
        Reply(await Require<ICommercialIntakeV1>().QueryAsync(Actor(), Read<IcCandidateQueryV1>(await Body(ct)), ct)));

    [HttpPost("/api/main/v1/commercial-intakes/detail")]
    public Task<IActionResult> Detail(CancellationToken ct) => Run(async () =>
        Reply(await Require<ICommercialIntakeV1>().DetailAsync(Actor(), Read<IcDetailQueryV1>(await Body(ct)), ct)));

    [HttpPost("/api/main/v1/commercial-intakes/context")]
    public Task<IActionResult> Prepare(CancellationToken ct) => Run(async () =>
    {
        var result = await Require<ICommercialIntakeV1>().ContextAsync(Actor(), Read<IcContextQueryV1>(await Body(ct)), ct);
        Response.Headers.ETag = result.EditEtag;
        return Reply(result);
    });

    [HttpPost("/api/main/v1/commercial-intakes/decisions")]
    public Task<IActionResult> Decide(CancellationToken ct) => Run(async () =>
    {
        if (!Request.Headers.ContainsKey("If-Match")) return StatusCode(428, new { code = "IF_MATCH_REQUIRED" });
        var key = Request.Headers["Idempotency-Key"].ToString();
        if (!Guid.TryParseExact(key, "D", out var id) || id == Guid.Empty || key != id.ToString("D"))
            return BadRequest(new { code = "COMMAND_INVALID" });
        return Reply(await Require<ICommercialIntakeV1>().DecideAsync(Actor(), id, Request.Headers.IfMatch.ToString(), await Body(ct), ct));
    });

    [HttpGet("/api/main/v1/commercial-intakes/commands/{operationId}")]
    public Task<IActionResult> Original(Guid operationId, CancellationToken ct) => Run(async () =>
        Reply(await Require<ICommercialIntakeV1>().ReadAsync(Actor(), operationId, ct)));

    private IcOperatorV1 Actor()
    {
        if (User.HasClaim(c => c.Type is "client_id" or "impersonator_id")) throw new CurrentPermissionUnavailableException();
        var db = Require<CP6Context>();
        return new(db.CurrentTenantId, CurrentPermissionContext.RequireCurrentUser(db, Require<IHttpContextAccessor>()));
    }

    private async Task<EngineeringIntakeCallerV1> ServiceAsync()
    {
        var oidc = Require<CrmOidcOptions>();
        if (!oidc.Enabled || await Require<IAuthenticationSchemeProvider>().GetSchemeAsync(CrmIdentityController.Scheme) is null)
            throw new CommercialProtocolException("AUTHORITY_FENCE_UNAVAILABLE");
        if (!Request.IsHttps && !(oidc.AllowInsecureLoopback && HttpContext.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip)))
            throw new CommercialProtocolException("FORBIDDEN");
        var auth = await HttpContext.AuthenticateAsync(CrmIdentityController.Scheme);
        if (!auth.Succeeded || auth.Principal is not { } principal) throw new CommercialProtocolException("FORBIDDEN");
        string? Claim(string name) => principal.FindAll(name).Take(2).ToArray() is [var item] ? item.Value : null;
        if (Claim("iss") != oidc.Issuer || Claim("client_id") is not { } client || Claim("sub") != "service:" + client ||
            Claim("aud") != "CP6.Services" || Claim("scope") != "cp6.services" ||
            !Guid.TryParseExact(Claim("tenant_id"), "D", out var t) || t == Guid.Empty || Claim("tenant_id") != t.ToString("D") ||
            !Guid.TryParseExact(Claim("jti"), "D", out var token) || token == Guid.Empty || Claim("jti") != token.ToString("D") ||
            !long.TryParse(Claim("exp"), NumberStyles.None, CultureInfo.InvariantCulture, out var expiry) ||
            expiry <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || expiry > DateTimeOffset.MaxValue.ToUnixTimeSeconds() ||
            !oidc.ServiceClients.Any(x => x.Enabled && x.ClientId == client && x.TenantId == t && x.AllowedScopes.Contains("cp6.services")) ||
            Request.Headers.TryGetValue("tenantid", out var hint) && hint.ToString() != t.ToString("D"))
            throw new CommercialProtocolException("FORBIDDEN");
        tenant.CurrentTenantId = t;
        return new(t, oidc.Issuer, client, token, DateTimeOffset.FromUnixTimeSeconds(expiry));
    }

    private async Task<byte[]> Body(CancellationToken ct)
    {
        if (!Request.HasJsonContentType()) throw new JsonException();
        using var result = new MemoryStream();
        var buffer = new byte[16384];
        while (await Request.Body.ReadAsync(buffer, ct) is var length && length > 0)
        {
            if (result.Length + length > CommercialOriginalV1.MaximumBodyBytes) throw new JsonException();
            result.Write(buffer, 0, length);
        }
        return result.ToArray();
    }

    private JsonResult Reply(object value) => new(value, WireJson);

    private async Task<IActionResult> Run(Func<Task<IActionResult>> execute)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            if (Request.Query.Count != 0) throw new JsonException();
            return await execute();
        }
        catch (CommercialProtocolException ex)
        {
            var status = ex.Code switch
            {
                "REQUEST_NOT_AVAILABLE" => 404,
                "FORBIDDEN" or "CURRENT_AUTHORITY_DENIED" => 403,
                "CONTRACT_INVALID" or "DOMAIN_TYPE_MISMATCH" or "COMMAND_INVALID" => 400,
                "AUTHORITY_FENCE_UNAVAILABLE" or "ORIGINAL_UNPROVEN" or "GRANT_UNPROVEN" => 503,
                _ => 409
            };
            return StatusCode(status, new { code = ex.Code });
        }
        catch (OrderPriceCorrectionException ex) { return StatusCode(ex.Status, new { code = ex.Message }); }
        catch (CurrentPermissionUnavailableException) { return StatusCode(403, new { code = "FORBIDDEN" }); }
        catch (JsonException) { return BadRequest(new { code = "CONTRACT_INVALID" }); }
        catch (Exception error) when (error is System.Data.Common.DbException or TimeoutException or IOException)
        {
            return StatusCode(503, new { code = "OUTCOME_UNKNOWN" });
        }
    }
}
