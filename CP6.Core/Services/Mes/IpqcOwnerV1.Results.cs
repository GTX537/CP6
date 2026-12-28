using System.Globalization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

public sealed partial class IpqcOwnerV1
{
    private static bool Local(EngineeringSourceRefV1? value) =>
        Exact(value, IpqcParticipantV1.TaskOwner) && value!.Version == "1";

    public Task<IpqcObservationResultV1> ProposeAsync(Guid root, Guid task, IpqcProposeV1 command, CancellationToken ct = default)
    {
        if (command?.Targets is not { Length: > 0 } || !Text(command.Reason) ||
            command.Targets.Any(x => x == null || !Hex(x.SlotId) || !Exact(x.Failure, IpqcParticipantV1.TaskOwner) ||
                !Version(x.Failure.Version) || !Exact(x.Basis, "MES_SITE")) ||
            command.Targets.DistinctBy(x => x.SlotId).Count() != command.Targets.Length)
            throw Error("IPQC_COMMAND_INVALID", 400);
        command = OperationsOwnerV1.Freeze(command);
        return Write(root, task, new(command.OperationId, command.ExpectedRevision, command.TaskDigest, "I12",
            Bytes(new { root, task, command }), [], [], Proposal: command), ct);
    }

    public Task<IpqcObservationResultV1> ActivateAsync(Guid root, Guid task, IpqcActivateV1 command, CancellationToken ct = default)
    {
        if (command == null || !Local(command.Packet) || command.DecisionId == Guid.Empty)
            throw Error("IPQC_COMMAND_INVALID", 400);
        return Write(root, task, new(command.OperationId, command.ExpectedRevision, command.TaskDigest, "I13",
            Bytes(new { root, task, command }), [], [], Activation: command), ct);
    }

    public Task<IpqcObservationResultV1> RuleAsync(Guid root, Guid task, Guid episode, IpqcRuleV1 command,
        CancellationToken ct = default)
    {
        if (command == null || !Local(command.Episode) || command.Episode.Id != episode || !Text(command.Reason) ||
            command.SlotIds is not { Length: > 0 } || command.SlotIds.Any(s => !Hex(s)) ||
            command.SlotIds.Distinct().Count() != command.SlotIds.Length) throw Error("IPQC_COMMAND_INVALID", 400);
        command = OperationsOwnerV1.Freeze(command);
        return Write(root, task, new(command.OperationId, command.ExpectedRevision, command.TaskDigest, "I14",
            Bytes(new { root, task, episode, command }), [], [], Ruling: command), ct);
    }

    public Task<IpqcObservationResultV1> FreezeAsync(Guid root, Guid task, IpqcFreezeV1 command,
        CancellationToken ct = default)
    {
        if (command == null) throw Error("IPQC_COMMAND_INVALID", 400);
        if (command.Slots == null || command.Failures == null || command.Corrections == null ||
            command.Episodes == null || command.Rulings == null) throw Incomplete();
        command = OperationsOwnerV1.Freeze(command);
        return Write(root, task, new(command.OperationId, command.ExpectedRevision, command.TaskDigest, "I15",
            Bytes(new { root, task, command }), [], [], Freeze: command), ct);
    }

    private static IpqcTaskV1 WithRetests(IpqcTaskV1 task, IEnumerable<IpqcObservationResultV1> history) =>
        task with { Slots = [.. task.Slots, .. history.SelectMany(x => x.Episode?.Slots ?? [])] };

    private static EngineeringSourceRefV1 LocalRef(Guid id, object body) =>
        new(IpqcParticipantV1.TaskOwner, id, "1", Digest(body));

    private async Task<IpqcObservationResultV1> ResultChange(OperationsAccessV1 access, IpqcTaskV1 task,
        Change change, IpqcObservationResultV1[] history, Dictionary<string, IpqcObservationV1> heads,
        IpqcObservationV1[] chain, IpqcObservationResultV1 result, CancellationToken ct)
    {
        var actor = access.ActorId;
        var episodes = history.Select(x => x.Episode).OfType<IpqcEpisodeV1>().ToArray();
        var rulings = history.Select(x => x.Ruling).OfType<IpqcRulingV1>().ToArray();
        if (change.Proposal is { } proposal)
        {
            var targets = proposal.Targets.OrderBy(x => x.SlotId, StringComparer.Ordinal).ToArray();
            var round = (episodes.Length + 2L).ToString(CultureInfo.InvariantCulture);
            var slots = new List<IpqcSlotV1>();
            foreach (var target in targets)
            {
                if (!heads.TryGetValue(target.SlotId, out var head) || head.Reference != target.Failure ||
                    head.Outcome != "FAIL" || head.Reading.Raw != target.Basis)
                    throw Error("IPQC_RETEST_TARGET_INVALID", 422);
                var original = task.Slots.Single(x => x.Id == target.SlotId);
                if (slots.Any(x => x.RequirementId == original.RequirementId && x.MemberId == original.MemberId &&
                    x.PointId == original.PointId)) throw Error("IPQC_RETEST_TARGET_INVALID", 422);
                var id = QualityPolicyRules.Digest(new { task = task.Id, original.RequirementId, original.MemberId,
                    point = original.PointId, episode = round });
                slots.Add(original with { Id = id, Episode = round });
            }
            var failures = targets.Select(x => x.Failure.Id).ToHashSet();
            var inspectors = chain.Where(x => failures.Contains(x.Reference.Id)).Select(x => x.ActorId).Distinct().Order().ToArray();
            var permission = await access.ActionAsync(OperationsOwnerV1.Quality, Permission("I12"), ct);
            var packet = IpqcApprovalV1.Freeze(new(db.CurrentTenantId, fence.EnvironmentId, runtime.EvidenceMode,
                task.Source.Key.RootId, task.Id, task.Digest, change.Expected, task.Plan.Id, task.Plan.PolicyRef,
                change.Operation, actor, permission.ReadScopeVersion, proposal.Reason, targets, inspectors,
                slots.ToArray(), result.RecordedAt));
            return result with { Packet = packet };
        }

        if (change.Activation is { } activation)
        {
            if (history.LastOrDefault()?.Packet is not { } packet || packet.Reference != activation.Packet ||
                packet.Data.TaskRevision != change.Expected - 1 || packet.Data.TaskId != task.Id ||
                packet.Data.TaskDigest != task.Digest || packet.Data.PlanId != task.Plan.Id) throw Error("EXPECTED_MISMATCH");
            if (packet.Data.Proposer == actor || packet.Data.Inspectors.Contains(actor))
                throw Error("IPQC_APPROVAL_NOT_INDEPENDENT", 422);
            var approval = await HoldApproval(access, packet, activation.DecisionId, ct);
            var reference = LocalRef(change.Operation, new { approval, packet.Data.Slots });
            return result with { Episode = new(reference, packet, approval, packet.Data.Slots),
                State = result.State == "RETURNED" ? "RETURNED" : "MEASURING" };
        }

        if (change.Ruling is { } ruling)
        {
            var episode = episodes.SingleOrDefault(x => x.Reference == ruling.Episode);
            if (episode == null || episode.Approval.Approver != actor || ruling.Reason != episode.Packet.Data.Reason ||
                ruling.SlotIds.Any(id => !episode.Slots.Any(x => x.Id == id)) ||
                rulings.Any(x => x.Episode == ruling.Episode && x.SlotIds.Intersect(ruling.SlotIds).Any()))
                throw Error("IPQC_RULING_INVALID", 422);
            var approval = await HoldApproval(access, episode.Packet, episode.Approval.Decision.Id, ct);
            if (approval != episode.Approval) throw Error("IPQC_APPROVAL_INVALID", 422);
            return result with { Ruling = new(LocalRef(change.Operation, new { approval, ruling }),
                ruling.Episode, approval, ruling.Reason, ruling.SlotIds) };
        }

        return result with { State = "FROZEN", ResultSet = Complete(task, change.Freeze!, heads, chain,
            result.CurrentReviews, episodes, rulings) };
    }

    private async Task<IpqcApprovalEvidenceV1> HoldApproval(OperationsAccessV1 access, IpqcPacketV1 packet,
        Guid decision, CancellationToken ct)
    {
        var participant = new IpqcApprovalV1(db, fence, owner);
        var evidence = await participant.ExactApproval(packet, decision, access.ActorId, ct);
        access.IpqcFinalCheck = async last =>
        {
            if (await participant.ExactApproval(packet, decision, access.ActorId, last) != evidence)
                throw Error("IPQC_APPROVAL_INVALID", 422);
        };
        return evidence;
    }

    private static Erp.OrderPriceCorrectionException Incomplete() => Error("RESULTSET_INCOMPLETE_FAIL_OMITTED", 422);

    private static IpqcResultSetV1 Complete(IpqcTaskV1 task, IpqcFreezeV1 request,
        Dictionary<string, IpqcObservationV1> heads, IpqcObservationV1[] chain, IpqcReviewRecordV1[] reviews,
        IpqcEpisodeV1[] episodes, IpqcRulingV1[] rulings)
    {
        static bool Same<T>(T[] supplied, IEnumerable<T> required) =>
            supplied.Length == supplied.Distinct().Count() && supplied.ToHashSet().SetEquals(required);
        var failures = chain.Where(x => x.Outcome == "FAIL").ToArray();
        var corrections = chain.Where(x => x.Previous != null).ToArray();
        if (heads.Count != task.Slots.Length || reviews.Length != heads.Count ||
            !Same(request.Slots, heads.Select(x => new IpqcResultItemV1(x.Key, x.Value.Reference))) ||
            !Same(request.Failures, failures.Select(x => x.Reference)) ||
            !Same(request.Corrections, corrections.Select(x => x.Reference)) ||
            !Same(request.Episodes, episodes.Select(x => x.Reference)) ||
            !Same(request.Rulings, rulings.Select(x => x.Reference))) throw Incomplete();

        var verified = reviews.Where(r => r.Item.Action == "VERIFY").ToDictionary(r => r.Item.Observation);
        var slots = task.Slots.Select(slot =>
        {
            if (!heads.TryGetValue(slot.Id, out var current) || !verified.TryGetValue(current.Reference, out var review) ||
                chain.Any(o => o.Reference.Id == current.Reference.Id && o.ActorId == review.ActorId)) throw Incomplete();
            return new IpqcResultSlotV1(slot, current, review, current.Outcome);
        }).ToArray();
        // 逐要求汇总当前各位置，获准的新位置不能替换原失败位置。全部旧值随原件冻结。
        var requirements = task.Plan.Instructions.Select(rule =>
        {
            var subset = slots.Where(x => x.Slot.RequirementId == rule.RequirementId).ToArray();
            if (subset.Length == 0) throw Incomplete();
            return new IpqcRequirementOutcomeV1(rule.RequirementId, subset.Select(x => x.Slot.Id).ToArray(),
                subset.All(x => x.Outcome == "PASS") ? "PASS" : "FAIL");
        }).ToArray();
        var reference = LocalRef(request.OperationId, new { task.Id, task.Digest, request.ExpectedRevision,
            task.Plan.Population, slots, requirements, failures, corrections, chain, episodes, rulings });
        return new(reference, request.ExpectedRevision, task.Plan.Population, slots, requirements,
            failures, corrections, chain, episodes, rulings);
    }
}
