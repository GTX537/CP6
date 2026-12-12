using System.Text.Json;
using CP6.Core.Services.Integration;
using static CP6.Core.Services.Mes.ResourceFactRulesV1;

namespace CP6.Core.Services.Mes;

internal sealed record ResourceFactDecisionV1(ResourceFactV1[] Facts, ResourceFactConflictV1[] Conflicts,
    Guid? FactId, Guid? ConflictId, string Outcome);

internal static class ResourceFactDeciderV1
{
    internal static ResourceFactDecisionV1 Register(ResourceFactTimelineV1 head, ResourceFactStoreV1.Intent intent,
        ResourceFactResourceV1 resource, ResourceFactObservationV1 observation, string next)
    {
        var ev = new ResourceFactEventV1(Guid.NewGuid(), "1", intent.EvidenceId, observation);
        var proposal = new ResourceFactV1(Guid.NewGuid(), head.MachineId, "1", next, ev, ev, null, false, "EFFECTIVE", resource.Site);
        return ApplyProposal(head, proposal, original: null, next, ReasonMissing(observation) ? "DOWNTIME_REASON_REQUIRED" : null);
    }

    internal static ResourceFactDecisionV1 End(ResourceFactTimelineV1 head, ResourceFactStoreV1.Intent intent,
        ResourceFactV1 fact, ResourceFactEndV1 input, string next)
    {
        RequirePredecessor(fact, input.Predecessor);
        if (fact.Effective is not { } current || fact.Withdrawn || fact.CandidateId is not null
            || current.Observation.Kind == "STATE_OBSERVATION" || current.Observation.End is not null)
            throw Changed();
        var proposed = (current.Observation with { End = input.End }).Normalize();
        var ev = new ResourceFactEventV1(Guid.NewGuid(), Increment(fact.Record.Revision), intent.EvidenceId,
            proposed, input.RecoveryOperatorRef);
        var result = fact with { Record = ev, Effective = ev, DecisionRevision = Increment(fact.DecisionRevision), TimelineVersion = next };
        return ApplyProposal(head, result, fact, next);
    }

    internal static ResourceFactDecisionV1 SourceSuccessor(ResourceFactTimelineV1 timeline, ResourceFactStoreV1.Intent intent,
        ResourceFactV1 fact, Guid previousEvidence, ResourceFactObservationV1 observation, string next)
    {
        var ev = new ResourceFactEventV1(Guid.NewGuid(), Increment(fact.Record.Revision), intent.EvidenceId, observation);
        var currentBase = fact.CandidateId is null && fact.Record.EvidenceId == previousEvidence
            && fact.Effective?.EventId == fact.Record.EventId && fact.Effective.EvidenceId == previousEvidence;
        if (currentBase)
            return ApplyProposal(timeline, fact with
            {
                Record = ev, Effective = ev, DecisionRevision = Increment(fact.DecisionRevision), TimelineVersion = next
            }, fact, next);

        if (fact.CandidateId is not null)
        {
            var open = timeline.Conflicts.SingleOrDefault(group => !group.Resolved && group.Members.Contains(fact.FactId))
                ?? throw Changed();
            var proposal = open with
            {
                Version = Increment(open.Version), TimelineVersion = next, Reason = "SOURCE_BASE_DIVERGED",
                SourceProposalEvidenceIds = [.. (open.SourceProposalEvidenceIds ?? []), intent.EvidenceId]
            };
            return new([], [proposal], fact.FactId, open.ConflictId, "PENDING");
        }

        return ApplyProposal(timeline, fact with
        {
            Record = ev, DecisionRevision = Increment(fact.DecisionRevision), TimelineVersion = next
        }, fact, next, "SOURCE_BASE_DIVERGED");
    }

    internal static ResourceFactDecisionV1 Revise(ResourceFactTimelineV1 head, ResourceFactStoreV1.Intent intent,
        ResourceFactV1 fact, ResourceFactCommandV1 input, string next)
    {
        RequirePredecessor(fact, input.Revision!.Predecessor);
        if (fact.Effective is not { } current || fact.Withdrawn || fact.CandidateId is not null)
            throw Changed();
        var revised = fact with { DecisionRevision = Increment(fact.DecisionRevision), TimelineVersion = next };
        if (input.Content is { } content)
        {
            var observation = current.Observation with
            {
                ReasonRef = Change(content.ReasonRef, current.Observation.ReasonRef),
                Description = Change(content.Description, current.Observation.Description),
                WorkOrderRef = Change(content.WorkOrderRef, current.Observation.WorkOrderRef),
                OperatorRef = Change(content.OperatorRef, current.Observation.OperatorRef)
            };
            var ev = new ResourceFactEventV1(Guid.NewGuid(), Increment(fact.Record.Revision), intent.EvidenceId,
                observation.Normalize(), Change(content.RecoveryOperatorRef, current.RecoveryOperatorRef));
            return ApplyProposal(head, revised with { Record = ev, Effective = ev }, fact, next);
        }
        if (input.Time is { } time)
            return ApplyProposal(head, CorrectTime(revised, time, intent.EvidenceId), fact, next);

        if (head.Conflicts.Any(conflict => !conflict.Resolved && conflict.Members.Contains(fact.FactId)))
            throw Changed();
        return new([revised with { Effective = null, Withdrawn = true, State = "NO_EFFECT" }], [], fact.FactId, null, "APPLIED");

        static T? Change<T>(JsonElement patch, T? previous) where T : class
        {
            if (patch.ValueKind == JsonValueKind.Undefined) return previous;
            try { return patch.Deserialize<T>(SerializerOptions); }
            catch (JsonException) { throw Invalid(); }
        }
    }

    internal static ResourceFactDecisionV1 Resolve(ResourceFactTimelineV1 head, ResourceFactStoreV1.Intent intent,
        ResourceFactConflictV1 conflict, ResourceFactResolutionV1 input, string next)
    {
        if (conflict.Resolved || conflict.Version != input.ExpectedConflictVersion
            || conflict.TimelineVersion != input.ExpectedTimelineVersion || conflict.MemberDigest != input.MemberDigest
            || !conflict.Members.SequenceEqual(input.Members.Select(member => member.FactId)))
            throw Changed();

        var facts = head.Facts.ToDictionary(fact => fact.FactId);
        var results = new List<ResourceFactV1>();
        foreach (var member in input.Members)
        {
            var original = facts[member.FactId];
            RequirePredecessor(original, member.Predecessor);
            if (original.CandidateId != member.ExpectedCandidateId)
                throw Changed();
            var revised = member.Action switch
            {
                "KEEP" when original.CandidateId is null => original,
                "REJECT_CANDIDATE" when original.CandidateId is not null => original with { CandidateId = null },
                "CONFIRM_CANDIDATE" when original.CandidateId is not null && !ReasonMissing(original.Record.Observation)
                    => original with { Effective = original.Record, CandidateId = null },
                "CORRECT_TIME" => CorrectTime(original, member.Changes!, intent.EvidenceId) with { CandidateId = null },
                _ => throw Changed()
            };
            if (revised.Effective is { } applied && ReasonMissing(applied.Observation)) throw Changed();
            revised = revised with
            {
                State = revised.Effective is null ? "NO_EFFECT" : "EFFECTIVE",
                TimelineVersion = next,
                DecisionRevision = Increment(original.DecisionRevision)
            };
            facts[member.FactId] = revised;
            results.Add(revised);
        }
        // 核对拟应用的整组和未参与的所有有效事实。任一重叠失败时保存原争议。
        foreach (var fact in results.Where(fact => fact.Effective is not null))
            if (facts.Values.Any(other => other.FactId != fact.FactId && other.Effective is not null
                && Overlaps(fact.Effective!.Observation, other.Effective.Observation)))
                throw Changed();

        var closed = conflict with { Resolved = true, Version = Increment(conflict.Version), TimelineVersion = next };
        return new(results.ToArray(), [closed], null, conflict.ConflictId, "APPLIED");
    }

    private static ResourceFactV1 CorrectTime(ResourceFactV1 fact, ResourceFactTimeChangeV1 time, Guid evidence)
    {
        var previous = fact.CandidateId is not null ? fact.Record : fact.Effective ?? throw Changed();
        var next = new ResourceFactEventV1(Guid.NewGuid(), Increment(fact.Record.Revision), evidence,
            (previous.Observation with { Start = time.Start, End = time.End }).Normalize(), previous.RecoveryOperatorRef);
        return fact with { Record = next, Effective = next };
    }

    private static ResourceFactDecisionV1 ApplyProposal(ResourceFactTimelineV1 timeline, ResourceFactV1 proposal,
        ResourceFactV1? original, string next, string? forcedConflict = null)
    {
        if (ReasonMissing(proposal.Record.Observation))
            forcedConflict ??= "DOWNTIME_REASON_REQUIRED";
        var others = timeline.Facts.Where(fact => fact.FactId != proposal.FactId && !fact.Withdrawn).ToArray();
        var intersecting = others.Where(fact =>
            fact.Effective is { } effective && Overlaps(proposal.Record.Observation, effective.Observation)
            || fact.CandidateId is not null && Overlaps(proposal.Record.Observation, fact.Record.Observation)).ToArray();
        var members = intersecting.Select(fact => fact.FactId).Append(proposal.FactId).ToHashSet();
        var open = timeline.Conflicts.Where(conflict => !conflict.Resolved).OrderBy(conflict => conflict.ConflictId).ToList();
        var joined = new List<ResourceFactConflictV1>();
        while (open.FirstOrDefault(conflict => conflict.Members.Any(members.Contains)) is { } connected)
        {
            joined.Add(connected);
            members.UnionWith(connected.Members);
            open.Remove(connected);
        }

        if (members.Count == 1 && forcedConflict is null)
            return new([proposal], [], proposal.FactId, null, "APPLIED");

        proposal = proposal with
        {
            CandidateId = Guid.NewGuid(),
            Effective = original?.Effective,
            State = "PENDING"
        };
        var byId = timeline.Facts.ToDictionary(fact => fact.FactId);
        byId[proposal.FactId] = proposal;
        var memberIds = members.Order().ToArray();
        var prior = joined.FirstOrDefault();
        var replacement = new ResourceFactConflictV1(prior?.ConflictId ?? Guid.NewGuid(), timeline.MachineId,
            prior is null ? "1" : Increment(prior.Version), next, MemberDigest(memberIds.Select(id => byId[id])), memberIds, false,
            forcedConflict ?? prior?.Reason ?? "OBSERVATION_CONFLICT",
            joined.SelectMany(conflict => conflict.SourceProposalEvidenceIds ?? []).Distinct().ToArray());
        var updates = joined.Skip(1).Select(conflict => conflict with
            { Resolved = true, Version = Increment(conflict.Version), TimelineVersion = next }).Append(replacement).ToArray();
        return new([proposal], updates, proposal.FactId, replacement.ConflictId, "PENDING");
    }

    private static string MemberDigest(IEnumerable<ResourceFactV1> members)
        => MainOwnerOperationJournalV1.Digest(ResourceFactStoreV1.Encode(members.Select(fact => new
        {
            fact.FactId, fact.Record.EventId, fact.Record.Revision,
            EffectiveEventId = fact.Effective?.EventId, fact.DecisionRevision, fact.CandidateId
        }).ToArray()));

    private static void RequirePredecessor(ResourceFactV1 fact, ResourceFactPredecessorV1 expected)
    {
        if (expected.ExpectedRecordEventId != fact.Record.EventId || expected.ExpectedRecordRevision != fact.Record.Revision
            || expected.ExpectedEffectiveEventId != fact.Effective?.EventId || expected.ExpectedDecisionRevision != fact.DecisionRevision
            || expected.ExpectedTimelineVersion != fact.TimelineVersion)
            throw Changed();
    }

    private static string Increment(string value) => Version(checked(Revision(value) + 1));

    private static bool ReasonMissing(ResourceFactObservationV1 value) => value.Kind == "ACTUAL_DOWN" && value.ReasonRef is null;
}
