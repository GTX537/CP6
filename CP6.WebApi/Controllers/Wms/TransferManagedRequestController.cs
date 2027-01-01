using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms.Transfer;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Plm;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace CP6.WebApi.Controllers.Wms;

[ApiController, Authorize, Route("api/wms/transfer/v1"), OrderOwnerResult, DocumentReviewAvailability]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TransferManagedRequestController(TransferRequestOwnerV1 owner) : ControllerBase
{
    private void RequireOperation(Guid operation)
    {
        var keys = Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !Guid.TryParseExact(keys[0], "D", out var key) || key != operation)
            throw new OrderPriceCorrectionException("TRANSFER_COMMAND_INVALID", 400);
    }

    [HttpPost("requests"), RequestSizeLimit(2097152)]
    public async Task<IActionResult> Create(TransferManagedCreateV1 command, CancellationToken ct)
    {
        RequireOperation(command.OperationId);
        var original = await owner.CreateManagedAsync(command, ct);
        Response.Headers.ETag = original.Request.Etag;
        return StatusCode(201, original);
    }

    private async Task<IActionResult> Edit(Guid id, TransferManagedEditV1 command, CancellationToken ct)
    {
        RequireOperation(command.OperationId);
        var tags = Request.Headers.IfMatch;
        if (tags.Count == 0) throw new OrderPriceCorrectionException("TRANSFER_EXPECTED_REQUIRED", 428);
        if (tags.Count != 1 || tags[0] != command.Etag)
            throw new OrderPriceCorrectionException("TRANSFER_REQUEST_CHANGED", 412);
        var result = await owner.EditManagedAsync(id, command, ct);
        Response.Headers.ETag = result.Request.Etag;
        return Ok(result);
    }

    [HttpGet("requests/{id:guid}")]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct)
    {
        var view = await owner.ReadManagedAsync(id, ct);
        Response.Headers.ETag = view.Etag;
        return Ok(view);
    }

    [HttpPost("requests/{id:guid}/decisions/{actionCode}"), RequestSizeLimit(2097152)]
    public async Task<IActionResult> Decide(Guid id, string actionCode,
        [ModelBinder(BinderType = typeof(TransferDecisionBinder))] object command, CancellationToken ct)
    {
        if (command is TransferManagedEditV1 edit) return await Edit(id, edit, ct);
        var decision = (TransferManagedDecisionV1)command;
        RequireOperation(decision.OperationId);
        var tags = Request.Headers.IfMatch;
        if (tags.Count != 0 && (tags.Count != 1 || tags[0] != decision.Etag))
            throw new OrderPriceCorrectionException("TRANSFER_REQUEST_CHANGED", 412);
        var result = await owner.DecideManagedAsync(id, actionCode, decision, ct);
        Response.Headers.ETag = result.Request.Etag;
        return Ok(result);
    }

    [HttpGet("operations/{operation:guid}")]
    public async Task<IActionResult> Operation(Guid operation, CancellationToken ct) =>
        Ok(await owner.ManagedOperationAsync(operation, ct));

    [HttpGet("material-links/{source:guid}")]
    public async Task<IActionResult> Material(Guid source, CancellationToken ct) =>
        Ok(await owner.ReadManagedMatLinkAsync(source, ct));
}

// 按已登记动作选择封闭正文，仍由 MVC 原有格式化器处理未知字段、必填项和模型错误。
internal sealed class TransferDecisionBinder(IModelMetadataProvider metadata, IModelBinderFactory factory) : IModelBinder
{
    public async Task BindModelAsync(ModelBindingContext context)
    {
        var type = context.ActionContext.RouteData.Values["actionCode"] is "EDIT"
            ? typeof(TransferManagedEditV1) : typeof(TransferManagedDecisionV1);
        var model = metadata.GetMetadataForType(type);
        var info = new BindingInfo { BindingSource = BindingSource.Body };
        var binder = factory.CreateBinder(new() { Metadata = model, BindingInfo = info });
        var body = DefaultModelBindingContext.CreateBindingContext(context.ActionContext, context.ValueProvider,
            model, info, context.ModelName);
        await binder.BindModelAsync(body);
        context.Result = body.Result;
        if (body.Result.Model is { } value)
            context.ValidationState[value] = new ValidationStateEntry { Metadata = model };
    }
}
