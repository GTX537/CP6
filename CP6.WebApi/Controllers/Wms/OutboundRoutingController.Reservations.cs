using System.Text.Json;
using CP6.Core.Auth;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

public partial class OutboundRoutingController
{
    private const string Reservations="~/api/wms/reservations/v1/";

    [HttpPost(Reservations+"source-requests/lookup"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> SourceRequest([FromBody] JsonElement body,CancellationToken ct)=>Reservation("source",body,ct);
    [HttpPost(Reservations+"requests"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> RegisterRequest([FromBody] JsonElement body,CancellationToken ct)=>Reservation("register",body,ct);
    [HttpPost(Reservations+"requests/lookup"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> LookupRequest([FromBody] JsonElement body,CancellationToken ct)=>Reservation("requestLookup",body,ct);
    [HttpGet(Reservations+"requests/{id:guid}"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> ReadRequest(Guid id,CancellationToken ct)=>Reservation("request",EmptyRequest,ct,id);
    [HttpGet(Reservations+"{reservationId:guid}"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> ReadReservation(Guid reservationId,CancellationToken ct)=>Reservation("reservation",EmptyRequest,ct,reservationId);
    [HttpPost(Reservations+"action-drafts"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> CreateAction([FromBody] JsonElement body,CancellationToken ct)=>Reservation("draft",body,ct);
    [HttpPost(Reservations+"action-drafts/lookup"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> LookupAction([FromBody] JsonElement body,CancellationToken ct)=>Reservation("actionLookup",body,ct);
    [HttpGet(Reservations+"actions/{id:guid}"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> ReadAction(Guid id,CancellationToken ct)=>Reservation("action",EmptyRequest,ct,id);
    [HttpPost(Reservations+"actions/{id:guid}/plans"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> CreatePlan(Guid id,[FromBody] JsonElement body,CancellationToken ct)=>Reservation("plan",body,ct,id);
    [HttpGet(Reservations+"plans/{planId:guid}"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> ReadPlan(Guid planId,CancellationToken ct)=>Reservation("planRead",EmptyRequest,ct,planId);
    [HttpPost(Reservations+"actions/{id:guid}/preparations"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> PrepareAction(Guid id,[FromBody] JsonElement body,CancellationToken ct)=>Reservation("prepare",body,ct,id);
    [HttpPost(Reservations+"actions/{id:guid}/commit"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> CommitAction(Guid id,[FromBody] JsonElement body,CancellationToken ct)=>Reservation("commit",body,ct,id);
    [HttpPost(Reservations+"operations/lookup"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> LookupOperation([FromBody] JsonElement body,CancellationToken ct)=>Reservation("lookup",body,ct);
    [HttpPost(Reservations+"actions/{id:guid}/recover"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> RecoverAction(Guid id,[FromBody] JsonElement body,CancellationToken ct)=>Reservation("recover",body,ct,id);

    [HttpPost(Reservations+"{reservationId:guid}/release-context"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> ReleaseContext(Guid reservationId,[FromBody] JsonElement body,CancellationToken ct)
        =>Reservation("releaseContext",body,ct,reservationId);
    [HttpPost(Reservations+"actions/{id:guid}/use-drain"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> DrainReservationUses(Guid id,[FromBody] JsonElement body,CancellationToken ct)
        =>Reservation("drain",body,ct,id);
    [HttpGet(Reservations+"actions/{id:guid}/no-further-use"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> ReadNoFurtherUse(Guid id,CancellationToken ct)
        =>Reservation("proof",EmptyRequest,ct,id);
    [HttpPost(Reservations+"downstream-uses"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> RegisterReservationUse([FromBody] JsonElement body,CancellationToken ct)
        =>Reservation("use",body,ct);
    [HttpPost(Reservations+"downstream-uses/registration-control"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> UseRegistrationControl([FromBody] JsonElement body,CancellationToken ct)
    {
        if(body.ValueKind==JsonValueKind.Object && body.EnumerateObject().Count()==2 &&
           body.TryGetProperty("mode",out var mode) && mode.ValueKind==JsonValueKind.String &&
           body.TryGetProperty("request",out var request))
        {
            if(mode.GetString()=="LOOKUP")return Reservation("useLookup",request,ct);
            if(mode.GetString()=="CLOSE_IF_ABSENT")return Reservation("useAbsent",request,ct);
        }
        return Reservation("invalid",body,ct);
    }
    [HttpPost(Reservations+"downstream-uses/prepare"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> PrepareReservationUses([FromBody] JsonElement body,CancellationToken ct)
        =>Reservation("usePrepare",body,ct);
    [HttpPost(Reservations+"downstream-uses/protect"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> ProtectReservationUses([FromBody] JsonElement body,CancellationToken ct)
        =>Reservation("useProtect",body,ct);
    [HttpGet(Reservations+"downstream-uses/{id:guid}"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> ReadReservationUse(Guid id,CancellationToken ct)
        =>Reservation("useRead",EmptyRequest,ct,id);
    [HttpPost(Reservations+"downstream-uses/{id:guid}/outcomes"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> CloseReservationUse(Guid id,[FromBody] JsonElement body,CancellationToken ct)
        =>Reservation("outcome",body,ct,id);
    [HttpPost(Reservations+"{reservationId:guid}/cancellations"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> StopReservationUses(Guid reservationId,[FromBody] JsonElement body,CancellationToken ct)
        =>Reservation("cancel",body,ct,reservationId);
    [HttpPost(Reservations+"{reservationId:guid}/expiry-dispositions"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> RegisterExpiryDisposition(Guid reservationId,[FromBody] JsonElement body,CancellationToken ct)
        =>Reservation("expire",body,ct,reservationId);
    [HttpPost(Reservations+"operations/original"),RequirePermission("wms-stock","query",HideDeniedResource=true)]
    public Task<IActionResult> OriginalReservationCommand([FromBody] JsonElement body,CancellationToken ct)
        =>Reservation("restore",body,ct);

    private static readonly JsonElement EmptyRequest=JsonSerializer.SerializeToElement(new {});
    private async Task<IActionResult> Reservation(string step,JsonElement body,CancellationToken ct,Guid id=default)
    {
        Response.Headers.CacheControl="no-store";
        var command=Guid.Empty;
        try
        {
            if(step is "register" or "draft" or "plan" or "prepare" or "commit" or "recover" or
                "drain" or "use" or "useAbsent" or "useProtect" or "outcome" or "expire" or "cancel")
            {
                var raw=Request.Headers["Idempotency-Key"];
                if(raw.Count!=1 || !Guid.TryParseExact(raw[0],"D",out command) || command==Guid.Empty ||
                    raw[0]!=command.ToString("D"))throw new OrderPriceCorrectionException("SCHEMA_INVALID",400);
            }
            var services=HttpContext.RequestServices;
            var service=ReservationOwnerV1.ForRequest(services.GetRequiredService<CP6Context>(),
                services.GetRequiredService<OperationsOwnerV1>(),services.GetRequiredService<StockMovementService>(),services);
            return Ok(await service.ExecuteAsync(step,id,command,body,ct));
        }
        catch(OrderPriceCorrectionException e)
        {
            if(e.Status==404)return NotFound(new {code=404,message="RESOURCE_NOT_FOUND"});
            var unknown=e.Message is "OPERATIONS_OUTCOME_UNKNOWN" or "INTEGRITY_RECONCILIATION_REQUIRED";
            var code=unknown?"RESULT_UNKNOWN":e.Message;
            var decision=e.Data["decision"] is JsonElement value?(JsonElement?)value:null;
            return StatusCode(e.Status,new {type="urn:cp6:wms:rsv:"+code,title="预留操作未完成",status=e.Status,code,
                detail=unknown?"结果未确认，请按原意图查询。":decision!=null?"原方案已终止，未占用库存。可为原请求另建后继草案。":"请核对来源、操作范围和当前状态。",
                correlationId=HttpContext.TraceIdentifier,identity=decision?.GetProperty("identity"),commitKnowledge=unknown?"UNKNOWN":"NO_NEW_EFFECT",
                fieldErrors=e.Status==400?new[]{new {path=e.Data["path"] as string??"body",code}}:[],
                recovery=new { action=unknown?"LOOKUP_ORIGINAL":decision!=null?"CREATE_SUCCESSOR":"CHECK_INPUT",canRetrySameCommand=code=="TECHNICAL_RETRY"}});
        }
    }
}
