using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceCataloguePreflightV1<T>(Guid ScopeId, T Command) where T : class;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceCatalogueChangeV1<T>(Guid ScopeId, Guid PreflightId, T Command) where T : class;

public sealed partial class ResourceWriteGateV1
{
    public Task<ResourcePreflightV1> PrepareAssignmentAsync(ResourceCataloguePreflightV1<ResourceAssignmentCommandV1> request,
        string? conditionHeader, CancellationToken ct = default)
        => PrepareCatalogue("MACHINE", request.Command.Plan.Machine.Id, "assignment-edit", request.ScopeId, request.Command, conditionHeader, ct);

    public Task<ResourcePreflightV1> PrepareCapabilityAsync(string kind,
        ResourceCataloguePreflightV1<ResourceCapabilityCommandV1> request, string? conditionHeader, CancellationToken ct = default)
        => PrepareCatalogue(kind, request.Command.Body.Source.Id, "capability-edit", request.ScopeId, request.Command, conditionHeader, ct);

    public Task<ResourcePreflightV1> PrepareApprovalAsync(ResourceCataloguePreflightV1<ResourceCapabilityApprovalCommandV1> request,
        string? conditionHeader, CancellationToken ct = default)
        => PrepareCatalogue("MACHINE", request.Command.Declaration.Id, "capability-approve", request.ScopeId, request.Command, conditionHeader, ct);

    private Task<ResourcePreflightV1> PrepareCatalogue<T>(string kind, Guid id, string action, Guid scopeId, T input,
        string? conditionHeader, CancellationToken ct) where T : class
    {
        var candidate = OperationsOwnerV1.Freeze(input);
        return Authority.ExecuteAsync(Resource(kind), action, true, async (access, token) =>
        {
            var store = new ResourceGateStoreV1(db);
            var (subjectDigest, at) = await CheckCatalogueChange(access, store, kind, id, scopeId, candidate, conditionHeader, token);
            return await store.SavePreflight(access.ActorId, "RESOURCE_CHANGE", ResourceGateStoreV1.Digest(new { action, candidate }),
                subjectDigest, at, token);
        }, ct);
    }

    internal async Task RequireCatalogueChangeAsync<T>(OperationsAccessV1 access, string kind, Guid id, string action, Guid scopeId,
        Guid preflightId, T candidate, string? conditionHeader, CancellationToken ct) where T : class
    {
        if (preflightId == Guid.Empty) throw Error("PREFLIGHT_REQUIRED", 428);
        var store = new ResourceGateStoreV1(db);
        var (subjectDigest, at) = await CheckCatalogueChange(access, store, kind, id, scopeId, candidate, conditionHeader, ct);
        await store.ComparePreflight(preflightId, access.ActorId, "RESOURCE_CHANGE", ResourceGateStoreV1.Digest(new { action, candidate }),
            subjectDigest, at, ct);
    }

    internal async Task<ResourceSourceResultV1> RecoverCatalogueAsync(OperationsAccessV1 access, string kind, Guid id,
        MainOwnerOperationJournalV1.Original original, byte[] input, Func<Task<ResourceSourceResultV1>> disclose, CancellationToken ct)
    {
        try
        {
            if (original.Actor != access.ActorId || original.State != "CLOSED" && !original.Objects.SequenceEqual(new[] { id }))
                throw ResourceGateStoreV1.NotFound();
            await RequireMasterRead(access, kind, id, ct);
            var result = await disclose();
            if (!MainOwnerOperationJournalV1.Matches(original, input))
                throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
            return result;
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw ResourceGateStoreV1.NotFound();
        }
    }

    private async Task<(string Digest, DateTimeOffset DecisionTime)> CheckCatalogueChange(OperationsAccessV1 access,
        ResourceGateStoreV1 store, string kind, Guid id, Guid scopeId, object candidate, string? conditionHeader, CancellationToken ct)
    {
        await store.Fence(ct);
        var assignment = candidate as ResourceAssignmentCommandV1;
        var centers = assignment?.Plan?.Intervals;
        if (assignment is not null && (centers is null || centers.Length > 100 || centers.Any(interval => interval?.WorkCenter is null)))
            throw Error("RESOURCE_ASSIGNMENT_INPUT_INVALID", 400);
        var (subject, condition, time) = await ReadCondition(access, store, kind, id, ct,
            centers?.Select(interval => interval.WorkCenter.Id));
        signing.Require(conditionHeader, condition);
        if (subject.Effect is not { } plan) throw Error("RESOURCE_EFFECT_PLAN_REQUIRED", 412);
        var scope = await store.RequireScope(scopeId, plan.Site.Id, null, ct);
        if (!scope.Covers(time, null)) throw Error("OWNER_PROTOCOL_NOT_READY", 412);
        if (await store.HasObligations(kind, id, time, null, ct)) throw Error("RESOURCE_CLAIM_HELD", 409);
        var witnesses = new List<ResourceScopeSubjectV1>();
        if (assignment is not null)
        {
            foreach (var active in plan.Segments.Where(segment => segment.Lifecycle == "ACTIVE" && (segment.ValidTo is null || segment.ValidTo > time)))
                witnesses.AddRange(await RequireAssignmentCoverage(access, store, subject,
                    active.ValidFrom < time ? time : active.ValidFrom, active.ValidTo, ct, assignment.Plan));
        }
        return (ResourceGateStoreV1.Digest(new { condition, scope, witnesses }), time);
    }
}
