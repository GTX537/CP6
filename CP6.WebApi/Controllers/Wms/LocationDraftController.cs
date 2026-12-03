using CP6.Core.Services.Wms;
using CP6.Core.Services.Erp;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Plm;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace CP6.WebApi.Controllers.Wms;
[ApiController,Authorize,Route("api/wms/warehouses/{warehouse:guid}/location-drafts-v1"),OrderOwnerResult,DocumentReviewAvailability]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class LocationDraftController(LocationDraftOwnerV1 owner):ControllerBase
{
    private IActionResult Result<T>(T value){Response.Headers.CacheControl="no-store";return Ok(new{code=0,data=value});}
    [HttpGet("scope")]public async Task<IActionResult> Scope(Guid warehouse,CancellationToken ct)=>Result(await owner.ScopeAsync(warehouse,ct));
    [HttpGet("creation-context")]public async Task<IActionResult> Context(Guid warehouse,CancellationToken ct)=>Result(await owner.ContextAsync(warehouse,ct));
    [HttpGet]public async Task<IActionResult> List(Guid warehouse,[FromQuery]int page=1,CancellationToken ct=default)=>Result(await owner.ListAsync(warehouse,page,ct));
    [HttpGet("{id:guid}")]public Task<IActionResult> Read(Guid warehouse,Guid id,CancellationToken ct)=>
        Visible(async()=>Result(await owner.ReadAsync(warehouse,id,ct)));
    [HttpPost,RequestSizeLimit(16384)]public async Task<IActionResult> Create(Guid warehouse,LocationDraftCommandV1 command,CancellationToken ct)
    {
        try { var r=await owner.CreateAsync(warehouse,command,ct);Response.Headers.ETag=r.Etag;return Result(r); }
        catch(OrderPriceCorrectionException e) when(e.Status is 403 or 404 || e.Message=="PHYSICAL_SITE_UNAVAILABLE")
        { return Missing(); }
    }
    [HttpGet("operations/{id:guid}")]public Task<IActionResult> Operation(Guid warehouse,Guid id,CancellationToken ct)=>
        Visible(async()=>
        {
            var original=await owner.OperationAsync(warehouse,id,false,ct);
            return original.State=="UNKNOWN"?Missing():Result(original);
        });
    [HttpPost("operations/{id:guid}/close")]public Task<IActionResult> Close(Guid warehouse,Guid id,CancellationToken ct)=>
        Visible(async()=>Result(await owner.OperationAsync(warehouse,id,true,ct)));

    private IActionResult Missing()=>NotFound(new{code=404,message="LOCATION_ORIGINAL_NOT_FOUND"});
    private async Task<IActionResult> Visible(Func<Task<IActionResult>> read)
    {
        try{return await read();}
        catch(OrderPriceCorrectionException error) when(error.Status is 403 or 404 ||
            error.Message is "PHYSICAL_SITE_UNAVAILABLE" or "INITIALIZATION_FENCE_UNSUPPORTED"){return Missing();}
    }
}
