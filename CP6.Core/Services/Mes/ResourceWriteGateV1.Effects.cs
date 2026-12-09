using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceEffectDraftV1(EngineeringSourceRefV1 Site, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceLifecycleCandidateV1(string Action, string? EffectiveFrom, Guid ScopeId, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceLifecycleCommandV1(ResourceLifecycleCandidateV1 Candidate, Guid PreflightId);

public sealed record ResourceEffectResultV1(Guid CommandId, string Kind, Guid ResourceId, ResourceEffectPlanV1 Plan);
public sealed record ResourceEffectOperationV1(Guid CommandId, string Kind, Guid ResourceId, string State, ResourceEffectResultV1? Result);

public sealed partial class ResourceWriteGateV1
{
    private const string EffectContract = "Main.Mes.ResourceControl.effect.v1";

    public Task<ResourceEffectResultV1> RegisterDraftAsync(string kind, Guid id, Guid commandId, ResourceEffectDraftV1 request,
        string? conditionHeader, CancellationToken ct = default)
    {
        if (request?.Site is null || request.Site.Id == Guid.Empty) throw Error("RESOURCE_SITE_REQUIRED", 400);
        ResourceCapabilityValuesV1.Text(request.Reason, 2000);
        var input = OperationsOwnerV1.Freeze(request);
        var bytes = MainOwnerOperationJournalV1.Encode(new { kind, id, draft = input });
        return WriteEffect(kind, id, commandId, "effect-manage", conditionHeader, bytes, async (access, state, store, token) =>
        {
            if (state.Subject.Effect is not null) throw Error("RESOURCE_EFFECT_ALREADY_REGISTERED", 409);
            await RequireSite(access, input.Site, token);
            return new("1", input.Site, [new(state.At, null, "DRAFT")]);
        }, ct);
    }

    public async Task<ResourcePreflightV1> PrepareLifecycleAsync(string kind, Guid id, ResourceLifecycleCandidateV1 request,
        string? conditionHeader, CancellationToken ct = default)
    {
        if (id == Guid.Empty) throw ResourceGateStoreV1.NotFound();
        var candidate = NormalizeLifecycle(request);
        return await Authority.ExecuteAsync(Resource(kind), LifecycleAction(candidate.Action), true, async (access, token) =>
        {
            var store = new ResourceGateStoreV1(db);
            await store.Fence(token);
            var state = await ReadCondition(access, store, kind, id, token);
            signing.Require(conditionHeader, state.Condition);
            var proposal = await CheckLifecycle(access, store, state, candidate, token);
            return await store.SavePreflight(access.ActorId, "RESOURCE_CHANGE", ResourceGateStoreV1.Digest(candidate),
                proposal.Subjects, proposal.DecisionTime, token);
        }, ct);
    }

    public Task<ResourceEffectResultV1> ChangeLifecycleAsync(string kind, Guid id, Guid commandId, ResourceLifecycleCommandV1 request,
        string? conditionHeader, CancellationToken ct = default)
    {
        if (request?.PreflightId is null || request.PreflightId == Guid.Empty) throw Error("PREFLIGHT_REQUIRED", 428);
        var candidate = NormalizeLifecycle(request.Candidate);
        var bytes = MainOwnerOperationJournalV1.Encode(new { kind, id, candidate, request.PreflightId });
        return WriteEffect(kind, id, commandId, LifecycleAction(candidate.Action), conditionHeader, bytes, async (access, state, store, token) =>
        {
            var proposal = await CheckLifecycle(access, store, state, candidate, token);
            await store.ComparePreflight(request.PreflightId, access.ActorId, "RESOURCE_CHANGE", ResourceGateStoreV1.Digest(candidate),
                proposal.Subjects, proposal.DecisionTime, token);
            return proposal.Plan;
        }, ct);
    }

    private Task<ResourceEffectResultV1> WriteEffect(string kind, Guid id, Guid commandId, string action, string? conditionHeader,
        byte[] bytes, Func<OperationsAccessV1, (ResourceGateSubjectV1 Subject, ResourceWriteConditionV1 Condition, DateTimeOffset At),
            ResourceGateStoreV1, CancellationToken, Task<ResourceEffectPlanV1>> decide, CancellationToken ct)
    {
        if (id == Guid.Empty || commandId == Guid.Empty) throw Error("RESOURCE_COMMAND_INVALID", 400);
        var journal = new MainOwnerOperationJournalV1(db);
        return RetryAsync(Execute, ct);

        Task<ResourceEffectResultV1> Execute()
        {
            MainOwnerOperationJournalV1.Original? original = null;
            return Authority.ExecuteAsync(Resource(kind), action, true, async (access, token) =>
            {
                var store = new ResourceGateStoreV1(db);
                await store.Fence(token);
                if (original is not null)
                {
                    var recovered = await ReadEffectOriginal(access, kind, id, commandId, original, token);
                    if (recovered.Result is not { } result) throw Error("ORIGINAL_OPERATION_CLOSED", 409);
                    if (!MainOwnerOperationJournalV1.Matches(original, bytes))
                        throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                    return result;
                }

                var state = await ReadCondition(access, store, kind, id, token);
                signing.Require(conditionHeader, state.Condition);
                var plan = await decide(access, state, store, token);
                await store.AppendEffect(kind, id, commandId, plan, token);
                var saved = new ResourceEffectResultV1(commandId, kind, id, plan);
                await journal.Store(WriteJournal, EffectContract, commandId, access.ActorId, bytes, saved, [id],
                    new { action, before = state.Subject.Effect?.Version, after = plan.Version, site = plan.Site }, token);
                return saved;
            }, ct, actionAtFence: async token =>
            {
                await ResourceGateLocksV1.Command(db, commandId, token);
                original = await journal.Read(WriteJournal, commandId, token);
                return original is null ? action : "query";
            });
        }
    }

    public async Task<ResourceEffectOperationV1> EffectOperationAsync(string kind, Guid id, Guid commandId, bool close,
        CancellationToken ct = default)
    {
        if (id == Guid.Empty || commandId == Guid.Empty) throw ResourceGateStoreV1.NotFound();
        try
        {
            return await Authority.ExecuteAsync(Resource(kind), "query", close, async (access, token) =>
            {
                if (close) await ResourceGateLocksV1.Command(db, commandId, token);
                await RequireMasterRead(access, kind, id, token);
                var journal = new MainOwnerOperationJournalV1(db);
                var original = await journal.Read(WriteJournal, commandId, token);
                if (original is not null) return await ReadEffectOriginal(access, kind, id, commandId, original, token);
                if (!close) throw ResourceGateStoreV1.NotFound();
                var sealedCommand = new ResourceEffectOperationV1(commandId, kind, id, "CLOSED", null);
                await journal.Store(WriteJournal, EffectContract, commandId, access.ActorId, null, sealedCommand, [id],
                    new { action = "close-resource-effect-command", id }, token);
                return sealedCommand;
            }, ct, readOnlyAuthorityFence: !close);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw ResourceGateStoreV1.NotFound();
        }
    }

    private async Task<ResourceEffectOperationV1> ReadEffectOriginal(OperationsAccessV1 access, string kind, Guid id,
        Guid commandId, MainOwnerOperationJournalV1.Original original, CancellationToken ct)
    {
        if (original.Contract != EffectContract || original.Actor != access.ActorId ||
            !original.Objects.SequenceEqual(new[] { id })) throw ResourceGateStoreV1.NotFound();
        await RequireMasterRead(access, kind, id, ct);
        if (original.State == "CLOSED")
        {
            var prior = JsonSerializer.Deserialize<ResourceEffectOperationV1>(original.Result);
            if (prior is null || prior.CommandId != commandId || prior.Kind != kind || prior.ResourceId != id)
                throw ResourceGateStoreV1.NotFound();
            return prior;
        }
        var result = original.State == "COMMITTED" ? JsonSerializer.Deserialize<ResourceEffectResultV1>(original.Result) : null;
        if (result is null || result.CommandId != commandId || result.Kind != kind || result.ResourceId != id)
            throw ResourceGateStoreV1.NotFound();
        try { await RequireSite(access, result.Plan.Site, ct, requireCurrent: false); }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw ResourceGateStoreV1.NotFound(); }
        return new(commandId, kind, id, "COMMITTED", result);
    }

    private static ResourceLifecycleCandidateV1 NormalizeLifecycle(ResourceLifecycleCandidateV1 input)
    {
        if (input is null || input.ScopeId == Guid.Empty) throw Error("RESOURCE_LIFECYCLE_CANDIDATE_INVALID", 400);
        LifecycleAction(input.Action);
        ResourceCapabilityValuesV1.Text(input.Reason, 2000);
        return input with { EffectiveFrom = input.EffectiveFrom is null ? null :
            ResourceCapabilityValuesV1.Time(input.EffectiveFrom).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture) };
    }

    private static string LifecycleAction(string action) => action switch
    {
        "ACTIVATE" or "REACTIVATE" => "effect-activate",
        "DEACTIVATE" => "effect-deactivate",
        _ => throw Error("RESOURCE_LIFECYCLE_ACTION_INVALID", 400)
    };

    private async Task<(ResourceEffectPlanV1 Plan, string Subjects, DateTimeOffset DecisionTime)> CheckLifecycle(
        OperationsAccessV1 access, ResourceGateStoreV1 store,
        (ResourceGateSubjectV1 Subject, ResourceWriteConditionV1 Condition, DateTimeOffset At) state,
        ResourceLifecycleCandidateV1 candidate, CancellationToken ct)
    {
        var subject = state.Subject;
        var plan = subject.Effect ?? throw Error("RESOURCE_EFFECT_PLAN_REQUIRED", 412);
        var scope = await store.RequireScope(candidate.ScopeId, plan.Site.Id, null, ct);
        var now = state.At;
        var start = candidate.EffectiveFrom is null ? now : ResourceCapabilityValuesV1.Time(candidate.EffectiveFrom);
        if (start < now) throw Error("RESOURCE_EFFECT_IN_PAST", 422);
        var index = Array.FindIndex(plan.Segments, segment => segment.ValidFrom <= start
            && (segment.ValidTo is null || start < segment.ValidTo));
        if (index < 0) throw Error("RESOURCE_EFFECT_SEGMENT_UNKNOWN", 412);
        var prior = plan.Segments[index];
        var nextState = candidate.Action switch
        {
            "ACTIVATE" when prior.Lifecycle == "DRAFT" => "ACTIVE",
            "REACTIVATE" when prior.Lifecycle == "INACTIVE" && plan.Segments.Take(index).Any(segment => segment.Lifecycle == "ACTIVE") => "ACTIVE",
            "DEACTIVATE" when prior.Lifecycle == "ACTIVE" => "INACTIVE",
            _ => throw Error("RESOURCE_EFFECT_TRANSITION_INVALID", 422)
        };
        if (!scope.Covers(start, prior.ValidTo)) throw Error("OWNER_PROTOCOL_NOT_READY", 412);
        var reference = subject.Resource.Reference;
        if (await store.HasObligations(reference.Kind, reference.Id, start, prior.ValidTo, ct))
            throw Error("RESOURCE_CLAIM_HELD", 409);

        var centerWitness = Array.Empty<ResourceScopeSubjectV1>();
        if (nextState == "ACTIVE" && reference.Kind == "MACHINE")
            centerWitness = await RequireAssignmentCoverage(access, store, subject, start, prior.ValidTo, ct);
        var segments = new List<ResourceEffectSegmentV1>(plan.Segments.Length + 1);
        segments.AddRange(plan.Segments.Take(index));
        if (start > prior.ValidFrom) segments.Add(prior with { ValidTo = start });
        segments.Add(new(start, prior.ValidTo, nextState));
        segments.AddRange(plan.Segments.Skip(index + 1));
        if (segments.Count > 500) throw Error("RESOURCE_EFFECT_SEGMENT_LIMIT", 422);
        var next = plan with { Version = checked(Revision(plan.Version) + 1).ToString(CultureInfo.InvariantCulture), Segments = segments.ToArray() };
        return (next, ResourceGateStoreV1.Digest(new { condition = state.Condition, scope, centerWitness }), now);
    }
}
