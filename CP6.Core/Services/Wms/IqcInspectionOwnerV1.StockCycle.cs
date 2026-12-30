using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    private sealed record StockCycleRow(Guid TaskId, long Cycle, Guid? DecisionId, long? Sequence);

    // Serializable 入口已披露目标收货。RC 入口只在持有同叶采购前缀和检验锁后调用，不回取收货锁。
    internal async Task<StockIqcChainV1> StockChainAsync(OperationsAccessV1 caller, IqcFrozenTaskV1 anchor,
        StockCommittedCutV1 cut, CancellationToken ct)
    {
        if (!caller.OwnsContext(db) || !scope.Owns(db) || anchor.Environment != scope.EnvironmentId) throw Hidden();
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (gate.Actor.UserId != caller.ActorId) throw Hidden();
        var reader = await caller.SourceAsync(Resource, ct);
        var snapshot = cut.For(db);
        var rows = await db.Database.SqlQuery<StockCycleRow>($"""
            SELECT t.id AS "TaskId",t.cycle AS "Cycle",d.decision_id AS "DecisionId",d.sequence AS "Sequence"
            FROM cp6_wms_iqc_v1.tasks t LEFT JOIN cp6_wms_iqc_v1.dispositions d
              ON (d.tenant_id,d.environment_id,d.task_id)=(t.tenant_id,t.environment_id,t.id)
             AND d.decision_id IS NOT NULL AND d.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
             AND pg_visible_in_snapshot(d.writer_xid,{snapshot}::pg_snapshot)
            WHERE t.tenant_id={db.CurrentTenantId} AND t.environment_id={anchor.Environment}
              AND t.receipt_id={anchor.Receipt} AND t.part_id={anchor.Part}
              AND t.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(t.writer_xid,{snapshot}::pg_snapshot)
            ORDER BY t.cycle,d.revision
            """).ToArrayAsync(ct);
        var tasks = new List<IqcFrozenTaskV1>();
        var scale = await GoodsReceiptProviderV1.StockScale(db, anchor, snapshot, ct);
        var issued = new List<StockIqcNoticeV1>();
        var seen = new HashSet<Guid>();
        IqcDispositionHistoryV1? history = null;
        foreach (var group in rows.GroupBy(r => r.TaskId))
        {
            var task = TaskFrom(await Store.TaskAsync(group.Key, ct) ?? throw Hidden());
            var cycle = task.Cycle;
            if (task.Id != group.Key || group.First().Cycle != tasks.Count + 1L ||
                (cycle?.Number ?? 1L) != tasks.Count + 1L || (cycle == null) != (tasks.Count == 0))
                throw StockIqcChainV1.Conflict();
            StockIqcChainV1.RequireLeaf(anchor, task);
            await RequireReadable(reader, gate, task, await Store.Read(task, ct), ct);
            if (cycle != null)
            {
                var prior = tasks[^1];
                var last = issued.LastOrDefault() ?? throw StockIqcChainV1.Conflict();
                if (cycle.Approval.TaskId != prior.Id || cycle.Root != tasks[0].Id ||
                    history?.Latest is not { State: "REOPEN", Cause: "SOURCE_CORRECTION" } reopened ||
                    IqcEvidenceV1.Digest(cycle.Previous) != IqcEvidenceV1.Digest(last.Decision) ||
                    IqcEvidenceV1.Digest(cycle.Range.Current) != IqcEvidenceV1.Digest(reopened.CorrectedScope) ||
                    cycle.Range.Correction != reopened.Correction ||
                    !QualityPolicyOwnerV1.LocalEffective(cycle.Range, tasks[0]).SequenceEqual(task.Context.LocalRanges))
                    throw StockIqcChainV1.Conflict();
            }
            tasks.Add(task);
            history = await ReadDispositionHistory(reader, task, ct);
            foreach (var row in group)
            {
                if (row.DecisionId is not { } id) continue;
                if (!seen.Add(id) || history.Find(id) is not { Decision: { } decision, Packet: { } packet } entry ||
                    row.Sequence != decision.Sequence || packet.Digest != PacketDigest(packet) ||
                    packet.BasisDigest != IqcEvidenceV1.Digest(task) || packet.ScopeTag != task.ScopeTag ||
                    await Dispositions.DecisionTask(id, ct) != task.Id ||
                    decision.Previous is { } previous && await Dispositions.DecisionTask(previous.Id, ct) != issued.LastOrDefault()?.Task.Id)
                    throw StockIqcChainV1.Conflict();
                var gr = await Dispositions.Delivery(task.Id, decision.GrKey, ct) ?? throw StockIqcChainV1.Conflict();
                var stock = await Dispositions.Delivery(task.Id, decision.StockKey, ct) ?? throw StockIqcChainV1.Conflict();
                _ = CommercialOriginal(task, history, entry, gr);
                IqcQualityNoticeV1.RequireStockOriginal(db.CurrentTenantId, task, entry, stock);
                var notice = new StockIqcNoticeV1(task, decision, stock, scale);
                StockIqcChainV1.RequireLink(issued.LastOrDefault(), notice);
                issued.Add(notice);
            }
            if (history.LastDecision?.Reference.Id != group.Last().DecisionId) throw StockIqcChainV1.Conflict();
        }
        if (history == null || !tasks.Any(t => t.Id == anchor.Id && IqcEvidenceV1.Digest(t) == IqcEvidenceV1.Digest(anchor)))
            throw StockIqcChainV1.Conflict();
        return new(tasks.ToArray(), history, issued.ToArray());
    }

    internal Task<GoodsReceiptProviderV1.StockScope> StockScopeAsync(OperationsAccessV1 reader,
        IqcFrozenTaskV1 root, StockCommittedCutV1 cut, CancellationToken ct) =>
        purchase.ReadStockScopeAsync(reader, root, cut, ct);

    // 只读重建批准所依据的本叶原件和复用选择，不取得写租约或登记目录。
    private async Task<bool?> CurrentStockApproval(OperationsAccessV1 reader, StockIqcChainV1 chain,
        PurchaseQualityBasisV1 commercial, string sourceDigest, IqcObservationProgramV1 program, CancellationToken ct)
    {
        var task = chain.Latest;
        var cycle = task.Cycle!;
        var prior = chain.Tasks[^2];
        var approved = await Reassessments.Read(prior.Id, null, ct);
        if (approved == null || approved.Receipt != cycle.Approval || approved.Authority != cycle.Authority ||
            approved.Basis.SourceDigest != sourceDigest || approved.Approver == null || approved.Approver == approved.Author ||
            IqcEvidenceV1.Digest(IqcCycleStoreV1.Successor(prior, approved, commercial, task.Id, task.Actor)) !=
            IqcEvidenceV1.Digest(task)) return null;
        var basis = approved.Basis;
        var snapshot = (await Store.Read(prior, ct)).Snapshot();
        if (snapshot.Digest != basis.Snapshot.Digest) return null;
        var rule = await HoldReuse(reader, prior, cycle.Range, snapshot, program, task.Policy, task.BaseSlots, ct);
        if (rule.Rule != cycle.Rule || !rule.RequireNew.Order().SequenceEqual(basis.RequireNew)) return null;
        var permission = await HoldAction(reader, Request(prior, "REASSESS_VERIFY", null, null,
            [rule.Rule, program.Reference, ..VerifiedEvidence(snapshot)], approved.Authority,
            new { stamp = approved.Input.BasisDigest, input = (IqcReassessmentInputV1?)null, previous = approved.Receipt,
                author = (Guid?)approved.Author, approver = approved.Approver }, approved.Author), ct);
        await IqcCycleStoreV1.CheckTime(db, cycle, ct);
        reader.AtCommit(t => IqcCycleStoreV1.CheckTime(db, cycle, t));
        if (permission.Authority != approved.Authority || permission.ContentAuthor != approved.Author ||
            permission.ContentApprover != approved.Approver) return null;
        return permission.EvaluationUsable;
    }
}
