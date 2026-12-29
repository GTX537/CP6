using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    public async Task<IqcTaskReceiptV1> ActivateCycleAsync(Guid key, Guid task, string? tag,
        IqcCycleInputV1 input, CancellationToken ct) =>
        (await RunCycle(key, task, tag, input, false, ct)).Receipt ?? throw Hidden();

    public async Task<IqcCycleCheckV1> CheckCycleAsync(Guid key, Guid task, string? tag, IqcCycleInputV1 input,
        CancellationToken ct)
    {
        try { return await RunCycle(key, task, tag, input, true, ct); }
        catch (OrderPriceCorrectionException e) when (e.Status is 400 or 409 or 412 or 422 &&
            e.Message != "IQC_COMMAND_CONFLICT")
        {
            return new("REJECTED_BEFORE_REGISTRATION", e.Message, null);
        }
    }

    private Task<IqcCycleCheckV1> RunCycle(Guid key, Guid task, string? tag, IqcCycleInputV1 input,
        bool check, CancellationToken ct) => WithReassessmentAccess(async () =>
    {
        if (key == Guid.Empty || task == Guid.Empty || input.Revision <= 0 ||
            input.ContentDigest is not { Length: 64 } || !input.ContentDigest.All(char.IsAsciiHexDigitLower))
            throw Invalid("IQC_REQUEST_INVALID", 400);
        const string action = "ACTIVATE_CYCLE";
        var bytes = IqcEvidenceV1.Encode(new { action, task, tag, input });
        var subject = await owner.CurrentSubjectAsync(ct);
        Task<IqcTaskReceiptV1> Recover() => ReadHistory((reader, gate, t) =>
            reader.ActorId == subject ? Original(key, reader, gate, bytes, t) : throw Hidden(), ct);
        try { return new IqcCycleCheckV1("REGISTERED", null, await Recover()); }
        catch (OrderPriceCorrectionException e) when (e.Status == 404) { }

        IqcCycleV1? window = null;
        var outcome = await ReassessmentTransaction<IqcCycleCheckV1?>(async (reader, gate, lease, t) =>
        {
            window = null;
            if (reader.ActorId != subject) throw Hidden();
            if (await Journal.Read(JournalOwner(subject), key, t) != null) return null;
            _ = await reader.ActionAsync(Resource, "add", t);
            var prior = TaskFrom(await Store.TaskAsync(task, t) ?? throw Hidden());
            RequireTaskScope(gate, prior, (await Store.Read(prior, t)).Assignee);
            var ready = await PrepareReassessment(reader, gate, lease, task, "VERIFY", null, t, async token =>
            {
                var cut = await HoldAction(reader, Request(prior, action, null, null, [prior.Program.Reference],
                    null, new { tag, input }), token);
                if (!cut.EvaluationUsable) throw Invalid("IQC_QUALIFICATION_CHANGED", 409);
            });
            if (await Journal.Read(JournalOwner(subject), key, t) != null) return null;
            var approved = await RequireApproved(ready, task, input.Revision, input.ContentDigest, t);
            if (approved.Receipt.Etag != tag) throw Invalid("IQC_REASSESSMENT_CHANGED", 412);
            var latest = TaskFrom(await Store.LeafAsync(prior.Receipt, prior.Part, t) ?? throw Hidden());
            if (await IqcCycleStoreV1.Staged(db, prior, t)) throw Invalid("IQC_CYCLE_CHANGED", 409);
            var existing = latest.Id != task;
            if (existing)
            {
                RequireTaskScope(gate, latest, (await Store.Read(latest, t)).Assignee);
                if (latest.Cycle?.Approval != approved.Receipt) throw Invalid("IQC_CYCLE_CHANGED", 409);
            }
            var created = IqcCycleStoreV1.Successor(ready.Task, approved, ready.Admission.Evidence.Commercial,
                existing ? latest.Id : Guid.NewGuid(), existing ? latest.Actor : subject);
            if (existing && IqcEvidenceV1.Digest(created) != IqcEvidenceV1.Digest(latest))
                throw Invalid("IQC_CYCLE_CHANGED", 409);
            window = created.Cycle;
            if (check) return new("NOT_REGISTERED", null, null);
            if (!existing)
            {
                await Store.AppendTask(created, t);
                reader.AtCommit(async token =>
                {
                    var written = await Store.WrittenTaskAsync(created.Id, token);
                    if (written?.Digest != IqcEvidenceV1.Digest(created) ||
                        !written.Body.AsSpan().SequenceEqual(IqcEvidenceV1.Encode(created)))
                        throw Invalid("IQC_CYCLE_CHANGED", 409);
                });
            }
            var receipt = await Save(key, action, reader, bytes, created, new(created, []), "CREATED", t);
            return new("REGISTERED", null, receipt);
        }, !check, ct, t => IqcCycleStoreV1.CheckTime(db, window ?? throw Hidden(), t));
        return outcome ?? new IqcCycleCheckV1("REGISTERED", null, await Recover());
    }, ct);

    // 先在采购前缀和专业证明阶段参加，再取目录、政策头以及同一个 Part 锁。此后只核已持原件。
    private async Task<QualityPolicyOwnerV1.EnlistedPurchaseAdmission> HoldCycle(OperationsAccessV1 reader,
        OperationsOwnerV1.Authority gate, ScopeAuthorizationLeaseV1 lease, IqcFrozenTaskV1 task, string action,
        bool writer, Func<CancellationToken, Task> qualify, CancellationToken ct,
        StockKernel.StockPostingSourceCutV1? participant = null)
    {
        var cycle = task.Cycle ?? throw Hidden();
        var approval = cycle.Approval;
        var history = await ReadDispositionHistory(reader, task, ct);
        if (history.Latest?.Cause == "SOURCE_CORRECTION") throw Invalid("IQC_CYCLE_CHANGED", 409);
        var ready = await PrepareReassessment(reader, gate, lease, approval.TaskId, "VERIFY", null, ct, qualify,
            writer, history.DirectoryRevision ?? task.Context.DirectoryRevision, participant);
        await VerifyCycle(task, history, ready, action == "DECIDE", ct);
        await IqcCycleStoreV1.CheckTime(db, cycle, ct);
        reader.AtCommit(t => IqcCycleStoreV1.CheckTime(db, cycle, t));
        return ready.Admission;
    }

    private async Task VerifyCycle(IqcFrozenTaskV1 task, IqcDispositionHistoryV1 history,
        PreparedReassessment ready, bool deciding, CancellationToken ct)
    {
        var cycle = task.Cycle ?? throw Hidden();
        var approval = cycle.Approval;
        var approved = await RequireApproved(ready, approval.TaskId, approval.Revision, approval.ContentDigest, ct, deciding);
        var expected = IqcCycleStoreV1.Successor(ready.Task, approved, ready.Admission.Evidence.Commercial, task.Id, task.Actor);
        var latest = await Store.LeafAsync(task.Receipt, task.Part, ct) ?? throw Hidden();
        if (IqcEvidenceV1.Digest(expected) != latest.Digest || latest.Digest != IqcEvidenceV1.Digest(task) ||
            await IqcCycleStoreV1.Staged(db, task, ct) || await Reassessments.Staged(task.Id, ct) ||
            (await Dispositions.Read(task.Id, ct)).Revision != history.Revision)
            throw Invalid("IQC_CYCLE_CHANGED", 409);
        var head = ready.Admission.Family.Heads.SingleOrDefault(h => h.FamilyId == task.Context.FamilyId);
        if (head == null || head.Obligations.Any(o => o.State == "TRANSFERRED") ||
            (history.DirectoryRevision == null
                ? Digest(head) != cycle.HeadDigest || head.Obligations is not [{ State: "OPEN", Kind: "SOURCE_REASSESS" } pending] ||
                  !QualityEffectCoordinatesV1.Covers(pending.Ranges, task.Context.CanonicalRanges)
                : head.Disposition != history.Current?.Decision?.Reference ||
                  !QualityEffectCoordinatesV1.Normalize(head.Ranges).SequenceEqual(task.Context.CanonicalRanges)))
            throw Invalid("STALE_FAMILY_PROOF", 409);
    }
}
