using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms;

internal sealed record GrInspectionOriginalV1(IqcFrozenTaskV1 Task, IqcDecisionV1 Decision,
    IqcDeliveryV1 Delivery, string State)
{
    internal string Slot => Hash(new { IqcQualityNoticeV1.Owner, Decision.ScopeProof.DecisionFamilyRef,
        Decision.ScopeProof.InspectionSourceRef, Decision.Stream, Decision.Epoch, Decision.Sequence });
    internal GrAcceptanceSourceV1 Source => new(Task.Part, Task.Id, Delivery.Key, Task.Source, Decision.ScopeProof,
        Decision.Stream, Decision.Epoch, Decision.Sequence, Decision.SemanticDigest, Delivery.Digest);
}

public sealed partial class IqcInspectionOwnerV1
{
    // 同一业务流的前驱可能属于另一检验周期，不能将当前任务编号强加给历史原件。
    internal Task<IqcDeliveryV1> PriorCommercialDelivery(Guid receipt, Guid part, Guid message, CancellationToken ct) =>
        ReadHistory(async (reader, _, t) =>
        {
            var task = await db.Database.SqlQuery<Guid?>($"""
                SELECT task_id AS "Value" FROM cp6_wms_iqc_v1.deliveries
                WHERE tenant_id={db.CurrentTenantId} AND environment_id={scope.EnvironmentId}
                  AND leg='GR' AND message_id={message}
                  AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                """).SingleOrDefaultAsync(t) ?? throw Hidden();
            var original = await CommercialOriginal(reader, task, message, t);
            if (original.Task.Receipt != receipt || original.Task.Part != part) throw Hidden();
            return original.Delivery;
        }, ct);

    internal async Task<GrInspectionOriginalV1> CommercialDecision(OperationsAccessV1 reader, Guid decision, CancellationToken ct)
    {
        var id = await Dispositions.DecisionTask(decision, ct) ?? throw Hidden();
        var (task, history) = await StockHistoryAsync(db, reader, id, ct);
        var entry = history.Find(decision) ?? throw Hidden();
        var delivery = await Dispositions.Delivery(id, entry.Decision!.GrKey, ct) ?? throw Hidden();
        return CommercialOriginal(task, history, entry, delivery);
    }

    internal async Task<GrInspectionOriginalV1> CommercialOriginal(OperationsAccessV1 reader, Guid taskId,
        Guid originalId, CancellationToken ct)
    {
        var (task, history) = await StockHistoryAsync(db, reader, taskId, ct);
        var delivery = await Dispositions.Delivery(taskId, originalId, ct) ?? throw Hidden();
        var entry = history.Find(delivery.DecisionId) ?? throw Hidden();
        if (delivery.Leg != "GR") throw Hidden();
        return CommercialOriginal(task, history, entry, delivery);
    }

    // 检验侧认领当前决定。历史签发可供查证，不能凭发件先后或最后一次签发恢复效力。
    internal async Task<GrInspectionOriginalV1[]> CommercialHeads(OperationsAccessV1 reader, Guid receipt, CancellationToken ct)
    {
        var heads = new Dictionary<Guid, GrInspectionOriginalV1>();
        foreach (var id in await ReceiptTasks(receipt, ct))
        {
            var (task, history) = await StockHistoryAsync(db, reader, id, ct);
            if (task.Receipt != receipt || task.Environment != scope.EnvironmentId) throw Hidden();
            if (history.LastDecision is not { } decision) { heads.Remove(task.Part); continue; }
            var entry = history.Find(decision.Reference.Id) ?? throw Hidden();
            var delivery = await Dispositions.Delivery(task.Id, decision.GrKey, ct) ?? throw Hidden();
            var latest = CommercialOriginal(task, history, entry, delivery);
            if (heads.GetValueOrDefault(task.Part)?.State == "DECIDED") throw Invalid("IQC_CURRENT_BLOCKED", 409);
            heads[task.Part] = latest;
        }
        return heads.Values.ToArray();
    }

    private GrInspectionOriginalV1 CommercialOriginal(IqcFrozenTaskV1 task, IqcDispositionHistoryV1 history,
        IqcDispositionEventV1 entry, IqcDeliveryV1 delivery)
    {
        IqcQualityNoticeV1.RequireGrOriginal(db.CurrentTenantId, task, entry, delivery);
        var decision = entry.Decision!;
        var proof = decision.ScopeProof;
        if (proof.Ref.Owner != IqcQualityNoticeV1.Owner || proof.Ref.Id != proof.DecisionRef.Id ||
            proof.Ref.Version != proof.DecisionRef.Version || proof.Ref.Digest != IqcEvidenceV1.Digest(new
            {
                proof.DecisionRef, proof.InspectionSourceRef, proof.DecisionFamilyRef, proof.EffectiveScopeRef,
                proof.DomainRef, proof.Coverage, proof.ReplacementOfDecisionRef
            }) || proof.ReplacementOfDecisionRef != (decision.Previous == null ? null : IqcQualityNoticeV1.Wire(decision.Previous)) ||
            proof.InspectionSourceRef != new IqcGrRefV1(task.Context.Mapping.Domain.Owner, task.Part.ToString("D"),
                task.Context.Mapping.Domain.Version) || proof.DecisionFamilyRef.Owner != "MAIN_QUALITY" ||
            !Reference(proof.DecisionFamilyRef) || !Reference(proof.EffectiveScopeRef) || !Reference(proof.DomainRef))
            throw Invalid("IQC_APPLICATION_MISMATCH", 409);
        var state = history.Current?.Decision?.Reference == decision.Reference ? "DECIDED" :
            history.Application?.State == "WITHDRAWN" ? "WITHDRAWN" : "REASSESS";
        return new(task, decision, delivery, state);
    }

    private sealed record CommercialCheck(IqcFrozenTaskV1 Task, IqcDispositionEventV1 Entry, IqcObservationSnapshotV1 Snapshot,
        IqcPurchaseSourceV1.Held Held, long Revision, GoodsReceiptProviderV1.StockScope? Trace = null,
        CommercialReassessment? Reassessment = null);

    // 读取和应用是两个事务。写事务里按单据重核全部任务的当前可读范围，与 CommercialHeads 的披露全集一致。
    internal async Task RequireCommercialTasksAsync(OperationsAccessV1 reader,
        GoodsReceiptProviderV1.ReceiptAdmission admission, CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || !ReferenceEquals(admission.Provider, purchase) || admission.Actor != reader.ActorId)
            throw Hidden();
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (gate.Actor.UserId != reader.ActorId) throw Hidden();
        await Check(ct);
        reader.AtCommit(Check);

        async Task Check(CancellationToken t)
        {
            RequireTaskScope(gate);
            foreach (var id in await ReceiptTasks(admission.Receipt, t))
            {
                var task = TaskFrom(await Store.TaskAsync(id, t) ?? throw Hidden());
                await RequireReadable(reader, gate, task, await Store.Read(task, t), t);
            }
        }
    }

    private Task<Guid[]> ReceiptTasks(Guid receipt, CancellationToken ct) => db.Database.SqlQuery<Guid>($"""
        SELECT id AS "Value" FROM cp6_wms_iqc_v1.tasks
        WHERE tenant_id={db.CurrentTenantId} AND environment_id={scope.EnvironmentId} AND receipt_id={receipt}
          AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
        ORDER BY part_id,cycle
        """).ToArrayAsync(ct);

    private async Task RequireReadable(OperationsAccessV1 reader, OperationsOwnerV1.Authority gate, IqcFrozenTaskV1 task,
        IqcObservationStateV1 state, CancellationToken ct)
    {
        RequireTaskScope(gate, task, state.Assignee);
        _ = await View(reader, task, state, ct);
    }

    // 相同事实再次登记时不重做专业准入，但按同一锁序核对收货原件、任务和当前决定，提交前再核一次。
    internal async Task HoldCommercialReadAsync(CP6Context transaction, OperationsAccessV1 reader,
        GoodsReceiptProviderV1.ReceiptAdmission admission, GoodsReceiptViewV1 receipt, GrAcceptanceSourceV1[] sources,
        CancellationToken ct)
    {
        var (gate, batch) = await HoldCommercialOriginals(transaction, reader, admission, receipt, sources, ct);
        foreach (var b in batch) await Store.HoldTask(b.Task.Part, ct);
        foreach (var b in batch) await RecheckAtCommit(reader, gate, b, ct);
    }

    // 只读参加 GR 的原生事务。不领取库存写权、不生成质量 Use，也不签发专业决定。
    internal async Task<GrVerifiedDecisionV1[]> HoldCommercialAsync(CP6Context transaction, OperationsAccessV1 reader,
        GoodsReceiptProviderV1.ReceiptAdmission admission, GoodsReceiptViewV1 receipt, GrAcceptanceSourceV1[] sources,
        CancellationToken ct)
    {
        var (gate, batch) = await HoldCommercialOriginals(transaction, reader, admission, receipt, sources, ct);
        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        var programs = new IqcObservationProgramV1[batch.Count];
        var permissions = new IqcProfessionalCutV1[batch.Count];
        async Task Qualify(int index, QualityPolicyResolutionV1 policy, CancellationToken t)
        {
            var b = batch[index];
            if (policy.Mode != "REQUIRED") throw Invalid("IQC_CURRENT_BLOCKED", 409);
            programs[index] = await HoldProgram(reader, b.Held, policy, t);
            permissions[index] = await HoldAction(reader, DispositionRequest(b.Task, b.Snapshot, "FINAL_CURRENT",
                b.Entry.Packet, b.Entry.Review, b.Entry.Decision!.Reference), t);
        }

        var pending = new PendingReassessment?[batch.Count];
        QualityPolicyOwnerV1.EnlistedPurchaseAdmission[] policies;
        if (receipt.Commercial != "VOID_SUCCESSOR")
            policies = await quality.HoldCommercialDecisionsAsync(reader, batch.Select(b => b.Held).ToArray(), Qualify, ct);
        else
        {
            // 已持整单采购、库存地址及 IN。逐叶只准备依据，目录 36、政策 40、Part 41 分批取锁。
            var plans = new QualityPolicyOwnerV1.PendingPolicy[batch.Count];
            for (var i = 0; i < batch.Count; i++)
            {
                var b = batch[i];
                if (b.Reassessment is { } corrected)
                {
                    var cycle = b.Task.Cycle ?? throw Hidden();
                    var prior = await PlanReassessment(reader, gate, admission.Lease, cycle.Approval.TaskId,
                        "VERIFY", null, ct, null, false, corrected.History.DirectoryRevision ?? throw Hidden(), null, corrected);
                    if (prior.Part != b.Task.Part) throw Hidden();
                    pending[i] = prior;
                    plans[i] = prior.Policy;
                }
                else plans[i] = await quality.PlanUnchangedCommercial(reader, b.Held, ct);
            }
            for (var i = 0; i < plans.Length; i++) await Qualify(i, plans[i].Resolution, ct);
            policies = await quality.HoldPlannedPolicies(plans, false, ct);
        }
        foreach (var b in batch) await Store.HoldTask(b.Task.Part, ct);
        var verified = new List<GrVerifiedDecisionV1>();
        for (var i = 0; i < batch.Count; i++)
        {
            var b = batch[i];
            var decision = b.Entry.Decision!;
            var source = sources.Single(s => s.TaskId == b.Task.Id);
            if (pending[i] is { } prior)
            {
                var ready = await prior.Confirm(ct);
                await VerifyCycle(b.Task, b.Reassessment!.History, ready, false, ct);
                if (!MatchesCurrent(b.Task, policies[i].Selection, programs[i], b.Trace!.Last!.ScopeTag,
                    b.Held.StockOperation, b.Held.StockRoot.RootId, b.Held.InboundRequest))
                    throw Invalid("IQC_TASK_BASIS_CHANGED", 409);
            }
            else RequireCurrent(b.Task, b.Held, policies[i], programs[i]);
            var head = policies[i].Family.Heads.SingleOrDefault(h => h.FamilyId == b.Task.Context.FamilyId);
            if (head == null || !permissions[i].EvaluationUsable ||
                !MatchesDisposition(b.Entry, b.Snapshot, head, permissions[i])) throw Invalid("IQC_CURRENT_BLOCKED", 409);
            var local = decision.Partition.SelectMany(s => IqcQualityNoticeV1.Local(b.Task.Context.Mapping, s)
                .Select(r => new IqcSegmentV1(r.From, r.To, s.Quality))).OrderBy(s => Quantity(s.From)).ToArray();
            verified.Add(new(source, local, decision.Partition,
                policies[i].Evidence.Population.Population.UnitKind == "DISCRETE", b.Task, b.Trace));
            await RecheckAtCommit(reader, gate, b, ct);
        }
        return verified.ToArray();
    }

    private async Task<(OperationsOwnerV1.Authority Gate, List<CommercialCheck> Batch)> HoldCommercialOriginals(
        CP6Context transaction, OperationsAccessV1 reader, GoodsReceiptProviderV1.ReceiptAdmission admission,
        GoodsReceiptViewV1 receipt, GrAcceptanceSourceV1[] sources, CancellationToken ct,
        Action<Guid, string>? excludeReservationPart = null)
    {
        if (!ReferenceEquals(db, transaction) || !reader.OwnsContext(db) || !scope.Owns(db) ||
            !ReferenceEquals(admission.Provider, purchase) || admission.Actor != reader.ActorId) throw Hidden();
        await scope.ValidateAsync(admission.Lease, ct);
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (gate.Actor.UserId != reader.ActorId) throw Hidden();
        RequireTaskScope(gate);
        GoodsReceiptProviderV1.CommercialGrant? grant = null;
        InboundOriginalResultV1 posted;
        if (receipt.Commercial == "VOID_SUCCESSOR")
            (posted, grant) = await inbound.HoldCommercialPurchaseAsync(admission, receipt, ct);
        else posted = await inbound.HoldPostedPurchaseForAdmissionAsync(reader, purchase, admission, ct);
        var batch = new List<CommercialCheck>();
        foreach (var source in sources.OrderBy(s => s.PartId))
        {
            try { await ReadPart(source); }
            catch (OrderPriceCorrectionException e) when (excludeReservationPart != null && LeafUnproven(e))
            {
                excludeReservationPart(source.PartId, e.Message);
            }
        }
        return (gate, batch);

        async Task ReadPart(GrAcceptanceSourceV1 source)
        {
            var task = TaskFrom(await Store.TaskAsync(source.TaskId, ct) ?? throw Hidden());
            var observations = await Store.Read(task, ct);
            RequireTaskScope(gate, task, observations.Assignee);
            if (task.Receipt != admission.Receipt || task.Environment != scope.EnvironmentId || task.Part != source.PartId)
                throw Hidden();
            var root = IqcPurchaseSourceV1.Posted(posted, task.Part) ?? throw Hidden();
            var trace = grant?.Scopes.GetValueOrDefault(task.Part);
            if (grant != null && (!GoodsReceiptReductionV1.Matches(receipt, source, task, trace) ||
                root.Request != task.InboundRequest)) throw Hidden();
            var leaf = trace?.Leaf ?? await purchase.ReadPostedLeafForAdmissionAsync(admission, reader, task.Part, ct);
            var basis = grant?.Bases[task.Part] ??
                await purchase.HoldActualQualityBasisForAdmissionAsync(admission, reader, task.Part, ct) ?? throw Hidden();
            if (!root.Matches(leaf.StockOperation, leaf.Amount) ||
                !GoodsReceiptProviderV1.MatchesPurchaseSource(leaf.Part.Source, task.Source)) throw Hidden();
            _ = await View(reader, task, observations, ct);
            var history = await ReadDispositionHistory(reader, task, ct);
            var entry = history.Current ?? throw Invalid("IQC_CURRENT_BLOCKED", 409);
            var delivery = await Dispositions.Delivery(task.Id, source.OriginalId, ct) ?? throw Hidden();
            var current = CommercialOriginal(task, history, entry, delivery);
            if (current.Source != source || current.State != "DECIDED" || entry.Packet == null || entry.Review == null ||
                entry.Packet.BasisDigest != IqcEvidenceV1.Digest(task)) throw Invalid("IQC_CURRENT_BLOCKED", 409);
            var snapshot = observations.Snapshot();
            RequireSubmitted(observations, snapshot);
            var corrected = trace?.Last is { } range
                ? new CommercialReassessment(admission, new(range, basis, grant!.Inbound), history) : null;
            batch.Add(new(task, entry, snapshot, new(admission, basis, leaf, root.Request, root.Operation, root.Root),
                history.Revision, trace, corrected));
        }
    }

    private async Task RecheckAtCommit(OperationsAccessV1 reader, OperationsOwnerV1.Authority gate, CommercialCheck check,
        CancellationToken ct)
    {
        await Recheck(ct);
        reader.AtCommit(Recheck);

        async Task Recheck(CancellationToken t)
        {
            var state = await Store.Read(check.Task, t);
            await RequireReadable(reader, gate, check.Task, state, t);
            var history = await ReadDispositionHistory(reader, check.Task, t);
            if (check.Trace != null && (await IqcCycleStoreV1.Staged(db, check.Task, t) ||
                (await Store.LeafAsync(check.Task.Receipt, check.Task.Part, t))?.Digest != IqcEvidenceV1.Digest(check.Task)))
                throw Invalid("IQC_CYCLE_CHANGED", 409);
            if (history.Revision != check.Revision ||
                history.Current?.Decision?.Reference != check.Entry.Decision!.Reference ||
                state.Snapshot().Digest != check.Snapshot.Digest) throw Invalid("IQC_CURRENT_BLOCKED", 409);
        }
    }
}
