using System.Data;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Mes.QualityPolicyRules;
using static CP6.Core.Services.Wms.IqcReassessmentStoreV1;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    private IqcReassessmentStoreV1 Reassessments => new(db, scope.EnvironmentId);

    public Task<IqcReassessmentOptionsV1> ReassessmentOptionsAsync(Guid task, CancellationToken ct) =>
        WithReassessmentAccess(() => ReassessmentTransaction(async (reader, gate, lease, t) =>
            (await PrepareReassessment(reader, gate, lease, task, null, null, t)).Options, false, ct), ct);

    public Task<IqcReassessmentReceiptV1> DraftReassessmentAsync(Guid key, Guid task, string? tag,
        IqcReassessmentInputV1 input, CancellationToken ct) => ChangeReassessment("DRAFT", key, task, tag, input, ct);

    public Task<IqcReassessmentReceiptV1> ValidateReassessmentAsync(Guid key, Guid task, string? tag,
        IqcReassessmentInputV1 input, CancellationToken ct) => ChangeReassessment("VALIDATED", key, task, tag, input, ct);

    public Task<IqcReassessmentReceiptV1> FreezeReassessmentAsync(Guid key, Guid task, string? tag,
        IqcReassessmentInputV1 input, CancellationToken ct) => ChangeReassessment("FROZEN", key, task, tag, input, ct);

    public Task<IqcReassessmentReceiptV1> ApproveReassessmentAsync(Guid key, Guid task, string? tag,
        IqcReassessmentInputV1 input, CancellationToken ct) => ChangeReassessment("APPROVED", key, task, tag, input, ct);

    public Task<IqcReassessmentVersionV1> ReadReassessmentAsync(Guid task, long revision, CancellationToken ct) =>
        WithReassessmentAccess(() => ReadHistory((reader, gate, t) => DiscloseVersion(reader, gate, task, revision, t), ct), ct);

    public Task<IqcReassessmentReceiptV1> QueryReassessmentAsync(Guid key, CancellationToken ct) =>
        WithReassessmentAccess(() => ReadHistory((reader, gate, t) => ReassessmentOriginal(reader, gate, key, null, t), ct), ct);

    private async Task<T> WithReassessmentAccess<T>(Func<Task<T>> work, CancellationToken ct)
    {
        RequireContext();
        if (!await Reassessments.CanRead(ct)) throw Hidden();
        try { return await work(); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InsufficientPrivilege) { throw Hidden(); }
    }

    private async Task<IqcReassessmentVersionV1> DiscloseVersion(OperationsAccessV1 reader,
        OperationsOwnerV1.Authority gate, Guid id, long revision, CancellationToken ct)
    {
        var task = await DisclosedTask(reader, gate, id, ct);
        _ = await View(reader, task, await Store.Read(task, ct), ct);
        _ = await ReadDispositionHistory(reader, task, ct);
        var version = await Reassessments.Read(id, revision, ct) ?? throw Hidden();
        await RequireVersionReader(reader, task, version, ct);
        return version;
    }

    private async Task RequireVersionReader(OperationsAccessV1 reader, IqcFrozenTaskV1 task,
        IqcReassessmentVersionV1 version, CancellationToken ct)
    {
        var basis = version.Basis;
        if (basis.Range.Part != task.Part || basis.Range.Receipt != task.Receipt || professional == null ||
            !await professional.CanReadAsync(db, reader.ActorId, task.Environment,
                [version.Authority, basis.ReuseRule, basis.Program.Reference, ..basis.Context.PopulationEvidence,
                    ..basis.Program.Requirements.SelectMany(r => new[] { r.Method, r.Standard })], ct))
            throw Hidden();
        if (basis.IssuedTask is { } issued)
        {
            var signed = TaskFrom(await Store.TaskAsync(issued.TaskId, ct) ?? throw Hidden());
            var gate = await owner.AuthorityAsync(Resource, "query", ct);
            if (gate.Actor.UserId != reader.ActorId || signed.Id != issued.TaskId || signed.Part != task.Part ||
                signed.Receipt != task.Receipt || signed.Environment != task.Environment) throw Hidden();
            var state = await Store.Read(signed, ct, issued.TaskRevision);
            RequireTaskScope(gate, signed, state.Assignee);
            if (!await professional.CanReadAsync(db, reader.ActorId, signed.Environment, TaskEvidence(signed, state, state.Snapshot()), ct) ||
                !(await ReadDispositionHistory(reader, signed, ct, issued.ResultRevision)).Contains(basis.PreviousDecision.Reference))
                throw Hidden();
        }
    }

    private async Task<IqcReassessmentReceiptV1> ReassessmentOriginal(OperationsAccessV1 reader,
        OperationsOwnerV1.Authority gate, Guid key, byte[]? input, CancellationToken ct)
    {
        RequireTaskScope(gate);
        var original = await Journal.ReadCommitted(Reassessments.JournalOwner(reader.ActorId), key, ct) ?? throw Hidden();
        if (original.Contract != Contract || original.Actor != reader.ActorId || original.State != "COMMITTED" ||
            original.Objects is not [var task] || original.Input == null ||
            original.Digest != MainOwnerOperationJournalV1.Digest(original.Input)) throw Hidden();
        var receipt = JsonSerializer.Deserialize<IqcReassessmentReceiptV1>(original.Result) ?? throw Hidden();
        var saved = await DiscloseVersion(reader, gate, task, receipt.Revision, ct);
        if (receipt != saved.Receipt || receipt.RequestKey != key || (saved.Approver ?? saved.Author) != reader.ActorId)
            throw Hidden();
        if (input != null && !MainOwnerOperationJournalV1.Matches(original, input))
            throw Invalid("IQC_COMMAND_CONFLICT", 409);
        return receipt;
    }

    // 读核与实际提交执行同一套条件，未登记时回滚整个准入事务，不写业务结果。
    public Task<IqcReassessmentCheckV1> CheckReassessmentAsync(string state, Guid key, Guid task, string? tag,
        IqcReassessmentInputV1 input, CancellationToken ct) =>
        WithReassessmentAccess(() => RunReassessment(state, key, task, tag, input, true, ct), ct);

    private async Task<IqcReassessmentReceiptV1> ChangeReassessment(string state, Guid key, Guid task,
        string? tag, IqcReassessmentInputV1 input, CancellationToken ct) =>
        (await WithReassessmentAccess(() => RunReassessment(state, key, task, tag, input, false, ct), ct)).Receipt ?? throw Hidden();

    private async Task<IqcReassessmentCheckV1> RunReassessment(string state, Guid key, Guid task, string? tag,
        IqcReassessmentInputV1 input, bool check, CancellationToken ct)
    {
        if (key == Guid.Empty || state is not ("DRAFT" or "VALIDATED" or "FROZEN" or "APPROVED"))
            throw Invalid("IQC_REQUEST_INVALID", 400);
        var bytes = IqcEvidenceV1.Encode(new { state, task, tag, input });
        var subject = await owner.CurrentSubjectAsync(ct);
        Task<IqcReassessmentReceiptV1> Recover() => ReadHistory((reader, gate, t) =>
            reader.ActorId == subject ? ReassessmentOriginal(reader, gate, key, bytes, t) : throw Hidden(), ct);
        try { return new("REGISTERED", null, await Recover()); }
        catch (OrderPriceCorrectionException e) when (e.Status == 404) { }

        var outcome = await ReassessmentTransaction<IqcReassessmentCheckV1?>(async (reader, gate, lease, t) =>
        {
            if (reader.ActorId != subject) throw Hidden();
            if (await Journal.Read(Reassessments.JournalOwner(subject), key, t) != null) return null;
            _ = await reader.ActionAsync(Resource, state == "APPROVED" ? "judge" : "edit", t);
            IqcReassessmentVersionV1 version;
            try
            {
                var ready = await PrepareReassessment(reader, gate, lease, task, state, input, t);
                version = NextVersion(ready, reader, state, key, tag, input);
            }
            catch (OrderPriceCorrectionException e) when (check && e.Status is 400 or 409 or 412 or 422)
            {
                return new("REJECTED_BEFORE_REGISTRATION", e.Message, null, IqcRetestIssueV1.From(e));
            }
            if (check) return new("NOT_REGISTERED", null, null);
            await Reassessments.Append(version, subject, bytes, t);
            return new("REGISTERED", null, version.Receipt);
        }, !check, ct);
        return outcome ?? new("REGISTERED", null, await Recover());
    }

    private async Task<T> ReassessmentTransaction<T>(
        Func<OperationsAccessV1, OperationsOwnerV1.Authority, ScopeAuthorizationLeaseV1, CancellationToken, Task<T>> action,
        bool write, CancellationToken ct, Func<CancellationToken, Task>? finalTime = null)
    {
        RequireContext();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                var lease = await scope.AcquireAsync(ct);
                var gate = await owner.AuthorityAsync(Resource, "query", ct);
                RequireTaskScope(gate);
                var reader = new OperationsAccessV1(db, owner, gate);
                reader.AtCommit(t => scope.ValidateAsync(lease, t));
                T result;
                try { result = await action(reader, gate, lease, ct); }
                catch (OrderPriceCorrectionException e) when (IqcRetestIssueV1.From(e) != null)
                {
                    // 成员定位也是任务内容。拒绝时同样先过最终披露门。
                    await owner.ValidateFinalAuthorityAsync(reader, reader.ActorId, ct);
                    throw;
                }
                await owner.ValidateFinalAuthorityAsync(reader, reader.ActorId, ct);
                if (finalTime != null && result != null) await finalTime(ct);
                if (!write || result == null) await tx.RollbackAsync(ct);
                else
                {
                    ct.ThrowIfCancellationRequested();
                    try { await tx.CommitAsync(ct); }
                    catch (Exception e) when (e.GetBaseException() is not PostgresException)
                    {
                        throw Invalid("IQC_OUTCOME_UNKNOWN", 503, e);
                    }
                }
                return result;
            }
            catch (Exception e) when (e.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" })
            {
                ct.ThrowIfCancellationRequested();
                if (attempt >= 3) throw Invalid("TECHNICAL_RETRY", 503, e);
            }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Hidden(); }
        }
    }

    private sealed record PreparedReassessment(IqcReassessmentOptionsV1 Options, IqcReassessmentVersionV1? Previous,
        IqcProfessionalCutV1? Qualification, IqcFrozenTaskV1 Task, QualityPolicyOwnerV1.EnlistedPurchaseAdmission Admission);

    private static IqcReassessmentVersionV1 NextVersion(PreparedReassessment ready, OperationsAccessV1 reader,
        string state, Guid key, string? tag, IqcReassessmentInputV1 input)
    {
        var (options, previous, qualification, _, _) = ready;
        var actor = reader.ActorId;
        if (options.Etag != tag || input.ExpectedRevision != options.Revision || input.BasisDigest != options.BasisDigest)
            throw Invalid("IQC_REASSESSMENT_CHANGED", 412);
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000 || !options.Lines.Matches(input.Lines))
            throw Invalid("IQC_REASSESSMENT_INCOMPLETE");
        var author = state == "DRAFT" ? actor : previous?.Author ?? throw Hidden();
        var content = Content(author, input);
        var cut = Required(qualification);
        if (!cut.EvaluationUsable) throw Invalid("IQC_QUALIFICATION_CHANGED", 409);
        if (state == "DRAFT")
        {
            if (previous?.Receipt.State == "APPROVED" && previous.Input.BasisDigest == input.BasisDigest)
                throw Invalid("IQC_REASSESSMENT_ALREADY_APPROVED", 409);
        }
        else
        {
            var expected = state switch { "VALIDATED" => "DRAFT", "FROZEN" => "VALIDATED", _ => "FROZEN" };
            if (previous?.Receipt.State != expected || previous.Receipt.ContentDigest != content)
                throw Invalid("IQC_REASSESSMENT_CHANGED", 409);
        }
        if (state == "APPROVED")
        {
            var entries = options.Basis.Snapshot.SlotEntries;
            var collectors = entries.Select(e => e.Sample?.Collector).OfType<Guid>().Distinct().ToArray();
            var authors = entries.Select(e => e.Head?.Author).OfType<Guid>().Distinct().ToArray();
            if (actor == author || collectors is [var collector] && actor == collector || authors is [var writer] && actor == writer)
                throw Invalid("SEGREGATION_VIOLATION");
            if (cut.ContentAuthor != author || cut.ContentApprover != actor)
                throw Invalid("IQC_CONTENT_APPROVAL_REQUIRED", 409);
        }
        else if (actor != author) throw Hidden();
        var revision = checked(options.Revision + 1);
        var task = options.Basis.TaskId;
        var receipt = new IqcReassessmentReceiptV1(key, task, revision, state, content,
            IqcReassessmentStoreV1.Tag(task, revision, content));
        return new(receipt, input, options.Basis, author, state == "APPROVED" ? actor : null,
            cut.Authority, cut.InputDigest, reader.ReadScopeVersion, previous?.Receipt.Etag);
    }

    // 后继只在自身原生事务内消费确切批准版。历史查回本身不授予激活资格。
    internal async Task<IqcReassessmentVersionV1> HoldApprovedReassessmentAsync(CP6Context transaction,
        OperationsAccessV1 caller, ScopeAuthorizationLeaseV1 lease, Guid task, long revision, string contentDigest,
        CancellationToken ct)
    {
        if (!ReferenceEquals(transaction, db) || !caller.OwnsContext(db) || !scope.Owns(db)) throw Hidden();
        await scope.ValidateAsync(lease, ct);
        caller.AtCommit(t => scope.ValidateAsync(lease, t));
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (gate.Actor.UserId != caller.ActorId) throw Hidden();
        var reader = await caller.SourceAsync(Resource, ct);
        var ready = await PrepareReassessment(reader, gate, lease, task, "VERIFY", null, ct);
        return await RequireApproved(ready, task, revision, contentDigest, ct);
    }

    private async Task<IqcReassessmentVersionV1> RequireApproved(PreparedReassessment ready, Guid task, long revision,
        string contentDigest, CancellationToken ct, bool deciding = false)
    {
        var version = ready.Previous ?? throw Hidden();
        if (await Reassessments.Read(task, revision, ct) == null) throw Hidden();
        var cut = Required(ready.Qualification);
        if (deciding && (!cut.EvaluationUsable || cut.Authority != version.Authority))
            throw Invalid("IQC_PROFESSIONAL_AUTHORITY_REVOKED", 403);
        if (version.Receipt.State != "APPROVED" || version.Receipt.Revision != revision ||
            version.Receipt.ContentDigest != contentDigest || version.Input.BasisDigest != ready.Options.BasisDigest ||
            version.Approver == null || version.Approver == version.Author || cut.ContentAuthor != version.Author ||
            cut.ContentApprover != version.Approver || !cut.EvaluationUsable || cut.Authority != version.Authority ||
            !ready.Options.Lines.Matches(version.Input.Lines))
            throw Invalid("IQC_REASSESSMENT_CHANGED", 409);
        return version;
    }

    private async Task<PreparedReassessment> PrepareReassessment(OperationsAccessV1 reader, OperationsOwnerV1.Authority gate,
        ScopeAuthorizationLeaseV1 lease, Guid id, string? action, IqcReassessmentInputV1? input, CancellationToken ct,
        Func<CancellationToken, Task>? qualify = null, bool familyWriter = false, long? activeDirectory = null,
        StockKernel.StockPostingSourceCutV1? participant = null)
    {
        var pending = await PlanReassessment(reader, gate, lease, id, action, input, ct, qualify, familyWriter,
            activeDirectory, participant, null);
        await quality.HoldPlannedPolicies([pending.Policy], familyWriter, ct);
        await Store.HoldTask(pending.Part, ct);
        return await pending.Confirm(ct);
    }

    // Ready 是锁前已取得的内容。Confirm 核对其间没有变化后返回同一份。
    private sealed record PendingReassessment(Guid Part, QualityPolicyOwnerV1.PendingPolicy Policy, PreparedReassessment Ready,
        Func<CancellationToken, Task<PreparedReassessment>> Confirm);

    private sealed record CommercialReassessment(GoodsReceiptProviderV1.ReceiptAdmission Admission,
        GoodsReceiptProviderV1.ReassessmentSource Source, IqcDispositionHistoryV1 History);

    private async Task<PendingReassessment> PlanReassessment(OperationsAccessV1 reader, OperationsOwnerV1.Authority gate,
        ScopeAuthorizationLeaseV1 lease, Guid id, string? action, IqcReassessmentInputV1? input, CancellationToken ct,
        Func<CancellationToken, Task>? qualify, bool familyWriter, long? activeDirectory,
        StockKernel.StockPostingSourceCutV1? participant, CommercialReassessment? commercial)
    {
        RequireTaskScope(gate);
        var task = TaskFrom(await Store.TaskAsync(id, ct) ?? throw Hidden());
        if (task.Id != id || task.Environment != scope.EnvironmentId) throw Hidden();
        var observed = await Store.Read(task, ct);
        RequireTaskScope(gate, task, observed.Assignee);
        if (action != null && !await Reassessments.CanHold(action == "VERIFY", ct)) throw Hidden();
        var held = commercial?.Admission ?? (action == null
            ? await purchase.ReadReceiptForReassessmentOptionsAsync(reader, scope, lease, task.Receipt, ct)
            : await purchase.HoldReceiptForAdmissionAsync(reader, scope, lease, task.Receipt, ct));
        var root = task.Cycle == null ? task : TaskFrom(await Store.TaskAsync(task.Cycle.Root, ct) ?? throw Hidden());
        if (root.Cycle != null || task.Part != root.Part || task.Receipt != root.Receipt || task.StockRoot != root.StockRoot ||
            task.Environment != root.Environment || task.InboundRequest != root.InboundRequest ||
            !GoodsReceiptProviderV1.MatchesPurchaseSource(root.Source, task.Source)) throw Hidden();
        var corrected = commercial?.Source ?? await inbound.HoldReassessmentAsync(held, root, ct, participant);
        if (commercial != null && (action != "VERIFY" || familyWriter || participant != null ||
            held.Receipt != root.Receipt || root.StockOperation != corrected.Range.Operation ||
            root.ScopeTag != corrected.Range.OriginalTag || root.StockRoot != corrected.Range.Physical.PhysicalRoot ||
            !GoodsReceiptProviderV1.MatchesPurchaseSource(root.Source, corrected.Range.Source))) throw Hidden();
        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        var snapshot = (await View(reader, task, observed, ct)).Snapshot;
        var history = await ReadDispositionHistory(reader, task, ct);
        var previous = await Reassessments.Read(id, null, ct);
        if (previous != null) await RequireVersionReader(reader, task, previous, ct);
        var range = corrected.Range;
        if (history.Latest is not { State: "REOPEN", Cause: "SOURCE_CORRECTION", DirectoryRevision: { } directory,
                Correction: { } correction, CorrectedScope: { } changed } reopened ||
            !InboundReceiptContractV1.SameReference(correction, range.Correction) ||
            IqcEvidenceV1.Digest(changed) != IqcEvidenceV1.Digest(range.Current) ||
            reopened.Id != GoodsReceiptWireV1.StableId(new { task.Id, correction, scopeRevision = range.ChangedAt }))
            throw Invalid("IQC_REASSESSMENT_PREDECESSOR_REQUIRED", 409);

        // 尚未签发就被作废的周期只提供当前观察和重开依据。按最后一次真实决定找双包，不补造中间决定。
        var signed = task;
        var signedHistory = history;
        var signedState = observed;
        var signedSnapshot = snapshot;
        IqcIssuedTaskHeadV1? issuedHead = null;
        if (history.LastDecision == null)
        {
            if (task.Cycle is not { } cycle || range.ChangedAt <= cycle.Range.ChangedAt ||
                await Dispositions.DecisionTask(cycle.Previous.Reference.Id, ct) is not { } signedId)
                throw Invalid("IQC_REASSESSMENT_PREDECESSOR_REQUIRED", 409);
            signed = TaskFrom(await Store.TaskAsync(signedId, ct) ?? throw Hidden());
            if (signed.Id != signedId || signed.Environment != task.Environment || signed.Receipt != task.Receipt ||
                signed.Part != task.Part || signed.StockRoot != task.StockRoot || signed.InboundRequest != task.InboundRequest ||
                (signed.Cycle?.Root ?? signed.Id) != root.Id || (signed.Cycle?.Number ?? 1) >= cycle.Number ||
                signed.Context.FamilyId != task.Context.FamilyId ||
                !GoodsReceiptProviderV1.MatchesPurchaseSource(signed.Source, task.Source)) throw Hidden();
            signedState = await Store.Read(signed, ct);
            RequireTaskScope(gate, signed, signedState.Assignee);
            signedSnapshot = (await View(reader, signed, signedState, ct)).Snapshot;
            signedHistory = await ReadDispositionHistory(reader, signed, ct);
            if (signedHistory.Latest is not { State: "REOPEN", Cause: "SOURCE_CORRECTION" } prior ||
                signedHistory.LastDecision is not { } last ||
                IqcEvidenceV1.Digest(last) != IqcEvidenceV1.Digest(cycle.Previous))
                throw Invalid("IQC_REASSESSMENT_PREDECESSOR_REQUIRED", 409);
            issuedHead = new(signed.Id, signedState.Revision, signedHistory.Revision, signedHistory.ResultSetHead,
                prior.Id, signedSnapshot.Digest);
        }
        if (signedHistory.LastDecision is not { } decision || signedHistory.Find(decision.Reference.Id) is not
                { State: "DECIDED", Packet: { } packet } issued || packet.SnapshotRef != signedSnapshot.Digest ||
            packet.ScopeTag != signed.ScopeTag || packet.BasisDigest != IqcEvidenceV1.Digest(signed) ||
            packet.Digest != PacketDigest(packet) || decision.ScopeProof.DomainRef != range.Physical.Domain)
            throw Invalid("IQC_REASSESSMENT_PREDECESSOR_REQUIRED", 409);
        RequireSubmitted(signedState, signedSnapshot);
        var gr = await Dispositions.Delivery(signed.Id, decision.GrKey, ct) ?? throw Hidden();
        var stock = await Dispositions.Delivery(signed.Id, decision.StockKey, ct) ?? throw Hidden();
        IqcQualityNoticeV1.RequireGrOriginal(db.CurrentTenantId, signed, issued, gr);
        IqcQualityNoticeV1.RequireStockOriginal(db.CurrentTenantId, signed, issued, stock);

        IqcReassessmentOptionsV1? options = null;
        IqcProfessionalCutV1? permission = null;
        var (prepared, policy) = await quality.PlanReassessment(reader, held, corrected, root, directory, async (plan, t) =>
        {
            var program = await HoldProgram(reader, plan.Context.Binding, plan.Policy, t);
            var slots = IqcObservationStateV1.CreateSlots(program, plan.Policy, plan.Context)
                .Select(s => s with { Id = GoodsReceiptWireV1.StableId(new { task.Id, range.Part, range.ScopeVersion,
                    plan.Policy.Plan, s.MemberId, s.MemberRange, s.RequirementId, s.Point, s.Replicate }) }).ToArray();
            var rule = await HoldReuse(reader, task, range, snapshot, program, plan.Policy, slots, t);
            var basis = new IqcReassessmentBasisV1(id, task.Environment, observed.Revision, history.Revision,
                reopened.Id, range, task.InboundRequest, decision, gr.Digest, stock.Digest, plan.SourceDigest, Digest(plan.Head),
                plan.OriginalMembership, plan.Population, plan.Context, plan.Policy, program, snapshot, slots,
                rule.Rule, rule.RequireNew.Order().ToArray(), history.ResultSetHead, issuedHead);
            var stamp = IqcEvidenceV1.Digest(basis);
            var lines = ReassessmentLines(task, basis);
            var revision = previous?.Receipt.Revision ?? 0;
            var tag = previous?.Receipt.Etag ?? IqcReassessmentStoreV1.Tag(id, 0, stamp);
            options = new(revision, tag, stamp, basis, lines);
            if (action == null) return;
            var author = action == "DRAFT" ? reader.ActorId : previous?.Author;
            permission = await HoldAction(reader, Request(task, "REASSESS_" + action, null, null,
                [rule.Rule, program.Reference, ..VerifiedEvidence(snapshot)], previous?.Authority,
                new { stamp, input, previous = previous?.Receipt, author, approver = previous?.Approver }, author), t);
            if (qualify != null) await qualify(t);
        }, ct, familyWriter, activeDirectory);

        var ready = new PreparedReassessment(options ?? throw Hidden(), previous, permission, task, prepared.Admission);
        return new(task.Part, policy, ready, async t =>
        {
            await CheckHeads(t);
            if (await Reassessments.Staged(id, t)) throw Invalid("IQC_REASSESSMENT_CHANGED", 409);
            reader.AtCommit(CheckHeads);
            return ready;
        });

        async Task CheckHeads(CancellationToken t)
        {
            // 新周期仍须按原批准复核前驱，但已被接续的未签发任务不能再制另一份清单。
            if (issuedHead != null && action != "VERIFY" &&
                TaskFrom(await Store.LeafAsync(task.Receipt, task.Part, t) ?? throw Hidden()).Id != task.Id)
                throw Invalid("IQC_CYCLE_CHANGED", 409);
            await CheckHead(task, observed, snapshot, history, t);
            if (issuedHead != null) await CheckHead(signed, signedState, signedSnapshot, signedHistory, t);
            if ((await Reassessments.Read(id, null, t))?.Receipt != previous?.Receipt)
                throw Invalid("IQC_REASSESSMENT_CHANGED", 409);
        }

        async Task CheckHead(IqcFrozenTaskV1 target, IqcObservationStateV1 baseline, IqcObservationSnapshotV1 frozen,
            IqcDispositionHistoryV1 expected, CancellationToken t)
        {
            var current = await Store.Read(target, t);
            RequireTaskScope(gate, target, current.Assignee);
            var actual = await Dispositions.Read(target.Id, t);
            if (current.Revision != baseline.Revision || current.Snapshot().Digest != frozen.Digest ||
                actual.Latest?.Id != expected.Latest?.Id || actual.Revision != expected.Revision ||
                actual.ResultSetHead != expected.ResultSetHead || actual.LastDecision?.Reference != expected.LastDecision?.Reference ||
                (action == "VERIFY" || target.Id != id) && await Reassessments.Staged(target.Id, t))
                throw Invalid("IQC_REASSESSMENT_CHANGED", 409);
        }
    }

    private async Task<IqcReuseCutV1> HoldReuse(OperationsAccessV1 reader, IqcFrozenTaskV1 task,
        GoodsReceiptRangeResolutionV1 range, IqcObservationSnapshotV1 snapshot, IqcObservationProgramV1 program,
        QualityPolicyResolutionV1 policy, IqcSlotV1[] slots, CancellationToken ct)
    {
        if (professional is not IIqcReassessmentSourceV1 source) throw Invalid("IQC_REUSE_RULE_UNAVAILABLE", 503);
        var request = new IqcReuseRequestV1(task.Id, range, snapshot, task.Program, program, policy, slots,
            IqcEvidenceV1.Digest(new { task.Id, range, snapshot.Digest, original = task.Program, program, policy, slots }));
        var original = await Read(ct);
        var stamp = IqcEvidenceV1.Digest(new { original.Rule, original.RequireNew });
        reader.AtCommit(async t =>
        {
            var final = await Read(t);
            if (IqcEvidenceV1.Digest(new { final.Rule, final.RequireNew }) != stamp)
                throw Invalid("IQC_REUSE_RULE_CHANGED", 409);
        });
        return original;

        async Task<IqcReuseCutV1> Read(CancellationToken t)
        {
            var cut = await source.HoldReuseAsync(db, reader.ActorId, task.Environment, request, t);
            if (cut == null || cut.Tenant != db.CurrentTenantId || cut.Environment != task.Environment ||
                cut.Mode != "REAL" || cut.Actor != reader.ActorId || !ReferenceEquals(cut.Transaction, db.Database.CurrentTransaction) ||
                cut.InputDigest != request.InputDigest || !Evidence(cut.Rule) || cut.Rule.Owner != source.RuleOwner ||
                cut.RequireNew == null || cut.RequireNew.Distinct().Count() != cut.RequireNew.Length ||
                cut.RequireNew.Except(slots.Select(s => s.Id)).Any() ||
                !await professional.CanReadAsync(db, reader.ActorId, task.Environment, [cut.Rule], t))
                throw Hidden();
            return cut;
        }
    }

    internal static IqcReassessmentLinesV1 ReassessmentLines(IqcFrozenTaskV1 task, IqcReassessmentBasisV1 basis)
    {
        var snapshot = basis.Snapshot;
        if (snapshot.TaskId != task.Id || snapshot.SlotEntries.Count(e => e.Slot.EpisodeId == null) != task.BaseSlots.Length ||
            basis.Slots.Length == 0 || basis.Slots.DistinctBy(s => s.Id).Count() != basis.Slots.Length ||
            basis.Slots.Any(s => s.EpisodeId != null) ||
            snapshot.SlotEntries.DistinctBy(s => s.Slot.Id).Count() != snapshot.SlotEntries.Length)
            throw Invalid("IQC_REASSESSMENT_INCOMPLETE");
        var interrupted = task.Cycle != null && basis.IssuedTask != null;
        var inherited = task.Cycle?.Inherited().ToDictionary(e => e.Slot.Id);
        var failuresByBase = new Dictionary<Guid, List<IqcRetestFailureV1>>();
        var excluded = ExcludedRetests(task, basis, interrupted, inherited, failuresByBase);
        if (!interrupted) IqcPartitionV1.RequireComplete(snapshot);
        var targets = basis.Slots.ToDictionary(s => (s.MemberId, s.RequirementId, s.Point, s.Replicate));
        var assigned = new Dictionary<Guid, IqcNewSlotChoiceV1>();
        var old = new List<IqcOldSlotChoiceV1>();
        foreach (var entry in snapshot.SlotEntries)
        {
            var slot = entry.Slot;
            if (slot.MemberRange == null || slot.EpisodeId == null && !task.BaseSlots.Contains(slot))
                throw Invalid("IQC_RESULT_INCOMPLETE");
            // 未签发周期可能还有空槽。空槽没有旧测量可列，目标槽缺省为 NEW_MEASUREMENT。
            if (interrupted && inherited?.ContainsKey(slot.Id) != true &&
                entry.Head == null && entry.HeadRevision == 0 && entry.History.Length == 0 &&
                entry.CurrentReview == null && entry.Reviews.Length == 0) continue;
            var review = entry.CurrentReview;
            if (entry.Head is not { } measured || entry.Sample is not { } sample ||
                sample.Id == Guid.Empty || sample.MemberId != slot.MemberId ||
                sample.Point != slot.Point || sample.MemberEvidence != slot.MemberEvidence ||
                !MatchesSlotHistory(entry, inherited?.GetValueOrDefault(slot.Id)) ||
                measured.Original.SampleId != sample.Id ||
                measured.Reference.Owner != Protocol || !Evidence(measured.Reference) || review?.Id == Guid.Empty ||
                measured.Revision != entry.HeadRevision || review != null && (review.Measurement != measured.Reference ||
                    review.Disposition is not ("VERIFIED" or "RETURN")) ||
                entry.Reviews.LastOrDefault(r => r.Measurement == measured.Reference) != review ||
                entry.History.LastOrDefault()?.Reference != measured.Reference) throw Invalid("IQC_RESULT_INCOMPLETE");
            var retained = QualityEffectCoordinatesV1.Covers(basis.Context.CanonicalRanges, [slot.MemberRange]);
            if (interrupted && slot.EpisodeId != null)
            {
                old.Add(new(slot.Id, sample.Id, measured.Reference, review?.Id, measured.Evaluation,
                    "EXCLUDE", null, retained ? "INCOMPLETE_RETEST" : "VOID"));
                continue;
            }
            var pending = review?.Disposition != "VERIFIED" || measured.Evaluation is not ("PASS" or "FAIL");
            // 整组测量不作为新周期的复测，但已出现的失败必须随基础槽跨周期保留。
            var effective = failuresByBase.TryGetValue(slot.Id, out var additional)
                ? entry with { RetestFailures = [..entry.RetestFailures ?? [], ..additional] } : entry;
            var failed = IqcObservationStateV1.HasFailure(effective);
            if (pending && !interrupted) throw Invalid("IQC_RESULT_INCOMPLETE");
            if (pending && (!retained || !failed))
            {
                old.Add(new(slot.Id, sample.Id, measured.Reference, review?.Id, measured.Evaluation,
                    "EXCLUDE", null, retained ? "NOT_VERIFIED" : "VOID"));
                continue;
            }
            var action = pending ? "CARRY_PENDING" : "REUSE";
            var reason = retained ? "NOT_SELECTED" : "VOID";
            Guid? accepted = null;
            if (slot.EpisodeId == null && targets.TryGetValue((slot.MemberId, slot.RequirementId, slot.Point, slot.Replicate), out var target))
            {
                var prior = task.Program.Requirements.Single(r => r.RequirementId == slot.RequirementId);
                var next = basis.Program.Requirements.Single(r => r.RequirementId == target.RequirementId);
                if (!retained || target.MemberRange != slot.MemberRange || target.MemberEvidence != slot.MemberEvidence ||
                    prior.Method != measured.Original.Method || prior.Method != next.Method || prior.Standard != next.Standard ||
                    IqcEvidenceV1.Digest(prior) != IqcEvidenceV1.Digest(next)) throw Invalid("IQC_REUSE_METHOD_MISMATCH");
                if (basis.RequireNew.Contains(target.Id)) reason = "NEW_MEASUREMENT_REQUIRED";
                else
                {
                    if (!assigned.TryAdd(target.Id, new(target.Id, action, slot.Id)))
                        throw Invalid("IQC_REASSESSMENT_INCOMPLETE");
                    accepted = target.Id;
                    reason = pending ? review?.Disposition ?? "UNREVIEWED" : "SAME_MEMBER_METHOD_AND_STANDARD";
                }
            }
            if (retained && failed && accepted == null)
                throw Invalid("IQC_FAILED_OBSERVATION_REQUIRED");
            old.Add(new(slot.Id, sample.Id, measured.Reference, review?.Id, measured.Evaluation,
                accepted == null ? "EXCLUDE" : action, accepted, reason,
                accepted == null || pending ? null : SlotResult(task, effective),
                retained && failed ? PriorFailures(entry) : null, retained ? effective.RetestFailures : null));
        }
        var nextLines = basis.Slots.Select(s => assigned.GetValueOrDefault(s.Id)
            ?? new IqcNewSlotChoiceV1(s.Id, "NEW_MEASUREMENT", null)).ToArray();
        return new(old.ToArray(), nextLines, excluded);
    }

    // 旧槽号只在获批原件对应的历史前缀有效。后续更正必须写入本周期的槽。
    private static bool MatchesSlotHistory(IqcSlotEntryV1 entry, IqcSlotEntryV1? inherited)
    {
        var prefix = inherited?.History ?? [];
        if (entry.History.Length != entry.HeadRevision || entry.History.Length < prefix.Length ||
            inherited != null && (inherited.Slot != entry.Slot || inherited.Sample != entry.Sample) ||
            !(entry.RetestFailures ?? []).SequenceEqual(inherited?.RetestFailures ?? []) ||
            entry.Reviews.Any(r => !entry.History.Any(m => m.Reference == r.Measurement)) ||
            entry.Head?.SlotId != entry.History.LastOrDefault()?.SlotId) return false;
        for (var index = 0; index < entry.History.Length; index++)
        {
            var item = entry.History[index];
            var original = index < prefix.Length ? prefix[index] : null;
            if (item.SlotId != (original?.SlotId ?? entry.Slot.Id) || item.Original.SlotId != item.SlotId ||
                item.Original.SampleId != entry.Sample?.Id || original != null && item.Reference != original.Reference ||
                item.Revision != index + 1 || item.Previous != (index == 0 ? null : entry.History[index - 1].Reference) ||
                item.Evaluation == "FAIL" && !IqcObservationStateV1.MatchesReference(item))
                return false;
        }
        return true;
    }

    private static IqcExcludedRetestV1[]? ExcludedRetests(IqcFrozenTaskV1 task, IqcReassessmentBasisV1 basis,
        bool interrupted, Dictionary<Guid, IqcSlotEntryV1>? inherited,
        Dictionary<Guid, List<IqcRetestFailureV1>> failuresByBase)
    {
        var snapshot = basis.Snapshot;
        var entries = snapshot.SlotEntries;
        if (snapshot.Episodes.Length == 0 && snapshot.Rulings.Length == 0 && entries.All(e => e.Slot.EpisodeId == null))
            return null;
        var excluded = new List<IqcExcludedRetestV1>();
        var byId = entries.ToDictionary(e => e.Slot.Id);
        var episodes = new HashSet<Guid>();
        var counts = new Dictionary<Guid, int>();
        var children = entries.Where(e => e.Slot.EpisodeId != null).ToLookup(e => e.Slot.EpisodeId!.Value);
        var rulings = snapshot.Rulings.ToLookup(r => r.EpisodeId);
        IqcSlotV1? retained = null;
        foreach (var episode in snapshot.Episodes)
        {
            var parent = byId.GetValueOrDefault(episode.BaseSlotId);
            var slot = parent?.Slot;
            var group = children[episode.Id].OrderBy(e => e.Slot.Replicate).ToArray();
            if (episode.Id == Guid.Empty || !episodes.Add(episode.Id) || parent == null ||
                slot is not { EpisodeId: null, MemberRange: { } range } || !task.BaseSlots.Contains(slot) ||
                !QualityEffectCoordinatesV1.Covers(task.Context.CanonicalRanges, [range]) ||
                task.Program.Requirements.SingleOrDefault(r => r.RequirementId == slot.RequirementId)?.Retest != episode.Rule ||
                !Evidence(episode.Approval) || !Evidence(episode.OriginalHead) ||
                !parent.History.Any(m => m.Reference == episode.OriginalHead) ||
                group.Length != episode.Rule.Observations || !group.Select(e => e.Slot.Id).SequenceEqual(episode.SlotIds))
                throw Incomplete(slot ?? group.FirstOrDefault()?.Slot);
            counts[slot.Id] = counts.GetValueOrDefault(slot.Id) + 1;
            if (counts[slot.Id] > episode.Rule.MaxEpisodes) throw Incomplete(slot);
            // 与 CreateEpisode 的原槽复制规则逐字段对齐。每个复测槽只允许改变编号、组号及重复序号。
            for (var index = 0; index < group.Length; index++)
            {
                var expected = slot with { Id = episode.SlotIds[index], EpisodeId = episode.Id, Replicate = index + 1 };
                if (expected.Id == Guid.Empty || group[index].Slot != expected ||
                    group[index].Sample != null && group[index].Sample != parent.Sample)
                    throw Incomplete(slot);
            }
            var intersects = QualityEffectCoordinatesV1.Intersects(basis.Context.CanonicalRanges, [range]);
            if (interrupted)
            {
                var approvals = rulings[episode.Id].Select(r => r.Approval).ToArray();
                excluded.Add(new(episode.Id, slot.Id, episode.OriginalHead, episode.Approval, episode.SlotIds,
                    intersects ? "INCOMPLETE_RETEST" : "VOID", approvals.Length == 0 ? null : approvals));
            }
            // 归属已经核实。整件作废无需补测、复核或重做裁决，裁决仍留在原快照中。
            if (!intersects) continue;
            var verified = true;
            foreach (var entry in group.Append(parent))
            {
                var review = entry.CurrentReview;
                if (entry.Sample == null || !MatchesSlotHistory(entry, inherited?.GetValueOrDefault(entry.Slot.Id)) ||
                    entry.Head == null && (entry.History.Length != 0 || entry.Reviews.Length != 0 || review != null) ||
                    review != null && (review.Id == Guid.Empty || review.Measurement != entry.Head?.Reference) ||
                    entry.Reviews.LastOrDefault(r => r.Measurement == entry.Head?.Reference) != review)
                    throw Incomplete(slot);
                verified &= entry.Head != null && review?.Disposition == "VERIFIED";
            }
            var ruling = parent.Head?.Reference == episode.OriginalHead
                ? rulings[episode.Id].LastOrDefault(r => IqcObservationStateV1.RulingCovers(episode, r, entries)) : null;
            if (ruling == null && !interrupted ||
                ruling != null && (!verified || ruling.Outcome is not ("ACCEPTABLE" or "UNACCEPTABLE") || !Evidence(ruling.Approval)))
                throw Incomplete(slot);
            if (ruling != null || !QualityEffectCoordinatesV1.Covers(basis.Context.CanonicalRanges, [range]))
            {
                retained ??= slot;
                continue;
            }
            foreach (var child in group)
            foreach (var measurement in child.History.Where(m => m.Evaluation == "FAIL"))
            {
                var failure = Failure(child, measurement);
                if (!failuresByBase.TryGetValue(slot.Id, out var list)) failuresByBase.Add(slot.Id, list = []);
                list.Add(new(task.Id, episode.Id, child.Slot.Id, measurement.Reference, failure.Review,
                    failure.ReviewDisposition ?? "VERIFIED"));
            }
        }
        foreach (var group in children)
            if (!episodes.Contains(group.Key)) throw Incomplete(group.First().Slot);
        foreach (var ruling in snapshot.Rulings)
            if (!episodes.Contains(ruling.EpisodeId)) throw Incomplete(null);
        if (retained != null)
            throw new IqcRetestIssueV1(retained.MemberId,
                $"成员 {retained.MemberId} 的复测组仍在有效范围内，清单无法沿用整组裁决。请联系质量负责人隔离该批次，并提交复测裁决和范围更正记录申请专项处理。")
                .Reject("IQC_RETEST_REUSE_UNSUPPORTED");
        return excluded.Count == 0 ? null : excluded.ToArray();

        static OrderPriceCorrectionException Incomplete(IqcSlotV1? slot) =>
            new IqcRetestIssueV1(slot?.MemberId, (slot == null ? "无法定位成员，" : $"成员 {slot.MemberId} 的") +
                "复测组归属、原坐标或裁决证据不完整。请联系质量负责人隔离该批次，并将任务号和复测组凭据交给数据管理员核查。")
                .Reject("IQC_RETEST_INCOMPLETE");
    }

    private static string SlotResult(IqcFrozenTaskV1 task, IqcSlotEntryV1 entry)
    {
        if (IqcObservationStateV1.HasRetestFailure(entry)) return "FAIL";
        if (entry.History.Length == 1) return entry.Head!.Evaluation;
        if (task.Cycle?.Inherited().Any(s => s.Slot.Id == entry.Slot.Id) == true)
            return IqcObservationStateV1.HasFailure(entry) ? "FAIL" : entry.Head!.Evaluation;
        // 将有更正的槽单独交给原观察内核，避免用全任务的 FAIL 推断单槽，或另写历史判定。
        var observations = new IqcObservationStateV1(task with { BaseSlots = [entry.Slot] },
            [new(Sample: entry.Sample), new(MeasurementBatch: entry.History),
                ..entry.Reviews.Select(r => new IqcObservationEventV1(Review: r))]);
        return observations.Snapshot().State switch
        {
            "REVIEWED" => "PASS",
            "FAIL" => "FAIL",
            _ => throw Invalid("IQC_RESULT_INCOMPLETE")
        };
    }

    private static IqcPriorFailureV1[]? PriorFailures(IqcSlotEntryV1 entry)
    {
        // 当前头已在行上。每个旧 FAIL 另列准确版本及其最后一次复核，不得借用当前头的复核。
        var failures = entry.History.SkipLast(1).Where(m => m.Evaluation == "FAIL").Select(m => Failure(entry, m)).ToArray();
        return failures.Length == 0 ? null : failures;
    }

    private static IqcPriorFailureV1 Failure(IqcSlotEntryV1 entry, IqcMeasurementV1 prior)
    {
        var review = entry.Reviews.LastOrDefault(r => r.Measurement == prior.Reference);
        if (review?.Id == Guid.Empty || review != null && review.Disposition is not ("VERIFIED" or "RETURN"))
            throw Invalid("IQC_FAILED_REVIEW_REQUIRED");
        return new(prior.Reference, review?.Id, review?.Disposition == "VERIFIED" ? null : review?.Disposition ?? "UNREVIEWED");
    }
}
