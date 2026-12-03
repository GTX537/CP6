using CP6.Core.Auth;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using System.Text.Json;

namespace CP6.WebApi.Controllers.Mes;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class QualityPolicyReadResultAttribute : Attribute,IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is IStatusCodeActionResult { StatusCode: 403 or 404 })
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            context.Result = new ObjectResult(new { code=404,message="NOT_FOUND_OR_NOT_VISIBLE" }) { StatusCode=404 };
        }
    }
    public void OnResultExecuted(ResultExecutedContext context) { }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class QualityPolicyBodyAttribute(Type contract) : Attribute,IAsyncResourceFilter
{
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context,ResourceExecutionDelegate next)
    {
        var request = context.HttpContext.Request;
        request.EnableBuffering();
        try
        {
            using var doc = await JsonDocument.ParseAsync(request.Body,cancellationToken:context.HttpContext.RequestAborted);
            if (!Unique(doc.RootElement)) throw new JsonException();
            if (doc.RootElement.Deserialize(contract,Strict) == null) throw new JsonException();
        }
        catch (JsonException)
        {
            context.Result = new BadRequestObjectResult(new { code=400,message="QAP_COMMAND_INVALID" });
            return;
        }
        finally { request.Body.Position = 0; }
        await next();
    }
    private static bool Unique(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array) return element.EnumerateArray().All(Unique);
        if (element.ValueKind != JsonValueKind.Object) return true;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return element.EnumerateObject().All(p => names.Add(p.Name) && Unique(p.Value));
    }
}

public partial class QualityInspectionController
{
    [HttpPost("~/purchase-inspection-policies/resolve"),RequirePermission("mes-quality-inspection","query"),
     QualityPolicyReadResult,QualityPolicyBody(typeof(PurchaseInspectionPolicyRequestV1))]
    public async Task<IActionResult> ResolvePurchaseInspection([FromServices] QualityPolicyOwnerV1 policies,
        [FromBody] PurchaseInspectionPolicyRequestV1 request,CancellationToken ct) =>
        Ok(await policies.ResolvePurchaseAsync(request,ct));

    [HttpGet("policy/context"),RequirePermission("mes-quality-inspection","query"),QualityPolicyReadResult]
    public async Task<IActionResult> PolicyContext([FromServices] QualityPolicyOwnerV1 policies,CancellationToken ct) =>
        Ok(new { code=0,data=await policies.ContextAsync(ct) });

    [HttpGet("policy/options"),RequirePermission("mes-quality-inspection","query"),QualityPolicyReadResult]
    public async Task<IActionResult> PolicyOptions([FromServices] QualityPolicyOwnerV1 policies,[FromQuery] EngineeringSourceRefV1 specification,CancellationToken ct) =>
        Ok(new { code=0,data=await policies.OptionsAsync(specification,ct) });

    [HttpGet("policy/catalog"),RequirePermission("mes-quality-inspection","query"),QualityPolicyReadResult]
    public async Task<IActionResult> PolicyCatalog([FromServices] QualityPolicyOwnerV1 policies,Guid specification,int page=1,CancellationToken ct=default) =>
        Ok(new { code=0,data=await policies.ListAsync(specification,page,ct) });

    [HttpGet("policy/versions/{id:guid}/{version:int}"),RequirePermission("mes-quality-inspection","query"),QualityPolicyReadResult]
    public async Task<IActionResult> PolicyVersion([FromServices] QualityPolicyOwnerV1 policies,Guid id,int version,long? revision,CancellationToken ct) =>
        Ok(new { code=0,data=await policies.ReadAsync(id,version,revision,ct) });

    [HttpGet("policy/versions/{id:guid}/{version:int}/operations/{operation:guid}"),RequirePermission("mes-quality-inspection","query"),QualityPolicyReadResult]
    public async Task<IActionResult> PolicyOperation([FromServices] QualityPolicyOwnerV1 policies,Guid id,int version,Guid operation,CancellationToken ct) =>
        Ok(new { code=0,data=await policies.OperationAsync(id,version,operation,ct) });

    [HttpGet("policy/versions/{id:guid}/{version:int}/validation"),RequirePermission("mes-quality-inspection","query"),QualityPolicyReadResult]
    public async Task<IActionResult> PolicyValidation([FromServices] QualityPolicyOwnerV1 policies,Guid id,int version,CancellationToken ct) =>
        Ok(new { code=0,data=await policies.ValidateAsync(id,version,ct) });

    [HttpPost("policy/commands"),RequirePermission("mes-quality-inspection","query"),QualityPolicyBody(typeof(QualityPolicyCommandV1))]
    public async Task<IActionResult> PolicyCommand([FromServices] QualityPolicyOwnerV1 policies,[FromBody] QualityPolicyCommandV1 command,CancellationToken ct) =>
        Ok(new { code=0,data=await policies.CommandAsync(command,ct) });

    [HttpGet("policy/preview"),RequirePermission("mes-quality-inspection","query"),QualityPolicyReadResult]
    public async Task<IActionResult> PolicyPreview([FromServices] QualityPolicyOwnerV1 policies,string workOrder,Guid? hint,CancellationToken ct) =>
        Ok(new { code=0,data=await policies.PreviewAsync(workOrder,hint,ct) });

    [HttpPost("policy/entries"),RequirePermission("mes-quality-inspection","query"),QualityPolicyBody(typeof(QualityPolicyInspectionCommandV1))]
    public async Task<IActionResult> PolicyEntry([FromServices] QualityInspectionService inspections,[FromBody] QualityPolicyInspectionCommandV1 command,CancellationToken ct) =>
        Ok(new { code=0,data=await inspections.RecordPolicyAsync(command,ct) });

    [HttpPost("policy/mapped-entries"),RequirePermission("mes-quality-inspection","query"),QualityPolicyReadResult,QualityPolicyBody(typeof(QualityMappedInspectionCommandV1))]
    public async Task<IActionResult> MappedPolicyEntry([FromServices] QualityInspectionService inspections,
        [FromBody] QualityMappedInspectionCommandV1 command,CancellationToken ct) =>
        Ok(new { code=0,data=await inspections.RecordMappedPolicyAsync(command,ct) });

    [HttpGet("policy/entries/operations/{operation:guid}"),RequirePermission("mes-quality-inspection","query"),QualityPolicyReadResult]
    public async Task<IActionResult> PolicyEntryOperation([FromServices] QualityPolicyOwnerV1 policies,string workOrder,Guid operation,CancellationToken ct) =>
        Ok(new { code=0,data=await policies.InspectionOperationAsync(workOrder,operation,ct) });
}
