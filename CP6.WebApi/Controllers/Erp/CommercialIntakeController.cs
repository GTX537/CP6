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
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc;
using static CP6.Core.Services.ErpIntegration.CommercialIntakeWireV1;

namespace CP6.WebApi.Controllers.Erp;

// 保留宿主的授权策略。只为本控制器在进入 MVC 前发生的挑战和拒绝写封闭响应。
internal sealed class CommercialIntakeAuthorizationResult : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler standard = new();

    public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if ((!result.Challenged && !result.Forbidden) ||
            context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>()?.ControllerTypeInfo.AsType() != typeof(CommercialIntakeController))
            return standard.HandleAsync(next, context, policy, result);

        var status = result.Challenged ? 401 : 403;
        context.Response.StatusCode = status;
        context.Response.Headers.CacheControl = "no-store";
        return context.Response.WriteAsJsonAsync(CommercialIntakeController.ProblemBody(status,
            result.Challenged ? "UNAUTHENTICATED" : "FORBIDDEN"), WireJson, context.RequestAborted);
    }
}

[ApiController, Authorize, ApiExplorerSettings(IgnoreApi = true)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(CommercialOriginalV1.MaximumBodyBytes)]
public sealed class CommercialIntakeController(ITenantContext tenant) : ControllerBase
{
    private Guid? commandId;
    private bool deciding;
    private bool engineering;

    private T Require<T>() where T : class => HttpContext.RequestServices.GetService<T>()
        ?? throw new CommercialProtocolException("AUTHORITY_FENCE_UNAVAILABLE");

    [AllowAnonymous, HttpPost("/internal/main/v1/commercial-intakes/receive")]
    public Task<IActionResult> Receive(CancellationToken ct) => Run(async () =>
    {
        var caller = await ServiceAsync();
        var state = await Require<ICommercialIntakeV1>().ReceiveAsync(caller, await Body(ct), ct);
        return state switch
        {
            "RECEIVED" or "DECIDED" or "WAITING_PREDECESSOR" or "DEAD" => Ack(202, "SUCCESS"),
            _ when state.EndsWith("CONFLICT", StringComparison.Ordinal) => Ack(409, "DROP"),
            _ => Ack(503, "RETRY")
        };
    }, receive: true);

    [AllowAnonymous, HttpPost("/internal/main/v1/crm-handoff-originals/query")]
    public Task<IActionResult> Originals(CancellationToken ct) => Run(async () =>
    {
        var caller = await ServiceAsync();
        var bytes = await Body(ct);
        using var json = JsonDocument.Parse(bytes);
        if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("request", out var key)
            && key.ValueKind == JsonValueKind.Object && key.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String && kind.ValueEquals("ENGINEERING"))
        {
            engineering = true;
            return Reply(await Require<EngineeringIntakeContextService>().QueryOriginalAsync(caller, bytes, ct));
        }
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
        var id = Operation(Request.Headers["Idempotency-Key"].ToString());
        if (!Request.Headers.ContainsKey("If-Match")) throw new CommercialProtocolException("IF_MATCH_REQUIRED");
        var tag = Request.Headers.IfMatch.ToString();
        var actor = Actor();
        var body = await Body(ct);
        deciding = true;
        return Reply(await Require<ICommercialIntakeV1>().DecideAsync(actor, id, tag, body, ct));
    });

    [HttpGet("/api/main/v1/commercial-intakes/commands/{operationId}")]
    public Task<IActionResult> Original(string operationId, CancellationToken ct) => Run(async () =>
    {
        var id = Operation(operationId);
        return Reply(await Require<ICommercialIntakeV1>().ReadAsync(Actor(), id, ct));
    });

    private Guid Operation(string key)
    {
        if (!Guid.TryParseExact(key, "D", out var id) || id == Guid.Empty || key != id.ToString("D"))
            throw new CommercialProtocolException("OPERATION_ID_INVALID");
        commandId = id;
        return id;
    }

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
        if (!auth.Succeeded || auth.Principal is not { } principal) throw new CommercialProtocolException("UNAUTHENTICATED");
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
        var limit = Request.Path.StartsWithSegments("/api") ? 256 * 1024 : CommercialOriginalV1.MaximumBodyBytes;
        if (Request.ContentLength > limit) throw new CommercialProtocolException("CONTRACT_BODY_SIZE");
        if (!Request.HasJsonContentType()) throw new JsonException();
        using var result = new MemoryStream();
        var buffer = new byte[16384];
        while (await Request.Body.ReadAsync(buffer, ct) is var length && length > 0)
        {
            if (result.Length + length > limit) throw new CommercialProtocolException("CONTRACT_BODY_SIZE");
            result.Write(buffer, 0, length);
        }
        return result.ToArray();
    }

    private JsonResult Reply(object value) => new(value, WireJson);

    internal static object ProblemBody(int status, string code, Guid? operationId = null,
        string knowledge = "NOT_STARTED", string action = "NONE", string? path = null) => new
        {
            code,
            status,
            traceId = System.Diagnostics.Activity.Current?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N"),
            operationId,
            commitKnowledge = knowledge,
            nextAction = action,
            fieldCodes = path == null ? Array.Empty<object>() : [new { path, code }]
        };

    private static JsonResult Ack(int statusCode, string status) => new(new { status }, WireJson) { StatusCode = statusCode };

    private IActionResult Error(int status, string code, string knowledge = "NOT_STARTED", string action = "NONE", string? path = null)
    {
        if (engineering) return StatusCode(status, new { code });
        return new JsonResult(ProblemBody(status, code, commandId, knowledge, action, path), WireJson) { StatusCode = status };
    }

    private IActionResult Unavailable(bool receive, string code = "AUTHORITY_FENCE_UNAVAILABLE")
    {
        if (receive) return Ack(503, "RETRY");
        return deciding ? Error(503, code, "UNKNOWN", "QUERY_ORIGINAL") :
            Error(503, code, commandId.HasValue ? "UNKNOWN" : "NOT_STARTED", "CONTACT_OWNER");
    }

    private static bool Uncertain(Exception error) => error is System.Data.Common.DbException or TimeoutException
        or IOException or OperationCanceledException or HttpRequestException or System.Security.Cryptography.CryptographicException;

    private async Task<IActionResult> Run(Func<Task<IActionResult>> execute, bool receive = false)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            if (Request.Query.Count != 0) throw new JsonException();
            return await execute();
        }
        catch (CommercialProtocolException ex)
        {
            if (receive)
            {
                // 仅确定的请求错误可在未入账时丢弃。不可证的登记、授权与持久化都保留原投递。
                return ex.Code switch
                {
                    "CONTRACT_BODY_SIZE" => Ack(413, "DROP"),
                    "UNAUTHENTICATED" => Ack(401, "RETRY"),
                    "FORBIDDEN" => Ack(403, "RETRY"),
                    "CONTRACT_INVALID" or "DOMAIN_TYPE_MISMATCH" or "BUSINESS_DIGEST_MISMATCH" => Ack(400, "DROP"),
                    _ => Ack(503, "RETRY")
                };
            }
            if (ex.Code == "COMMAND_CONFLICT" && commandId is { } id)
            {
                try
                {
                    var original = await Require<ICommercialIntakeV1>().ReadAsync(Actor(), id, HttpContext.RequestAborted);
                    return Error(409, ex.Code, original.Knowledge == "FOUND" ? "COMMITTED" : "UNKNOWN", "QUERY_ORIGINAL");
                }
                catch (Exception failure) when (Uncertain(failure) || failure is CommercialProtocolException or CurrentPermissionUnavailableException)
                {
                    return Unavailable(false, "ORIGINAL_UNPROVEN");
                }
            }
            return ex.Code switch
            {
                "UNAUTHENTICATED" => Error(401, ex.Code),
                "FORBIDDEN" or "CURRENT_AUTHORITY_DENIED" or "SOURCE_DENIED" => Error(403, ex.Code),
                "REQUEST_NOT_AVAILABLE" => Error(404, ex.Code),
                "IF_MATCH_REQUIRED" => Error(428, ex.Code, action: "REFRESH_CONTEXT", path: "If-Match"),
                "IF_MATCH_INVALID" => Error(400, ex.Code, path: "If-Match"),
                "OPERATION_ID_INVALID" => Error(400, "COMMAND_INVALID"),
                "CONTRACT_BODY_SIZE" => Error(413, ex.Code),
                "CONTRACT_INVALID" => Error(400, ex.Code),
                "DOMAIN_TYPE_MISMATCH" or "COMMAND_INVALID" => Error(422, ex.Code, path: "$"),
                "STALE" => Error(412, ex.Code, action: "REFRESH_CONTEXT"),
                "ORIGINAL_REQUEST_CHANGED" or "CURSOR_STALE" or "PREDECESSOR_CONFLICT" or "SOURCE_TIME_INVALID"
                    => Error(409, ex.Code, action: "REFRESH_CONTEXT"),
                "EXECUTION_ABORTED" => Error(409, ex.Code, "NOT_APPLIED_FINAL", "REFRESH_CONTEXT"),
                "ADMISSION_DEADLINE_EXCEEDED" => Unavailable(false, "OUTCOME_UNKNOWN"),
                "ORIGINAL_UNPROVEN" or "GRANT_UNPROVEN" or "PARTICIPANTS_INCOMPLETE" or "EXECUTION_UNPROVEN" => Unavailable(false, ex.Code),
                _ => Unavailable(false)
            };
        }
        catch (OrderPriceCorrectionException ex) when (engineering) { return StatusCode(ex.Status, new { code = ex.Message }); }
        catch (CurrentPermissionUnavailableException) { return receive ? Ack(403, "RETRY") : Error(403, "FORBIDDEN"); }
        catch (JsonException) { return receive ? Ack(400, "DROP") : Error(400, "CONTRACT_INVALID"); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413)
        {
            return receive ? Ack(413, "DROP") : Error(413, "CONTRACT_BODY_SIZE");
        }
        catch (Exception error) when (Uncertain(error)) { return Unavailable(receive, "OUTCOME_UNKNOWN"); }
    }
}
