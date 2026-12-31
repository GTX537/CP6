using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.WebApi.Controllers.Internal;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.WebApi.Controllers.Pur;

[ApiController, Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(2_097_152)]
public sealed class PrSourceController : ControllerBase
{
    private PurchaseRequestSourceOwner Owner => HttpContext.RequestServices.GetRequiredService<PurchaseRequestSourceOwner>();

    [HttpGet("/api/pur/pr/v1/options")]
    public Task<IActionResult> Options(CancellationToken ct) => Reply(() => Owner.Choices(ct));

    [HttpGet("/api/pur/pr/v1/lookups/manual-create")]
    public Task<IActionResult> Lookup(string kind, string legalEntityKey, string siteKey, string? itemKey, string? purpose,
        string? search, string? cursor, int pageSize, CancellationToken ct) =>
        Reply(() => Owner.Lookup(new(kind,legalEntityKey,siteKey,itemKey,purpose,search,cursor,pageSize),ct));

    [HttpPost("/api/pur/pr/v1/manual-source-authority/resolve")]
    public Task<IActionResult> Resolve([FromBody] JsonElement body, CancellationToken ct) => Reply(() => Owner.Resolve(body,ct));

    [HttpPost("/api/pur/pr/v1/requests")]
    public Task<IActionResult> Create([FromBody] JsonElement body, CancellationToken ct) => Reply(() => Owner.CreateManual(body,ct), true);

    [HttpGet("/api/pur/pr/v1/commands/{commandId:guid}")]
    public Task<IActionResult> Original(Guid commandId, CancellationToken ct, [FromQuery] Guid? prId=null) =>
        prId is { } pr
            ? Reply(async () =>
            {
                var result=await Owner.ChangeOriginal(pr,commandId,ct);
                return PrIntakeWire.Element(new { kind=result.TryGetProperty("headResults",out _)?"RESTRUCTURE":"COMMAND",result });
            },hideUnreadable:true)
            : Reply(async () => PrIntakeWire.Element(new { kind="COMMAND",result=await Owner.ByCommand(commandId,null,ct) }));

    [HttpGet("/api/pur/pr/v1/requests/{prId:guid}/revisions/{revision}")]
    public Task<IActionResult> Revision(Guid prId,string revision,CancellationToken ct) =>
        Reply(()=>Owner.Revision(prId,revision,ct),hideUnreadable:true,complete:true);

    [HttpGet("/api/pur/pr/v1/requests/{prId:guid}/validation")]
    public Task<IActionResult> Validation(Guid prId,CancellationToken ct) =>
        Reply(()=>Owner.Validation(prId,false,ct),hideUnreadable:true);

    [HttpGet("/api/pur/pr/v1/requests/{prId:guid}/approval-context")]
    public Task<IActionResult> ApprovalContext(Guid prId,CancellationToken ct) =>
        Reply(()=>Owner.Validation(prId,true,ct),hideUnreadable:true);

    [HttpGet("/api/pur/pr/v1/requests/{prId:guid}/approval-view")]
    public Task<IActionResult> ApprovalView(Guid prId,CancellationToken ct) =>
        Reply(()=>Owner.ApprovalView(prId,ct),hideUnreadable:true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/restructure/preview")]
    public Task<IActionResult> Preview(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.Preview(prId,body,ct),hideUnreadable:true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/restructure/confirm")]
    public Task<IActionResult> Confirm(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.Confirm(prId,Request.Headers["Idempotency-Key"].ToString(),body,ct),hideUnreadable:true,movement:true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/cancel")]
    public Task<IActionResult> Cancel(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.Cancel(prId,Request.Headers["Idempotency-Key"].ToString(),body,ct),hideUnreadable:true,movement:true);

    [HttpGet("/api/pur/pr/v1/requests/by-number")]
    public Task<IActionResult> ByNumber([FromQuery] string? prNo,CancellationToken ct) =>
        Reply(()=>Owner.ByNumber(prNo,ct),hideUnreadable:true);

    [HttpGet("/api/pur/pr/v1/requests/{prId:guid}/source-ledger")]
    public Task<IActionResult> SourceLedger(Guid prId,CancellationToken ct) =>
        Reply(()=>Owner.SourceLedger(prId,ct),hideUnreadable:true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/commercial-resolutions/search")]
    public Task<IActionResult> CommercialSearch(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.CommercialSearch(prId,body,ct),hideUnreadable:true);

    [HttpGet("/api/pur/pr/v1/requests/{prId:guid}/commercial-resolutions/{resolutionId:guid}")]
    public Task<IActionResult> CommercialDetail(Guid prId,Guid resolutionId,CancellationToken ct) =>
        Reply(()=>Owner.CommercialDetail(prId,resolutionId,ct),hideUnreadable:true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/conversion-previews")]
    public Task<IActionResult> ConversionPreview(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.ConversionPreview(prId,body,false,ct),hideUnreadable:true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/conversion-previews/check")]
    public Task<IActionResult> CheckConversion(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.ConversionPreview(prId,body,true,ct),hideUnreadable:true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/conversion-batches")]
    public Task<IActionResult> StartConversion(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.StartConversion(prId,Request.Headers["Idempotency-Key"].ToString(),body,
            HttpContext.RequestServices.GetService<PurchaseOrderCommercialOwner>(),ct),hideUnreadable:true,batch:true);

    [HttpGet("/api/pur/pr/v1/requests/{prId:guid}/conversion-batches")]
    public Task<IActionResult> ConversionBatches(Guid prId,CancellationToken ct) =>
        Reply(()=>Owner.ConversionBatches(prId,HttpContext.RequestServices.GetService<PurchaseOrderCommercialOwner>(),ct),hideUnreadable:true);

    [HttpGet("/api/pur/pr/v1/conversion-batches/{batchId:guid}")]
    public Task<IActionResult> ConversionBatch(Guid batchId,CancellationToken ct) =>
        Reply(()=>Owner.ConversionBatch(batchId,HttpContext.RequestServices.GetService<PurchaseOrderCommercialOwner>(),ct),hideUnreadable:true);

    [HttpGet("/api/pur/pr/v1/conversion-groups/{groupId:guid}")]
    public Task<IActionResult> ConversionGroup(Guid groupId,CancellationToken ct) =>
        Reply(()=>Owner.ConversionGroup(groupId,HttpContext.RequestServices.GetService<PurchaseOrderCommercialOwner>(),ct),hideUnreadable:true);

    [HttpPost("/api/pur/pr/v1/conversion-groups/{groupId:guid}/resume")]
    public Task<IActionResult> ResumeConversion(Guid groupId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.ResumeConversion(groupId,Request.Headers["Idempotency-Key"].ToString(),body,
            HttpContext.RequestServices.GetService<PurchaseOrderCommercialOwner>(),ct),hideUnreadable:true);

    [HttpPost("/api/pur/pr/v1/conversion-groups/{groupId:guid}/end-unclaimed")]
    public Task<IActionResult> EndConversion(Guid groupId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.EndConversion(groupId,Request.Headers["Idempotency-Key"].ToString(),body,
            HttpContext.RequestServices.GetService<PurchaseOrderCommercialOwner>(),ct),hideUnreadable:true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/withdraw")]
    public Task<IActionResult> Withdraw(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.Withdraw(prId,Request.Headers["Idempotency-Key"].ToString(),Request.Headers.IfMatch.ToString(),body,ct),true,true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/void-round")]
    public Task<IActionResult> VoidRound(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.VoidRound(prId,Request.Headers["Idempotency-Key"].ToString(),Request.Headers.IfMatch.ToString(),body,ct),true,true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/revisions")]
    public Task<IActionResult> Revise(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.Change(prId,Request.Headers["Idempotency-Key"].ToString(),body,false,ct),true,true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/submit")]
    public Task<IActionResult> Submit(Guid prId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>Owner.Change(prId,Request.Headers["Idempotency-Key"].ToString(),body,true,ct),true,true);

    [HttpPost("/api/pur/pr/v1/requests/{prId:guid}/commands/{commandId:guid}/check")]
    public Task<IActionResult> Check(Guid prId,Guid commandId,[FromBody] JsonElement body,CancellationToken ct) =>
        Reply(()=>body.ValueKind==JsonValueKind.Object && body.TryGetProperty("previewToken",out _)
                && body.TryGetProperty("expectedRowVersion",out _)
            ? Owner.CheckConversionStart(prId,commandId,body,HttpContext.RequestServices.GetService<PurchaseOrderCommercialOwner>(),ct)
            : body.ValueKind==JsonValueKind.Object && body.TryGetProperty("previewToken",out _)
            ? Owner.Confirm(prId,commandId.ToString("D"),body,ct,true)
            : body.ValueKind==JsonValueKind.Object && body.TryGetProperty("expectedRowVersion",out _)
                && !body.TryGetProperty("content",out _) && !body.TryGetProperty("policyLocator",out _)
            ? Owner.Cancel(prId,commandId.ToString("D"),body,ct,true)
            : body.ValueKind==JsonValueKind.Object && body.TryGetProperty("blockedReceiptId",out _)
            ? Owner.VoidRound(prId,commandId.ToString("D"),Request.Headers.IfMatch.ToString(),body,ct,true)
            : Request.Headers.ContainsKey("If-Match")
            ? Owner.Withdraw(prId,commandId.ToString("D"),Request.Headers.IfMatch.ToString(),body,ct,true)
            : Owner.Change(prId,commandId.ToString("D"),body,body.ValueKind==JsonValueKind.Object && body.TryGetProperty("policyLocator",out _),ct,true),hideUnreadable:true);

    [HttpGet("/api/pur/pr/v1/requests/{prId:guid}")]
    public Task<IActionResult> Draft(Guid prId, CancellationToken ct) =>
        Request.Query["view"] == "readiness"
            ? Reply(() => Owner.ReadReadiness(prId, Request.Query["expectedRevision"].ToString(), ct), hideUnreadable: true)
            : Reply(() => Owner.ReadDraft(prId,null,ct));

    [AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), HttpPost("/internal/pur/pr/v1/plan-intakes")]
    public Task<IActionResult> Receive([FromBody] JsonElement body, CancellationToken ct) =>
        Machine(c => Owner.Receive(c,body,ct), true);

    [AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), HttpGet("/internal/pur/pr/v1/plan-intakes/by-request/{convertRequestId:guid}")]
    public Task<IActionResult> PlanOriginal(Guid convertRequestId, CancellationToken ct,
        [FromQuery] string? legalEntityKey = null, [FromQuery] string? siteKey = null) =>
        Machine(c => Owner.ByCommand(convertRequestId,c,ct,legalEntityKey,siteKey));

    [AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), HttpPost(PrIntakeWire.ByAllocationRoute)]
    public Task<IActionResult> Allocation([FromBody] JsonElement body, CancellationToken ct,
        [FromQuery] string? legalEntityKey = null, [FromQuery] string? siteKey = null) =>
        Machine(c => Owner.ByAllocation(c,body,ct,legalEntityKey,siteKey));

    [AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), HttpPost("/internal/pur/pr/v1/source-registry")]
    public Task<IActionResult> Registry([FromBody] JsonElement body, CancellationToken ct) =>
        Machine(c => Owner.ReadRegistry(c,body,ct));

    [AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), HttpGet("/internal/pur/pr/v1/requests/{prId:guid}/source-state")]
    public Task<IActionResult> SourceState(Guid prId, CancellationToken ct) => Machine(c => Owner.ReadDraft(prId,c,ct));

    [AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), HttpPost(PurchaseRequestSourceOwner.DecisionRoute)]
    public Task<IActionResult> Decision(CancellationToken ct) => DecisionReply(async ()=>
    {
        using var bytes=new MemoryStream();
        var buffer=new byte[8192];
        int count;
        while ((count=await Request.Body.ReadAsync(buffer,ct))>0)
        {
            if (bytes.Length+count>1048576) throw PrIntakeWire.Error("DECISION_SHAPE_INVALID",422);
            bytes.Write(buffer,0,count);
        }
        return await Owner.ReceiveDecision(HttpContext,bytes.ToArray(),ct);
    });

    [AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), HttpGet(PurchaseRequestSourceOwner.DecisionRoute+"/{eventId:guid}")]
    public Task<IActionResult> DecisionOriginal(Guid eventId,CancellationToken ct) =>
        DecisionReply(()=>Owner.DecisionOriginal(HttpContext,eventId,ct));

    private Task<IActionResult> DecisionReply(Func<Task<CP6.Core.Services.Wms.ApprovalFactReceiveResultV2>> read) =>
        Reply(async ()=>
        {
            var received=await read();
            Response.StatusCode=received.Status;
            return JsonSerializer.Deserialize<JsonElement>(CP6.Core.Services.Oa.ApprovalCanonicalV2.Bytes(received.Body));
        },machine:true);

    [AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), HttpGet(PurchaseRequestSourceOwner.ApplicationRoute+"{receiptStreamId:guid}/receipts")]
    public Task<IActionResult> Receipts(Guid receiptStreamId,CancellationToken ct,[FromQuery] string afterRevision="0",
        [FromQuery] int limit=20,[FromQuery] string? cursor=null) =>
        Reply(()=>Owner.ReadReceipts(HttpContext,receiptStreamId,false,afterRevision,limit,cursor,ct));

    [AllowAnonymous, ApiExplorerSettings(IgnoreApi = true), HttpGet(PurchaseRequestSourceOwner.ApplicationRoute+"{receiptStreamId:guid}/result")]
    public Task<IActionResult> ApplicationResult(Guid receiptStreamId,CancellationToken ct) =>
        Reply(()=>Owner.ReadReceipts(HttpContext,receiptStreamId,true,"0",20,null,ct));

    private Task<IActionResult> Machine(Func<PrPlanningCaller,Task<JsonElement>> body, bool created = false) => Reply(async () =>
    {
        var services = HttpContext.RequestServices;
        var config = services.GetRequiredService<CrmOidcOptions>();
        const string scheme = CrmIdentityController.Scheme;
        if (!config.Enabled || await services.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(scheme) == null)
            throw PrIntakeWire.Error("NOT_CONFIGURED",503);
        if (!Request.IsHttps && !(config.AllowInsecureLoopback && HttpContext.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip)))
            throw PrIntakeWire.Error("TLS_REQUIRED",403);
        var authentication = await HttpContext.AuthenticateAsync(scheme);
        if (!authentication.Succeeded || authentication.Principal is not { } principal) throw PrIntakeWire.Error("AUTHENTICATION_REQUIRED",401);
        string? Claim(string key) => principal.FindAll(key).Take(2).ToArray() is [var claim] ? claim.Value : null;
        var client = Claim("client_id");
        var issuer = Claim("iss");
        var tenantClaim = Claim("tenant_id");
        var tokenClaim = Claim("jti");
        if (client == null || issuer == null || issuer != config.Issuer || Claim("sub") != "service:" + client
            || Claim("scope") != "cp6.services" || Claim("aud") != "CP6.Services"
            || !Guid.TryParseExact(tenantClaim,"D",out var tenant) || tenant == Guid.Empty || tenantClaim != tenant.ToString("D")
            || !Guid.TryParseExact(tokenClaim,"D",out var jti) || jti == Guid.Empty || tokenClaim != jti.ToString("D")
            || !long.TryParse(Claim("exp"),NumberStyles.None,CultureInfo.InvariantCulture,out var expires)
            || expires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() || expires > DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            || !config.ServiceClients.Any(c => c.Enabled && c.TenantId == tenant && c.ClientId == client && c.AllowedScopes.Contains("cp6.services"))
            || Request.Headers.TryGetValue("tenantid",out var hint) && (hint.Count != 1 || hint[0] != tenantClaim))
            throw PrIntakeWire.Error("NOT_AUTHORIZED",403);
        services.GetRequiredService<ITenantContext>().CurrentTenantId = tenant;
        return await body(new(tenant,issuer,client,jti,DateTimeOffset.FromUnixTimeSeconds(expires)));
    },created);

    private async Task<IActionResult> Reply(Func<Task<JsonElement>> work, bool created = false, bool hideUnreadable = false, bool complete = false, bool machine = false, bool movement = false, bool batch = false)
    {
        Response.Headers.CacheControl="no-store";
        try
        {
            var result = await work();
            var command=movement && result.TryGetProperty("headResults",out _) ? result.GetProperty("command") : result;
            var status = batch ? result.GetProperty("state").GetString()=="PENDING" ? 202 : 201
                : machine ? Response.StatusCode : (created || movement) && command.GetProperty("outcome").GetString() is "UNKNOWN" or "PENDING" ? 202
                : created && command.TryGetProperty("effect",out var effect) && effect.GetString() is "CANCELLED" or "LINES_CANCELLED" or "SHARES_RELEASED" ? 200
                : created && !result.GetProperty("replayed").GetBoolean() ? 201 : 200;
            return new JsonResult(result) { StatusCode = status };
        }
        catch (OrderPriceCorrectionException e) when (complete && e.Message=="FIELD_READ_FORBIDDEN")
        { return Failure(e.Message,403); }
        catch (OrderPriceCorrectionException e) when (e.InnerException is PrVersionConflict)
        {
            var conflict=(PrVersionConflict)e.InnerException;
            return StatusCode(412,new { code="VERSION_CHANGED",status=412,title="申请已变更，请核对差异后刷新",
                currentRowVersion=conflict.Current,differences=conflict.Differences });
        }
        // 查询原件时用固定正文，不把对象是否存在、权限分支或每次不同的追踪号带给调用者。
        catch (Exception e) when (hideUnreadable && e is OrderPriceCorrectionException { Status: 403 or 404 }
            or IamAdministrationExceptionV1 { Status: 403 or 404 }
            or PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege })
        {
            return StatusCode(404, new { code = "NOT_FOUND", status = 404, title = "当前范围内未找到申请" });
        }
        catch (OrderPriceCorrectionException e) when (e.InnerException is PrCancelHolds holds)
        {
            return StatusCode(e.Status,new { code=e.Message,status=e.Status,holders=holds.Holders,
                title="份额被占用、状态未明或已阻断。请等采购订单执行方、后台处理方和来源占用方核实，原申请未变。" });
        }
        catch (OrderPriceCorrectionException e) { return Failure(e.Message,e.Status,(e.InnerException as PrFieldConflicts)?.Paths); }
        catch (ScopeAuthorizationExceptionV1 e) { return Failure(e.Message,e.Status); }
        catch (IamAdministrationExceptionV1 e) { return Failure(e.Message,e.Status); }
        catch (PostgresException e) when (e.SqlState == "23505" && e.ConstraintName is "pr_roots_tenant_id_owner_root_key_generation_key"
            or "pr_roots_tenant_id_source_ref_key" or "pr_slots_tenant_id_source_kind_natural_key_key")
        { return Failure("SOURCE_ALLOCATION_IDENTITY_CONFLICT",409); }
        catch (Exception e) when (e is DbException or DbUpdateException or CurrentPermissionUnavailableException)
        { return Failure("AUTHORITY_FENCE_UNAVAILABLE",503); }
    }
    private ObjectResult Failure(string code, int status, string[]? paths = null)
    {
        var title = status switch { 400 or 422 => "请核对采购来源和填写内容", 401 => "请重新验证身份", 403 => "当前权限不足",
            404 => "当前范围内未找到原件", 409 or 412 => "来源或原命令已变更", _ => "采购来源暂不可用" };
        return StatusCode(status,new { type = "urn:cp6:pur-pr:" + code, title, status, code, detail = title,
            commandId = (Guid?)null, traceId = HttpContext.TraceIdentifier,
            errors = (paths ?? []).Select(field => new { field, code, messageKey = code }),
            retry = code == "TECHNICAL_RETRY" ? "SAME_KEY" : "NONE", currentRowVersion = (string?)null, queryOriginal = (string?)null });
    }
}
