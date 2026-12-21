using CP6.Core.Services.Wms.Replenish;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Plm;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace CP6.WebApi.Controllers.Wms;

[ApiController,Authorize,Route("api/wms/replenish/v1"),OrderOwnerResult,DocumentReviewAvailability]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class ReplenishPlanningController(ReplenishPlanningOwnerV1 owner):ControllerBase
{
    [HttpGet("orders/{id:guid}/source-demand")]
    public Task<RepSourceDemandV1> SourceDemand(Guid id,CancellationToken ct)=>owner.SourceDemandAsync(id,ct);
    [HttpGet("planning-operations/{key}")]
    public Task<RepOperationV1> PlanningOperation(string key,CancellationToken ct)=>owner.PlanningOperationAsync(key,ct);
    [HttpGet("context")]public Task<object> Context(CancellationToken ct)=>owner.ContextAsync(ct);
    [HttpPost("simulation/observations"),RequestSizeLimit(2097152)]public Task<RepRefV1> Simulation(RepSimulationInputV1 c,CancellationToken ct)=>owner.PublishSimulationAsync(c,ct);
    [HttpPost("simulation/stock-opening"),RequestSizeLimit(2097152)]public Task<RepRefV1> StockOpening(RepStockOpeningV1 c,CancellationToken ct)=>owner.OpenSimulatedStockAsync(c,ct);
    [HttpPost("suggestions"),RequestSizeLimit(2097152)]public async Task<IActionResult> Suggest(RepSuggestInputV1 c,CancellationToken ct)
    {var result=await owner.SuggestAsync(c,ct);return StatusCode(owner.Replayed?200:201,result);}
    [HttpGet("suggestions/{id:guid}")]public Task<RepSuggestionV1> Suggestion(Guid id,CancellationToken ct)=>owner.SuggestionAsync(id,ct);
    [HttpGet("allocation-plans/{id:guid}")]public Task<RepPlanV1> Plan(Guid id,CancellationToken ct)=>owner.PlanAsync(id,ct);
    [HttpGet("cuts/{id:guid}")]public Task<RepCutV1> Cut(Guid id,CancellationToken ct)=>owner.CutAsync(id,ct);
    [HttpPost("batches"),RequestSizeLimit(2097152)]public async Task<IActionResult> Generate(RepBatchInputV1 c,CancellationToken ct)
    {var result=await owner.GenerateAsync(c,ct);return StatusCode(owner.Replayed?200:201,result);}
    [HttpGet("batches/{id:guid}")]public Task<RepBatchV1> Batch(Guid id,CancellationToken ct)=>owner.BatchAsync(id,ct);
    [HttpGet("orders/{id:guid}")]public Task<RepOrderV1> Order(Guid id,CancellationToken ct)=>owner.OrderAsync(id,ct);
    [HttpPost("orders"),RequestSizeLimit(2097152)]public async Task<IActionResult> CreateDraft(RepDraftInputV1 c,CancellationToken ct)
    {var result=await owner.CreateDraftAsync(c,ct);return StatusCode(owner.Replayed?200:201,result);}
    [HttpPatch("orders/{id:guid}"),RequestSizeLimit(2097152)]public Task<RepOrderV1> EditDraft(Guid id,RepDraftInputV1 c,CancellationToken ct)=>owner.EditDraftAsync(id,c,ct);
    [HttpGet("orders/{id:guid}/history")]public Task<object> History(Guid id,[FromQuery]long afterRevision=0,[FromQuery]int limit=50,CancellationToken ct=default)=>owner.OrderHistoryAsync(id,afterRevision,limit,ct);
    [HttpPost("orders/{id:guid}/prepare")]public async Task<IActionResult> Prepare(Guid id,RepCommandV1 c,CancellationToken ct)
    {var result=await owner.PrepareAsync(id,c,ct);return StatusCode(result.CanDispatch?200:202,result);}
    [HttpPost("orders/{id:guid}/transfer-prepare")]public Task<RepOrderV1> PrepareTransfer(Guid id,RepCommandV1 c,CancellationToken ct)=>owner.PrepareTransferAsync(id,c,ct);
    [HttpPost("orders/{id:guid}/transfer-approve")]public Task<RepOrderV1> ApproveTransfer(Guid id,RepExecutionCommandV1 c,CancellationToken ct)=>owner.ExecutionAsync(id,"approve",c,ct);
    [HttpPost("orders/{id:guid}/dispatch")]public Task<RepOrderV1> Dispatch(Guid id,RepExecutionCommandV1 c,CancellationToken ct)=>owner.ExecutionAsync(id,"dispatch",c,ct);
    [HttpPost("orders/{id:guid}/complete")]public Task<RepOrderV1> Complete(Guid id,RepExecutionCommandV1 c,CancellationToken ct)=>owner.ExecutionAsync(id,"complete",c,ct);
    [HttpPost("orders/{id:guid}/stop")]public Task<RepOrderV1> Stop(Guid id,RepExecutionCommandV1 c,CancellationToken ct)=>owner.ExecutionAsync(id,"stop",c,ct);
    [HttpGet("orders/{id:guid}/execution-link")]public Task<RepTransferLinkV1?> ExecutionLink(Guid id,CancellationToken ct)=>owner.ExecutionLinkAsync(id,ct);
    [HttpGet("active-intents/{id:guid}")]public Task<RepIntentV1> Intent(Guid id,CancellationToken ct)=>owner.IntentAsync(id,ct);
    [HttpGet("operations/{key}")]public Task<RepOperationV1> Operation(string key,CancellationToken ct)=>owner.OperationAsync(key,ct);
    [HttpGet("orders/{id:guid}/stock-operations/{key}")]public Task<RepOperationV1> StockOperation(Guid id,string key,CancellationToken ct)=>owner.StockOperationAsync(id,key,ct);
}
