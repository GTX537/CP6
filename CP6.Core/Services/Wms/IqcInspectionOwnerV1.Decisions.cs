using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    public Task<IqcTaskReceiptV1> FreezeAsync(Guid key, Guid id, string? tag, IqcFreezeInputV1 input, CancellationToken ct) =>
        Execute(key, "FREEZE", input, id, tag, "edit", async (reader, gate, lease, bytes, t) =>
        {
            var current = await HoldDisposition(reader, gate, lease, id, "FREEZE", tag, input.ExpectedRevision, input, t);
            if (current.Snapshot.Digest != input.ObservationSnapshotRef) throw Invalid("IQC_OBSERVATION_SET_CHANGED", 409);
            if (current.History.State == "TRANSFERRED") throw Invalid("STALE_FAMILY_PROOF", 409);
            var partition = IqcPartitionV1.Resolve(input, current.History, current.Task, current.Snapshot);
            var packet = new IqcPacketV1(Guid.NewGuid(), id, reader.ActorId, current.Observations.Revision, input.Kind,
                input.Reason, current.Snapshot.Digest, current.Task.ScopeTag, IqcEvidenceV1.Digest(current.Task),
                current.Admission.Family.Revision, Digest(current.Admission.Family), Digest(current.Head),
                IqcEvidenceV1.Digest(current.Uses), (current.History.LastDecision ?? current.Task.Cycle?.Previous)?.Reference, partition,
                input.DeclaredRanges, input.Successor, current.Cut.Authority, "",
                input.Kind == "TRANSFER" ? IqcPartitionV1.TransferScope(current.Head, input.DeclaredRanges) : null,
                current.Task.Cycle == null ? null : current.History.ResultSetHead);
            packet = packet with { Digest = PacketDigest(packet) };
            return await CommitDisposition(current, reader, key, "FREEZE", bytes, "FROZEN", packet, null, null, t);
        }, ct);

    public Task<IqcTaskReceiptV1> ReviewPacketAsync(Guid key, Guid id, string? tag, IqcPacketReviewInputV1 input,
        CancellationToken ct) => Execute(key, "REVIEW_PACKET", input, id, tag, "judge", async (reader, gate, lease, bytes, t) =>
    {
        var current = await HoldDisposition(reader, gate, lease, id, "REVIEW_PACKET", tag, input.ExpectedRevision, input, t);
        var packet = RequirePacket(current, input.PacketId, input.PacketDigest, "FROZEN");
        if (input.Outcome is not ("APPROVED" or "RETURNED" or "REJECTED") ||
            string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000) throw Invalid("IQC_REVIEW_INVALID", 400);
        if (packet.Author == reader.ActorId || current.Snapshot.SlotEntries.All(s => s.Sample?.Collector == reader.ActorId) ||
            current.Snapshot.SlotEntries.All(s => s.Head?.Author == reader.ActorId))
            throw Invalid("SEGREGATION_VIOLATION");
        if (current.Cut.ContentAuthor != packet.Author || current.Cut.ContentApprover != reader.ActorId)
            throw Invalid("IQC_CONTENT_APPROVAL_REQUIRED", 409);
        var review = new IqcReviewV1(reader.ActorId, input.Outcome, input.Reason, current.Cut.Authority, current.Cut.InputDigest);
        return await CommitDisposition(current, reader, key, "REVIEW_PACKET", bytes, input.Outcome, packet, review, null, t);
    }, ct);

    public Task<IqcTaskReceiptV1> DecideAsync(Guid key, Guid id, string? tag, IqcDecideInputV1 input, CancellationToken ct) =>
        Execute(key, "DECIDE", input, id, tag, "judge", async (reader, gate, lease, bytes, t) =>
        {
            var current = await HoldDisposition(reader, gate, lease, id, "DECIDE", tag, input.ExpectedRevision, input, t);
            var packet = RequirePacket(current, input.PacketId, input.PacketDigest, "APPROVED");
            if (input.Kind != packet.Kind || current.History.Latest?.Review is not { Outcome: "APPROVED" } review ||
                review.Actor == packet.Author || current.Cut.ContentApprover != review.Actor ||
                current.Cut.ContentAuthor != packet.Author || current.Cut.Authority != review.Authority)
                throw Invalid("IQC_CONTENT_APPROVAL_REQUIRED", 409);
            var notice = packet.Kind == "TRANSFER" ? null : IqcQualityNoticeV1.Create(db.CurrentTenantId,
                current.Task, current.Held, packet, review, current.Head,
                current.History.LastDecision ?? current.Task.Cycle?.Previous, DateTimeOffset.UtcNow);
            var state = packet.Kind switch { "WITHDRAW" => "WITHDRAWN", "TRANSFER" => "TRANSFERRED", _ => "DECIDED" };
            return await CommitDisposition(current, reader, key, "DECIDE", bytes, state, packet, review, notice, t);
        }, ct);

    private async Task<IqcTaskReceiptV1> CommitDisposition(CurrentDisposition current, OperationsAccessV1 reader,
        Guid key, string action, byte[] bytes, string status, IqcPacketV1 packet, IqcReviewV1? review,
        IqcQualityNoticeV1.Pair? notice, CancellationToken ct)
    {
        var task = current.Task;
        var revision = checked(current.History.Revision + 1);
        var eventId = Guid.NewGuid();
        long? directory = null;
        if (action == "DECIDE")
        {
            directory = await quality.ApplyIqcFamilyAsync(reader, current.Admission, task, eventId, review!.Authority,
                notice?.Decision, packet.Kind == "TRANSFER" ? packet : null, ct, withdrawal: packet.Kind == "WITHDRAW");
        }
        var item = new IqcDispositionEventV1(eventId, reader.ActorId, task.Id, revision, status,
            packet, review, notice?.Decision, null, directory);
        await Dispositions.Append(item, ct);
        if (notice != null)
        {
            var decision = notice.Decision;
            await Dispositions.Enqueue(task.Id, decision.Reference.Id, "GR", decision.GrKey, notice.Gr, ct);
            await Dispositions.Enqueue(task.Id, decision.Reference.Id, "STOCK", decision.StockKey, notice.Stock, ct);
            if (task.Cycle != null || current.Held?.FirstInspectionRevision != null)
                reader.AtCommit(async t =>
                {
                    if (!await Dispositions.WrittenPair(item, notice, t)) throw Invalid("IQC_ORIGINAL_UNPROVEN", 503);
                });
            if (current.History.Current?.Decision is { } prior)
                await Dispositions.Wake(new(Guid.NewGuid(), task.Id, revision, prior.Reference, packet.Kind,
                    current.Snapshot.Digest, directory!.Value, current.Uses), ct);
        }
        return await Save(key, action, reader, bytes, task, current.Observations, status == "WITHDRAWN" ? "DECIDED" : status,
            ct, Detail(item));
    }

    private async Task ReopenAfterChange(OperationsAccessV1 reader, QualityPolicyOwnerV1.EnlistedPurchaseAdmission admission,
        IqcFrozenTaskV1 task, IqcObservationStateV1 state, string cause, Guid key, CancellationToken ct)
    {
        var history = await ReadDispositionHistory(reader, task, ct);
        var previous = history.Current?.Decision;
        if (previous != null && cause == "CANCEL") throw Invalid("IQC_WITHDRAWAL_REQUIRED", 409);
        if (previous == null && history.State is not ("FROZEN" or "APPROVED")) return;
        var revision = checked(history.Revision + 1);
        long? directory = null;
        if (previous != null)
            directory = await quality.ApplyIqcFamilyAsync(reader, admission, task, key, task.Program.Reference, null, null, ct);
        await Dispositions.Append(new(Guid.NewGuid(), reader.ActorId, task.Id, revision, "REOPEN",
            null, null, null, cause, directory), ct);
        if (previous != null)
            await Dispositions.Wake(new(Guid.NewGuid(), task.Id, revision, previous.Reference, cause, state.Snapshot().Digest,
                directory!.Value, await Dispositions.Uses(task.Id, ct)), ct);
    }
}
