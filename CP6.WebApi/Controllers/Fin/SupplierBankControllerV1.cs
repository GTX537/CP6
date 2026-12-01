using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CP6.WebApi.Controllers.Fin;

// 在框架默认的绑定错误之前处理，避免错误响应携带请求中输入的账号或户名。
internal sealed class BankResponseAttribute : ActionFilterAttribute
{
    public BankResponseAttribute() => Order = -3000;

    public override void OnActionExecuting(ActionExecutingContext context)
    {
        context.HttpContext.Response.OnStarting(() =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
        if (!context.ModelState.IsValid)
            context.Result = new BadRequestObjectResult(new {code=400,message="UNKNOWN_FIELD"});
    }
}

[ApiController, Authorize, OrderOwnerResult, BankResponse, ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
[Route("api/fin/bank/owner-v1")]
public sealed class SupplierBankControllerV1(GlAccountWorkflowOwnerV1 workflow) : ControllerBase
{
    private readonly GlAccountWorkflowOwnerV1 owner = workflow.ForProfessional("bank");
    private const string Context = "X-Finance-Context";
    private Task<Guid> Actor(CancellationToken ct) => IamAdministrationHttpV1.CurrentActor(HttpContext,ct);

    [HttpGet("options")]
    public Task<object> Options(CancellationToken ct) => owner.Options(Actor,ct);

    [HttpGet("roots")]
    public Task<object> Roots([FromHeader(Name=Context)] Guid context,CancellationToken ct) => owner.BankList(context,Actor,ct);

    [HttpGet("partners")]
    public Task<object> Partners([FromHeader(Name=Context)] Guid context,CancellationToken ct) => owner.BankChoices(context,Actor,ct);

    [HttpGet("roots/{root:guid}/workflow")]
    public Task<object> Detail([FromHeader(Name=Context)] Guid context,Guid root,CancellationToken ct)
        => owner.BankDetail(context,root,null,null,Actor,ct);

    [HttpGet("roots/{root:guid}/revisions")]
    public Task<object> Revisions([FromHeader(Name=Context)] Guid context,Guid root,CancellationToken ct)
        => owner.Revisions(context,root,Actor,ct);

    [HttpGet("roots/{root:guid}/history")]
    public Task<object> History([FromHeader(Name=Context)] Guid context,Guid root,Guid proposalId,long revision,CancellationToken ct)
        => owner.BankDetail(context,root,proposalId,revision,Actor,ct);

    [HttpGet("commands/{operation:guid}")]
    public Task<object> Original([FromHeader(Name=Context)] Guid context,Guid operation,CancellationToken ct)
        => owner.Original(context,operation,Actor,ct);

    [HttpPost("commands")]
    public async Task<IActionResult> Command([FromHeader(Name=Context)] Guid context,SupplierBankCommandV1 request,CancellationToken ct)
        => await Respond(request.OperationRef,() => owner.BankCommand(context,request,Actor,ct));

    [HttpPost("commands/seal")]
    public Task<object> Seal([FromHeader(Name=Context)] Guid context,SupplierBankCommandV1 request,CancellationToken ct)
        => owner.SealBankCommand(context,request,Actor,ct);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record SealedCommand(Guid OperationRef,string Envelope);

    [HttpPost("commands/sealed")]
    public Task<IActionResult> Sealed([FromHeader(Name=Context)] Guid context,SealedCommand request,CancellationToken ct)
        => Respond(request.OperationRef,() => owner.SealedBankCommand(context,request.OperationRef,request.Envelope,Actor,ct));

    private async Task<IActionResult> Respond(Guid operationRef,Func<Task<object>> execute)
    {
        try
        {
            var result = await execute();
            if (result is GlReceiptV1 {ErrorCode:string message,ErrorStatus:int status})
                return StatusCode(status,new { code=status,message,operationRef });
            return Ok(result);
        }
        catch (OrderPriceCorrectionException e) when (e.Message=="IAM_OPERATION_UNKNOWN")
        { return Accepted(new {kind="OUTCOME_UNKNOWN",operationRef,provesPermanentNoEffect=false}); }
    }

    [HttpPost("roots/{root:guid}/publish-preview")]
    public Task<object> Preview([FromHeader(Name=Context)] Guid context,Guid root,GlPublishPreviewV1 input,CancellationToken ct)
        => owner.PublishPreview(context,root,input,Actor,ct);

    [HttpPost("selection")]
    public Task<object> Selection([FromHeader(Name=Context)] Guid context,BankUseQueryV1 input,CancellationToken ct)
        => owner.BankUse(context,input,false,Actor,ct);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record QueryStart(Guid OperationRef,BankUseQueryV1 Use);

    [HttpPost("queries")]
    public Task<object> BeginQuery([FromHeader(Name=Context)] Guid context,QueryStart input,CancellationToken ct)
        => owner.BeginBankQuery(context,input.OperationRef,input.Use,Actor,ct);

    [HttpPost("queries/{id:guid}/resume")]
    public Task<object> ResumeQuery([FromHeader(Name=Context)] Guid context,Guid id,CancellationToken ct)
        => owner.ResumeBankQuery(context,id,Actor,ct);

    [HttpGet("queries/{id:guid}")]
    public Task<object> ReadQuery([FromHeader(Name=Context)] Guid context,Guid id,CancellationToken ct)
        => owner.ReadBankQuery(context,id,null,Actor,ct);

    [HttpGet("roots/{root:guid}/query")]
    public Task<object> LastQuery([FromHeader(Name=Context)] Guid context,Guid root,CancellationToken ct)
        => owner.ReadBankQuery(context,null,root,Actor,ct);

    [HttpPost("reveal")]
    public Task<object> Reveal([FromHeader(Name=Context)] Guid context,BankUseQueryV1 input,CancellationToken ct)
        => owner.BankUse(context,input,true,Actor,ct);

    [HttpPost("exports")]
    public Task<object> Export([FromHeader(Name=Context)] Guid context,CancellationToken ct)
        => owner.BankExport(context,null,0,Actor,ct);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record ExportPage(string Ticket,int Page);

    [HttpPost("exports/pages")]
    public Task<object> Page([FromHeader(Name=Context)] Guid context,ExportPage input,CancellationToken ct)
        => !string.IsNullOrWhiteSpace(input.Ticket) ? owner.BankExport(context,input.Ticket,input.Page,Actor,ct)
            : throw new OrderPriceCorrectionException("INVALID_PAGE",422);
}
