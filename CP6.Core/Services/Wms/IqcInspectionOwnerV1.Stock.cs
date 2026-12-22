using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Core.Services.Sys;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    internal Guid StockEnvironment => scope.EnvironmentId;

    internal async Task RequireSupersededStockAsync(OperationsAccessV1 caller, ScopeAuthorizationLeaseV1 lease,
        StockIqcNoticeV1 notice, StockPostingSourceCutV1 address, CancellationToken ct)
    {
        await scope.ValidateAsync(lease, ct);
        caller.AtCommit(token => scope.ValidateAsync(lease, token));
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (gate.Actor.UserId != caller.ActorId) throw Hidden();
        var reader = await caller.SourceAsync(Resource, ct);
        var current = await HoldDisposition(reader, gate, lease, notice.Task.Id, "FINAL_CURRENT", null, null,
            new { superseded = notice.Decision.Reference }, ct, address);
        if (current.History.Application is not { Decision: { } head, Packet: { } packet, Review: { } review } ||
            head.Stream != notice.Decision.Stream || head.Epoch != notice.Decision.Epoch ||
            head.Sequence <= notice.Decision.Sequence || current.Snapshot.Digest != packet.SnapshotRef ||
            current.Cut.ContentAuthor != packet.Author || current.Cut.ContentApprover != review.Actor ||
            current.Cut.Authority != review.Authority || current.Task.StockRoot != notice.Task.StockRoot ||
            (current.History.Application.State == "WITHDRAWN" ? current.Head.Disposition != null : current.Head.Disposition != head.Reference))
            throw Invalid("IQC_CURRENT_BLOCKED", 409);
        var cursor = head;
        while (cursor.Sequence > notice.Decision.Sequence)
        {
            if (cursor.Previous is not { } previous ||
                current.History.Find(previous.Id)?.Decision is not { } prior || prior.Reference != previous ||
                prior.Sequence != cursor.Sequence - 1 || prior.Stream != head.Stream || prior.Epoch != head.Epoch)
                throw Invalid("IQC_CURRENT_BLOCKED", 409);
            cursor = prior;
        }
        if (cursor.Reference != notice.Decision.Reference) throw Invalid("IQC_CURRENT_BLOCKED", 409);
        reader.AtCommit(async token =>
        {
            if ((await Dispositions.Read(notice.Task.Id, token)).Application?.Decision?.Reference != head.Reference)
                throw Invalid("IQC_CURRENT_BLOCKED", 409);
        });
    }

    internal async Task<(IqcFrozenTaskV1 Task, IqcDispositionHistoryV1 History)> StockHistoryAsync(
        CP6Context transaction, OperationsAccessV1 caller, Guid taskId, CancellationToken ct)
    {
        if (!ReferenceEquals(transaction, db) || !caller.OwnsContext(db) || !scope.Owns(db)) throw Hidden();
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (caller.ActorId != gate.Actor.UserId) throw Hidden();
        var reader = await caller.SourceAsync(Resource, ct);
        var task = await DisclosedTask(reader, gate, taskId, ct);
        var observations = await Store.Read(task, ct);
        _ = await View(reader, task, observations, ct);
        var history = await ReadDispositionHistory(reader, task, ct);
        return (task, history);
    }

    // 未证不能作为完整限制出数。已明确拒绝的专业批准仍按整叶不可用处理。
    internal async Task<bool?> StockDecisionCurrentAsync(OperationsAccessV1 reader, IqcFrozenTaskV1 task,
        IqcDispositionEventV1 entry, CancellationToken ct)
    {
        if (entry is not { State: "DECIDED", Packet: { } packet, Review: { } review, Decision: { } decision })
            return null;
        var receipt = await purchase.ReadReceiptHistoryWithinOwnerAsync(reader, task.Receipt, ct);
        var amount = receipt.Amounts.SingleOrDefault(a => a.PartId == task.Part);
        if (receipt.ScopeTag != task.ScopeTag || receipt.StockOperation != task.StockOperation ||
            amount?.PhysicalRoot != task.StockRoot || amount.OriginalPhysicalQuantity == null ||
            InboundReceiptContractV1.Quantity(amount.OriginalPhysicalQuantity) != InboundReceiptContractV1.Quantity(task.Quantity))
            return null;
        var observed = await Store.Read(task, ct);
        var snapshot = observed.Snapshot();
        if (observed.ExecutionState != "AWAITING_REVIEW" || observed.Submission?.Digest != snapshot.Digest ||
            IqcEvidenceV1.Digest(observed.Submission) != IqcEvidenceV1.Digest(snapshot) ||
            packet.SnapshotRef != snapshot.Digest || packet.BasisDigest != IqcEvidenceV1.Digest(task)) return null;
        try
        {
            if (!await quality.CurrentIqcStockBasisAsync(reader, purchase, task, decision, ct)) return null;
            var program = await HoldProgram(reader, task.Context.Binding, task.Policy, ct);
            if (QualityPolicyRules.Digest(program) != QualityPolicyRules.Digest(task.Program)) return null;
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 412 or 422)
        {
            return null;
        }
        var evidence = VerifiedEvidence(snapshot).Concat(task.Context.PopulationEvidence)
            .Concat(snapshot.Rulings.Select(r => r.Approval)).Concat(snapshot.Episodes.Select(e => e.Approval))
            .Append(task.Program.Reference).Distinct().ToArray();
        var request = Request(task, "FINAL_CURRENT", null, null, evidence, review.Authority,
            new { task.ScopeTag, snapshot.Digest, packet, decision.Reference, review }, packet.Author);
        var permission = await HoldAction(reader, request, ct);
        return permission.EvaluationUsable && permission.Authority == review.Authority &&
            permission.ContentAuthor == packet.Author && permission.ContentApprover == review.Actor;
    }

    internal async Task AcceptStockNoticeAsync(OperationsAccessV1 reader, StockIqcNoticeV1 notice, CancellationToken ct)
    {
        var receipt = await inbound.ReceivePurchaseQualityNoticeWithinOwnerAsync(reader, notice.Task.Receipt,
            notice.Task.Part, IqcQualityNoticeV1.Wire(notice.Decision.Reference), this, ct);
        if (receipt.Status != "RECEIVED" || receipt.Part != notice.Task.Part || receipt.Receipt != notice.Task.Receipt ||
            receipt.Decision != IqcQualityNoticeV1.Wire(notice.Decision.Reference))
            throw Invalid("IQC_APPLICATION_MISMATCH", 409);
    }
}
