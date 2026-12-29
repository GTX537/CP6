using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    private IqcDispositionStoreV1 Dispositions => new(db, scope.EnvironmentId);

    private sealed record CurrentDisposition(IqcFrozenTaskV1 Task, IqcObservationStateV1 Observations,
        IqcObservationSnapshotV1 Snapshot, IqcPurchaseSourceV1.Held? Held, QualityPolicyOwnerV1.EnlistedPurchaseAdmission Admission,
        QualityFamilyHeadV1 Head, IqcDispositionHistoryV1 History, IqcEffectUseV1[] Uses, IqcProfessionalCutV1 Cut);

    private async Task<IqcDispositionHistoryV1> ReadDispositionHistory(OperationsAccessV1 reader, IqcFrozenTaskV1 task,
        CancellationToken ct, long max = long.MaxValue)
    {
        var history = await Dispositions.Read(task.Id, ct, max);
        if (history.Latest != null && (professional == null ||
            !await professional.CanReadAsync(db, reader.ActorId, task.Environment, history.Authorities.ToArray(), ct)))
            throw Hidden();
        return history;
    }

    private static string DispositionTag(IqcFrozenTaskV1 task, IqcObservationStateV1 state, IqcDispositionHistoryV1 history) =>
        $"\"IQCD1:{task.Id:D}:{state.Revision}:{history.Revision}:{IqcEvidenceV1.Digest(new { snapshot = state.Snapshot().Digest, history.Latest })}\"";

    public Task<IqcDispositionViewV1> DispositionAsync(Guid id, CancellationToken ct) => ReadHistory(async (reader, gate, t) =>
    {
        var task = await DisclosedTask(reader, gate, id, t);
        var state = await Store.Read(task, t);
        _ = await View(reader, task, state, t);
        var history = await ReadDispositionHistory(reader, task, t);
        var last = history.LastDecision;
        async Task<IqcLegV1> Leg(string name, Guid? key)
        {
            if (key == null) return new("NOT_SENT", null, null);
            var row = await Dispositions.Delivery(id, key.Value, t);
            if (row == null || row.Leg != name || row.DecisionId != last?.Reference.Id)
                throw Invalid("IQC_ORIGINAL_UNPROVEN", 503);
            return new("PENDING", key, null);
        }
        return new IqcDispositionViewV1(id, state.Revision, history.Revision, DispositionTag(task, state, history),
            history.State, history.Packet, history.Current?.Decision?.Reference, last, await Leg("GR", last?.GrKey),
            await Leg("STOCK", last?.StockKey), null, (await Dispositions.Uses(id, t)).Length, await Dispositions.Impacts(id, t),
            task.Context.CanonicalRanges, history.Latest?.CorrectedScope, history.Latest?.Review?.Reason, history.ResultSetHead);
    }, ct);

    public Task<IqcDeliveryV1> DeliveryAsync(Guid id, Guid key, CancellationToken ct) => ReadHistory(async (reader, gate, t) =>
    {
        var task = await DisclosedTask(reader, gate, id, t);
        _ = await View(reader, task, await Store.Read(task, t), t);
        var history = await ReadDispositionHistory(reader, task, t);
        var row = await Dispositions.Delivery(id, key, t) ?? throw Hidden();
        if (history.Find(row.DecisionId)?.Decision is not { } decision ||
            (row.Leg == "GR" ? decision.GrKey : decision.StockKey) != key) throw Hidden();
        return row;
    }, ct);

    public Task<IqcScopeProofV1> ScopeProofAsync(Guid id, Guid decision, CancellationToken ct) =>
        ReadHistory(async (reader, gate, t) =>
        {
            var task = await DisclosedTask(reader, gate, id, t);
            _ = await View(reader, task, await Store.Read(task, t), t);
            var history = await ReadDispositionHistory(reader, task, t);
            var existing = history.Find(decision)?.Decision ?? throw Hidden();
            if (existing.ScopeProof.DecisionRef != IqcQualityNoticeV1.Wire(existing.Reference) ||
                existing.ScopeProof.InspectionSourceRef.Id != task.Part.ToString("D")) throw Hidden();
            return existing.ScopeProof;
        }, ct);

    private static IqcDispositionReceiptV1 Detail(IqcDispositionEventV1 item)
    {
        var packet = item.Packet ?? throw Hidden();
        return new(item.Revision, packet.Id, packet.Digest, item.Decision?.Reference.Id,
            item.Decision?.Sequence, item.Decision?.GrKey, item.Decision?.StockKey);
    }

    private async Task<CurrentDisposition> HoldDisposition(OperationsAccessV1 reader, OperationsOwnerV1.Authority gate,
        ScopeAuthorizationLeaseV1 lease, Guid id, string action, string? tag, long? expected,
        object command, CancellationToken ct, StockKernel.StockPostingSourceCutV1? participant = null)
    {
        RequireTaskScope(gate);
        var task = TaskFrom(await Store.TaskAsync(id, ct) ?? throw Hidden());
        var observed = await Store.Read(task, ct);
        RequireTaskScope(gate, task, observed.Assignee);
        var held = task.Cycle != null ? null : await IqcPurchaseSourceV1.HoldAsync(db, reader, scope, lease, purchase, inbound,
            task.Receipt, task.Part, ct, participant);
        if (held != null) await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        _ = await View(reader, task, observed, ct);
        var history = await ReadDispositionHistory(reader, task, ct);
        var snapshot = observed.Snapshot();
        if (command is IqcPacketReviewInputV1 checking && !history.HasPacket(checking.PacketId) ||
            command is IqcDecideInputV1 executing && !history.HasPacket(executing.PacketId)) throw Hidden();
        var packet = action == "FINAL_CURRENT" ? history.Application?.Packet : history.Packet;
        if (expected != null && (history.Revision != expected || tag != DispositionTag(task, observed, history)))
            throw Invalid("IQC_DISPOSITION_CHANGED", 412);
        RequireSubmitted(observed, snapshot);
        var review = action == "FINAL_CURRENT" ? history.Application?.Review : history.Latest?.Review;
        var request = DispositionRequest(task, snapshot, action, packet, review, command);
        IqcObservationProgramV1? program = null;
        IqcProfessionalCutV1? permission = null;
        var admission = held == null ? await HoldCycle(reader, gate, lease, task, action, action == "DECIDE",
                async t => { permission = await HoldAction(reader, request, t); }, ct, participant)
            : await Enlist(reader, held, false, async (policy, t) =>
        {
            if (policy.Mode != "REQUIRED") return;
            program = await HoldProgram(reader, held, policy, t);
            permission = await HoldAction(reader, request, t);
        }, ct, familyWriter: action == "DECIDE");
        await Store.HoldTask(task.Part, ct);
        if (held != null) RequireCurrent(task, held, admission, program);
        var actual = await Store.Read(task, ct);
        var current = await ReadDispositionHistory(reader, task, ct);
        RequireTaskScope(gate, task, actual.Assignee);
        if (actual.Revision != observed.Revision || current.Revision != history.Revision ||
            actual.Snapshot().Digest != snapshot.Digest) throw Invalid("IQC_DISPOSITION_CHANGED", 412);
        var cut = Required(permission);
        if (!cut.EvaluationUsable && task.Cycle != null && action == "DECIDE")
            throw Invalid("IQC_PROFESSIONAL_AUTHORITY_REVOKED", 403);
        if (!cut.EvaluationUsable) throw Invalid("IQC_CONTENT_APPROVAL_REQUIRED", 409);
        var head = admission.Family.Heads.SingleOrDefault(h => h.FamilyId == task.Context.FamilyId)
            ?? throw Invalid("FAMILY_CURRENT_UNAVAILABLE");
        return new(task, actual, snapshot, held, admission, head, current, await Dispositions.Uses(id, ct), cut);
    }

    private static void RequireSubmitted(IqcObservationStateV1 observed, IqcObservationSnapshotV1 snapshot)
    {
        if (observed.ExecutionState != "AWAITING_REVIEW" || observed.Submission?.Digest != snapshot.Digest ||
            IqcEvidenceV1.Digest(observed.Submission) != IqcEvidenceV1.Digest(snapshot))
            throw Invalid("IQC_OBSERVATION_SET_CHANGED", 409);
        IqcPartitionV1.RequireComplete(snapshot);
    }

    private static IqcProfessionalRequestV1 DispositionRequest(IqcFrozenTaskV1 task, IqcObservationSnapshotV1 snapshot,
        string action, IqcPacketV1? packet, IqcReviewV1? review, object command)
    {
        var references = VerifiedEvidence(snapshot).Concat(task.Context.PopulationEvidence)
            .Concat(snapshot.Rulings.Select(r => r.Approval)).Concat(snapshot.Episodes.Select(e => e.Approval))
            .Append(task.Program.Reference).Distinct().ToArray();
        return Request(task, action, null, null, references, review?.Authority,
            new { task.ScopeTag, snapshot.Digest, packet, command, review }, packet?.Author);
    }

    private static string PacketDigest(IqcPacketV1 packet) => IqcEvidenceV1.Digest(packet with { Digest = "" });

    private static IqcPacketV1 RequirePacket(CurrentDisposition current, Guid id, string digest, string state)
    {
        var packet = current.History.Packet;
        if (packet == null || packet.Id != id) throw Hidden();
        if (current.History.State != state || packet.Digest != digest || PacketDigest(packet) != digest ||
            packet.TaskId != current.Task.Id || packet.TaskRevision != current.Observations.Revision ||
            current.Task.Cycle != null && packet.ResultSetHead != current.History.ResultSetHead ||
            packet.SnapshotRef != current.Snapshot.Digest || packet.ScopeTag != current.Task.ScopeTag ||
            packet.BasisDigest != IqcEvidenceV1.Digest(current.Task) ||
            packet.DirectoryRevision != current.Admission.Family.Revision ||
            packet.DirectoryDigest != Digest(current.Admission.Family) || packet.FamilyHeadDigest != Digest(current.Head) ||
            packet.Kind == "TRANSFER" && (packet.Transfer == null ||
                !EqualsTransfer(packet.Transfer, IqcPartitionV1.TransferScope(current.Head, packet.DeclaredRanges))) ||
            packet.UseDigest != IqcEvidenceV1.Digest(current.Uses) ||
            packet.Previous != (current.History.LastDecision ?? current.Task.Cycle?.Previous)?.Reference)
            throw Invalid("CONTENT_APPROVAL_STALE", 409);
        return packet;
    }

    private static bool EqualsTransfer(IqcTransferScopeV1 frozen, IqcTransferScopeV1 current) =>
        frozen.FamilyId == current.FamilyId && frozen.OpenRanges.SequenceEqual(current.OpenRanges) &&
        frozen.RetainedRanges.SequenceEqual(current.RetainedRanges);
}
