using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Mes;

[ApiController, Authorize, Route("api/mes/res/v1/resources/{kind}/{id:guid}"), OrderOwnerResult]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ResourceControlController(ResourceWriteGateV1 gate,
    ResourceAssignmentOwnerV1 assignments, ResourceCapabilityOwnerV1 capabilities) : ControllerBase
{
    private string? Condition => Request.Headers.TryGetValue("X-Resource-Write-Token", out var value) ? value.ToString() : null;

    [HttpGet("effects/{version}")]
    public Task<ResourceEffectPlanV1> ReadEffect(string kind, Guid id, string version, CancellationToken ct)
        => gate.ReadEffectAsync(kind, id, version, ct);

    [HttpGet("effect-commands/{commandId:guid}")]
    public Task<ResourceEffectOperationV1> ReadEffectCommand(string kind, Guid id, Guid commandId, CancellationToken ct)
        => gate.EffectOperationAsync(kind, id, commandId, false, ct);

    [HttpPost("effect-commands/{commandId:guid}/close")]
    public Task<ResourceEffectOperationV1> CloseEffectCommand(string kind, Guid id, Guid commandId, CancellationToken ct)
        => gate.EffectOperationAsync(kind, id, commandId, true, ct);

    [HttpPost("effect-draft"), RequestSizeLimit(65536)]
    public Task<ResourceEffectResultV1> RegisterEffectDraft(string kind, Guid id, [FromHeader(Name = "X-Command-Id")] Guid commandId,
        ResourceEffectDraftV1 input, CancellationToken ct)
        => gate.RegisterDraftAsync(kind, id, commandId, input, Condition, ct);

    [HttpPost("change-preflights"), RequestSizeLimit(65536)]
    public Task<ResourcePreflightV1> PrepareLifecycle(string kind, Guid id, ResourceLifecycleCandidateV1 input, CancellationToken ct)
        => gate.PrepareLifecycleAsync(kind, id, input, Condition, ct);

    [HttpPost("lifecycle"), RequestSizeLimit(65536)]
    public Task<ResourceEffectResultV1> ChangeLifecycle(string kind, Guid id, [FromHeader(Name = "X-Command-Id")] Guid commandId,
        ResourceLifecycleCommandV1 input, CancellationToken ct)
        => gate.ChangeLifecycleAsync(kind, id, commandId, input, Condition, ct);

    [HttpPost("assignment-preflights"), RequestSizeLimit(65536)]
    public Task<ResourcePreflightV1> PrepareAssignment(string kind, Guid id,
        ResourceCataloguePreflightV1<ResourceAssignmentCommandV1> input, CancellationToken ct)
    {
        Target(kind, id, input.Command?.Plan?.Machine);
        return gate.PrepareAssignmentAsync(input, Condition, ct);
    }

    [HttpPut("assignments"), RequestSizeLimit(65536)]
    public Task<ResourceSourceResultV1> WriteAssignment(string kind, Guid id,
        ResourceCatalogueChangeV1<ResourceAssignmentCommandV1> input, CancellationToken ct)
    {
        Target(kind, id, input.Command?.Plan?.Machine);
        return assignments.SaveGuardedAsync(input, gate, Condition, ct);
    }

    [HttpPost("capability-preflights"), RequestSizeLimit(65536)]
    public Task<ResourcePreflightV1> PrepareCapability(string kind, Guid id,
        ResourceCataloguePreflightV1<ResourceCapabilityCommandV1> input, CancellationToken ct)
    {
        Target(kind, id, input.Command?.Body?.Source);
        return gate.PrepareCapabilityAsync(kind, input, Condition, ct);
    }

    [HttpPut("capabilities"), RequestSizeLimit(65536)]
    public Task<ResourceSourceResultV1> WriteCapability(string kind, Guid id,
        ResourceCatalogueChangeV1<ResourceCapabilityCommandV1> input, CancellationToken ct)
    {
        Target(kind, id, input.Command?.Body?.Source);
        return capabilities.SaveGuardedAsync(kind, input, gate, Condition, ct);
    }

    [HttpPost("capability-approval-preflights"), RequestSizeLimit(65536)]
    public Task<ResourcePreflightV1> PrepareCapabilityApproval(string kind, Guid id,
        ResourceCataloguePreflightV1<ResourceCapabilityApprovalCommandV1> input, CancellationToken ct)
    {
        if (kind != "MACHINE" || input.Command?.Declaration is not { } declaration || declaration.Id != id || declaration.Kind != kind)
            throw TargetMismatch();
        return gate.PrepareApprovalAsync(input, Condition, ct);
    }

    [HttpPost("capability-approvals"), RequestSizeLimit(65536)]
    public Task<ResourceSourceResultV1> ApproveCapability(string kind, Guid id,
        ResourceCatalogueChangeV1<ResourceCapabilityApprovalCommandV1> input, CancellationToken ct)
    {
        if (kind != "MACHINE" || input.Command?.Declaration is not { } declaration || declaration.Id != id || declaration.Kind != kind)
            throw TargetMismatch();
        return capabilities.ApproveGuardedAsync(kind, input, gate, Condition, ct);
    }

    private static void Target(string kind, Guid id, ResourceSourceRefV1? reference)
    {
        if (id == Guid.Empty || reference is null || reference.Id != id || reference.Kind != kind)
            throw TargetMismatch();
    }

    private static OrderPriceCorrectionException TargetMismatch() => new("RESOURCE_ROUTE_TARGET_CHANGED", 400);
}
