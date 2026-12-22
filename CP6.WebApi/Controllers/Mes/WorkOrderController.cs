using CP6.Core.Auth;
using CP6.Core.Services.Mes;
using CP6.Entity.DTOs.Mes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Mes;

/// <summary>
/// MSBBME020 / 030 — 製造指図入力・一覧 Web API
/// </summary>
[ApiController]
[Route("api/mes/work-orders")]
[Authorize]
[CP6.WebApi.Controllers.Erp.OrderOwnerResult]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class WorkOrderController : ControllerBase
{
    private readonly IWorkOrderService _service;

    public WorkOrderController(IWorkOrderService service) => _service = service;

    private string? CurrentUser => User?.Identity?.Name;

    private ExecutionIntentService Intents => (_service as IMesExecutionIntentOwner)?.ExecutionIntents
        ?? throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);

    [HttpGet("execution-intents/scope")]
    [RequirePermission("mes-work-order", "query")]
    public async Task<IActionResult> ExecutionScope(CancellationToken ct) =>
        Ok(new { code = 0, data = await Intents.ScopeAsync(ct) });

    [HttpGet("execution-intents")]
    [RequirePermission("mes-work-order", "query")]
    public async Task<IActionResult> ReadExecutionIntent([FromQuery] string executionRequestKey, CancellationToken ct) =>
        Ok(new { code = 0, data = await Intents.ReadAsync(executionRequestKey, ct) });

    private async Task<byte[]> ExecutionRequestBytes(CancellationToken ct)
    {
        using var bytes = new MemoryStream();
        await Request.Body.CopyToAsync(bytes, ct);
        return bytes.ToArray();
    }

    [HttpPost("execution-intents/check")]
    [Consumes("application/json")]
    [RequestSizeLimit(16384)]
    [RequirePermission("mes-work-order", "add")]
    public async Task<IActionResult> CheckExecutionIntent(CancellationToken ct) =>
        Ok(new { code = 0, data = await Intents.CheckAsync(await ExecutionRequestBytes(ct), ct) });

    [HttpPost("execution-intents")]
    [Consumes("application/json")]
    [RequestSizeLimit(16384)]
    [RequirePermission("mes-work-order", "query")]
    public async Task<IActionResult> RegisterExecutionIntent(CancellationToken ct)
    {
        // 保存包括空白在内的原始 UTF-8。原键重放只需读权，新登记由 Owner 再查写权。
        return Ok(new { code = 0, data = await Intents.RegisterAsync(await ExecutionRequestBytes(ct), ct) });
    }

    [HttpPost("execution-intents/close")]
    [RequirePermission("mes-work-order", "query")]
    public async Task<IActionResult> CloseExecutionIntent(ExecutionIntentIdentity expected, CancellationToken ct) =>
        Ok(new { code = 0, data = await Intents.CloseAsync(expected, ct) });

    private IWorkOrderIntakeOperationsV1 Intake => _service as IWorkOrderIntakeOperationsV1
        ?? throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);

    [HttpPost("/internal/mes/work-orders/execution-events")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    [Consumes("application/json"), RequestSizeLimit(4194304)]
    public async Task<IActionResult> AdoptExecution([FromServices] ProductionExecutionOwnerV1 execution, CancellationToken ct) =>
        ExecutionResult(await execution.WorkOrderFacts.AdoptAsync(await ExecutionRequestBytes(ct), ct));

    [HttpPost("/internal/mes/work-orders/{root:guid}/execution-events/{operation:guid}/resolve")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> ResolveExecution(Guid root, Guid operation,
        [FromServices] ProductionExecutionOwnerV1 execution, CancellationToken ct) =>
        ExecutionResult(await execution.WorkOrderFacts.ResolveAsync(root, operation, ct));

    private IActionResult ExecutionResult(WorkOrderExecutionResultV1 result) => result.State switch
    {
        "PENDING" => Accepted(result),
        "CONFLICT" => Conflict(result),
        _ => Ok(result)
    };

    [HttpGet("{root:guid}/execution-facts/{generation:guid}/revisions/{revision}")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> ExecutionFact(Guid root, Guid generation, string revision,
        [FromServices] ProductionExecutionOwnerV1 execution, CancellationToken ct) =>
        Ok(await execution.WorkOrderFacts.ReadAsync(root, generation, revision, ct));

    [HttpGet("{root:guid}/execution-commands/{operation:guid}")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> ExecutionFactOriginal(Guid root, Guid operation,
        [FromServices] ProductionExecutionOwnerV1 execution, CancellationToken ct) =>
        Ok(await execution.WorkOrderFacts.OriginalAsync(root, operation, ct));

    [HttpGet("intake/{rootId:guid}/snapshots/{snapshotId:guid}/materials")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> MaterialResponsibilities(Guid rootId, Guid snapshotId,
        [FromServices] MaterialObligationOwnerV1 materials, CancellationToken ct)
    {
        try { return Ok(new { code = 0, data = await materials.ListAsync(rootId, snapshotId, ct) }); }
        catch (CP6.Core.Services.Erp.OrderPriceCorrectionException e) when (e.Status == 404)
        { return NotFound(new { code = 404, message = "RESOURCE_NOT_FOUND" }); }
    }

    [HttpPost("/internal/mes/material-obligations/{materialObligationId}/mrp-basis/v1/read")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    [MaterialProblem, RequestSizeLimit(524288), Consumes("application/json")]
    public Task<IActionResult> ReadMaterialResidual(string materialObligationId,
        [FromServices] IMaterialResidualReaderV1 materials, CancellationToken ct) =>
        MaterialResult(materialObligationId, async id => await materials.ReadAsync(id,
            MaterialObligationOwnerV1.Parse<MaterialReadRequestV1>(await ExecutionRequestBytes(ct)), ct));

    [HttpGet("/internal/mes/material-obligations/{materialObligationId}/mrp-basis/v1/reads/{requestKey}")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    [MaterialProblem]
    public Task<IActionResult> ReadOriginalMaterialResidual(string materialObligationId, string requestKey,
        [FromServices] IMaterialResidualReaderV1 materials, CancellationToken ct) =>
        MaterialResult(materialObligationId, id => materials.OriginalAsync(id, requestKey, ct));

    [HttpPost("/internal/mes/material/v1/materials/{id}/remaining-basis")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    [MaterialProblem, RequestSizeLimit(524288), Consumes("application/json")]
    public Task<IActionResult> RemainingMaterialBasis(string id, [FromServices] IMaterialResidualReaderV1 materials, CancellationToken ct) =>
        MaterialResult(id, async obligation => await materials.RemainingAsync(obligation,
            MaterialObligationOwnerV1.Parse<MaterialBasisRequestV1>(await ExecutionRequestBytes(ct)), ct));

    private async Task<IActionResult> MaterialResult<T>(string rawId, Func<Guid, Task<T>> read)
    {
        if (!Guid.TryParseExact(rawId, "D", out var id) || id.ToString("D") != rawId)
            return MaterialProblemAttribute.Problem(400, "INVALID_WIRE", HttpContext?.TraceIdentifier);
        try { return new JsonResult(await read(id), MaterialProblemAttribute.Wire); }
        catch (CP6.Core.Services.Erp.OrderPriceCorrectionException error)
        { return MaterialProblemAttribute.Problem(error.Status, error.Message, HttpContext?.TraceIdentifier); }
    }

    // 当前读权和建单权限由同一事务内的工单 Owner 决定。
    [HttpPost("execution-intents/intake")]
    [RequestSizeLimit(65536)]
    public async Task<IActionResult> CreateFromExecutionIntent(WorkOrderIntakeCommandV1 command, CancellationToken ct) =>
        Ok(new { code = 0, data = await Intake.CreateFromIntentAsync(command, ct) });

    [HttpPost("execution-intents/intake/original")]
    [RequestSizeLimit(16384)]
    public async Task<IActionResult> ReadExecutionIntake(ExecutionIntentIdentity intent, CancellationToken ct) =>
        Ok(new { code = 0, data = await Intake.FindByIntentAsync(intent, ct) });

    [HttpPost("intake/{rootId:guid}/snapshots/{snapshotId:guid}/read")]
    public async Task<IActionResult> ReadIntakeSnapshot(Guid rootId, Guid snapshotId, CancellationToken ct)
    {
        var snapshot = await Intake.ReadManufacturingSnapshotAsync(rootId, snapshotId, ct);
        return Ok(new { code = 0, data = new { snapshot.Id, snapshot.RootId, snapshot.Source.Purpose, snapshot.Revision,
            snapshot.Configuration, OperationCount = snapshot.Operations.Length, MaterialBindingCount = snapshot.Materials.Length } });
    }

    [HttpGet("technical-inbox/{root:guid}/{delivery:guid}")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> TechnicalOriginal(Guid root, Guid delivery,
        [FromServices] WorkOrderTechnicalInboxV1 inbox, CancellationToken ct) =>
        Ok(new { code = 0, data = await inbox.OriginalAsync(root, delivery, ct) });

    [HttpPost("technical-inbox/responses")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> TechnicalResponse(WorkOrderTechnicalResponseV1 command,
        [FromServices] WorkOrderTechnicalInboxV1 inbox, CancellationToken ct) =>
        Ok(new { code = 0, data = await inbox.RespondAsync(command, ct) });

    [HttpGet("release/{root:guid}/snapshots/{snapshot:guid}")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> ReleaseContext(Guid root, Guid snapshot, [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.ContextAsync(root, snapshot, ct) });

    [HttpPost("release")]
    [RequestSizeLimit(65536)]
    public async Task<IActionResult> Release(WorkOrderReleaseCommandV1 command, [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.ReleaseAsync(command, ct) });

    [HttpGet("release/{root:guid}/original/{operation:guid}")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> ReleaseOriginal(Guid root, Guid operation, [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.OriginalAsync(root, operation, ct) });

    [HttpPost("release/quality/prepare")]
    public async Task<IActionResult> PrepareReleaseQuality(WorkOrderReleaseQualityCandidateV1 request,
        [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.PrepareQualityAsync(request, ct) });

    [HttpPost("release/resources/prepare")]
    public async Task<IActionResult> PrepareReleaseResource(WorkOrderResourceCandidateV1 request,
        [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.PrepareResourceAsync(request, ct) });

    [HttpPost("release/resources/claim")]
    public async Task<IActionResult> ClaimReleaseResource(WorkOrderResourceClaimV1 request,
        [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.ClaimResourceAsync(request, ct) });

    [HttpGet("release/{root:guid}/snapshots/{snapshot:guid}/resource-claims/{occurrence:guid}")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> ReleaseResourceOriginal(Guid root, Guid snapshot, Guid occurrence,
        [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.OriginalResourceClaimAsync(root, snapshot, occurrence, ct) });

    [HttpPost("release/suspend")]
    public async Task<IActionResult> SuspendRelease(WorkOrderReleaseSuspendV1 command, [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.SuspendAsync(command, ct) });

    [HttpGet("release/{root:guid}/suspensions/{operation:guid}")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> SuspensionOriginal(Guid root, Guid operation, [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.OriginalSuspensionAsync(root, operation, ct) });

    [HttpPost("technical-copies/apply")]
    public async Task<IActionResult> ApplyTechnicalCopy(WorkOrderTechnicalCopyCommandV1 command,
        [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.ApplyTechnicalCopyAsync(command, ct) });

    [HttpGet("technical-copies/{root:guid}/original/{operation:guid}")]
    [RequirePermission("mes-work-order", "query", HideDeniedResource = true)]
    public async Task<IActionResult> TechnicalCopyOriginal(Guid root, Guid operation,
        [FromServices] WorkOrderReleaseOwnerV1 release, CancellationToken ct) =>
        Ok(new { code = 0, data = await release.OriginalTechnicalCopyAsync(root, operation, ct) });

    private IWorkOrderCreationOperationsV1 Creations => _service as IWorkOrderCreationOperationsV1
        ?? throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE",503);

    [HttpGet("creation-context")]
    [RequirePermission("mes-work-order","add")]
    public async Task<IActionResult> CreationContext(CancellationToken ct)
        =>Ok(new{code=0,message="OK",data=await Creations.CreationContextAsync(ct)});

    [HttpGet("operations/scope")]
    [RequirePermission("mes-work-order","query")]
    public async Task<IActionResult> CreationScope(CancellationToken ct)
        =>Ok(new{code=0,message="OK",data=await Creations.CreationScopeAsync(ct)});

    // The actual Owner chooses add for a new command, query for an immutable original.
    [HttpPost("operations")]
    public async Task<IActionResult> CreateOperation(WorkOrderCreationCommandV1 request,CancellationToken ct)
    {
        try {return Ok(new{code=0,message="OK",data=await Creations.CreateCommandAsync(request,ct)});}
        catch(InvalidOperationException ex) when(ex is not CP6.Core.Services.Erp.OrderPriceCorrectionException)
        {return BadRequest(new{code=400,message=ex.Message});}
    }

    [HttpGet("operations/{operation:guid}")]
    [RequirePermission("mes-work-order","query")]
    public async Task<IActionResult> ReadCreation(Guid operation,CancellationToken ct)
        =>Ok(new{code=0,message="OK",data=await Creations.ReadCreationAsync(operation,ct)});

    [HttpPost("operations/{operation:guid}/close")]
    [RequirePermission("mes-work-order","query")]
    public async Task<IActionResult> CloseCreation(Guid operation,CancellationToken ct)
        =>Ok(new{code=0,message="OK",data=await Creations.CloseCreationAsync(operation,ct)});



    /// <summary>採番取得 — GET /api/mes/work-orders/next-seq</summary>
    [HttpGet("next-seq")] // Legacy alias retains CSRF protection; preferred client uses POST.
    [HttpPost("next-seq")]
    [RequirePermission("mes-work-order", "add")]
    public async Task<IActionResult> GetNextSeq()
    {
        var seq = await _service.NextSequenceAsync();
        return Ok(new { code = 0, message = "OK", data = new { sequence = seq } });
    }

    /// <summary>ME030 — 一覧検索 GET /api/mes/work-orders</summary>
    [HttpGet]
    [RequirePermission("mes-work-order", "query")]
    public async Task<IActionResult> Search([FromQuery] WorkOrderSearchQuery query)
    {
        var r = await _service.SearchAsync(query);
        return Ok(new { code = 0, message = "OK", data = r });
    }

    /// <summary>ME020 — 単条 GET /api/mes/work-orders/{no}</summary>
    [HttpGet("{no}")]
    [RequirePermission("mes-work-order", "query")]
    public async Task<IActionResult> Get(string no)
    {
        var dto = await _service.GetByNoAsync(no);
        if (dto == null) return NotFound(new { code = 404, message = "ME-MSG-040" });
        return Ok(new { code = 0, message = "OK", data = dto });
    }

    /// <summary>ME020 — 新建 POST /api/mes/work-orders</summary>
    [HttpPost]
    [RequirePermission("mes-work-order", "add")]
    public async Task<IActionResult> Create([FromBody] WorkOrderDto dto)
    {
        try
        {
            var no = await _service.CreateAsync(dto, CurrentUser);
            return Ok(new { code = 0, message = "ME-MSG-041", data = new { workOrderNo = no } });
        }
        catch (InvalidOperationException ex) when (ex is not CP6.Core.Services.Erp.OrderPriceCorrectionException)
        {
            return BadRequest(new { code = 400, message = ex.Message });
        }
    }

    /// <summary>ME020 — 訂正 PUT /api/mes/work-orders/{no}</summary>
    [HttpPut("{no}")]
    [RequirePermission("mes-work-order", "edit")]
    public async Task<IActionResult> Update(string no, [FromBody] WorkOrderDto dto)
    {
        try
        {
            await _service.UpdateAsync(no, dto, CurrentUser);
            return Ok(new { code = 0, message = "ME-MSG-041" });
        }
        catch (InvalidOperationException ex) when (ex is not CP6.Core.Services.Erp.OrderPriceCorrectionException)
        {
            return BadRequest(new { code = 400, message = ex.Message });
        }
    }

    /// <summary>ME030 — 削除 DELETE /api/mes/work-orders/{no}</summary>
    [HttpDelete("{no}")]
    [RequirePermission("mes-work-order", "del")]
    public async Task<IActionResult> Delete(string no, [FromBody] DeleteRequest? body = null)
    {
        try
        {
            await _service.DeleteAsync(no, body?.RowVersion, CurrentUser);
            return Ok(new { code = 0, message = "ME-MSG-041" });
        }
        catch (InvalidOperationException ex) when (ex is not CP6.Core.Services.Erp.OrderPriceCorrectionException)
        {
            return BadRequest(new { code = 400, message = ex.Message });
        }
    }

    /// <summary>ME020 — 指図発行 POST /api/mes/work-orders/{no}/issue</summary>
    [HttpPost("{no}/issue")]
    [RequirePermission("mes-work-order", "issue")]
    public async Task<IActionResult> Issue(string no)
    {
        try
        {
            await _service.IssueAsync(no, CurrentUser);
            return Ok(new { code = 0, message = "ME-MSG-041" });
        }
        catch (InvalidOperationException ex) when (ex is not CP6.Core.Services.Erp.OrderPriceCorrectionException)
        {
            return BadRequest(new { code = 400, message = ex.Message });
        }
    }

    /// <summary>ME020 — 受注 → 指図 自動展開 POST /api/mes/work-orders/expand-from-order</summary>
    [HttpPost("expand-from-order")]
    [RequirePermission("mes-work-order", "add")]
    public async Task<IActionResult> ExpandFromOrder([FromBody] ExpandFromOrderRequest req)
    {
        try
        {
            var nos = await _service.ExpandFromOrderAsync(req, CurrentUser);
            return Ok(new { code = 0, message = "ME-MSG-041", data = new { workOrderNos = nos } });
        }
        catch (InvalidOperationException ex) when (ex is not CP6.Core.Services.Erp.OrderPriceCorrectionException)
        {
            return BadRequest(new { code = 400, message = ex.Message });
        }
    }

    public class DeleteRequest
    {
        public byte[]? RowVersion { get; set; }
    }
}
