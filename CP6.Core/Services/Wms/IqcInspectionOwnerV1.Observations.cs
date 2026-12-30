using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    public Task<IqcTaskReceiptV1> SampleAsync(Guid key, Guid task, string? tag, IqcSamplingV1 input, CancellationToken ct) =>
        Change(key, task, tag, "SAMPLE", input, "edit", (original, state) =>
        {
            var entry = state.Slot(input.SlotId);
            var rule = state.Rule(entry.Slot);
            CheckTime(input.TakenAt);
            CheckReferences([input.Scan, input.Location, entry.Slot.MemberEvidence]);
            if (input.Seal?.Length > 160) throw Invalid("IQC_SAMPLE_INVALID", 400);
            return One(Request(original, "SAMPLE", rule.Method, input.TakenAt, [input.Scan, input.Location, entry.Slot.MemberEvidence],
                    null, new { entry.Slot, input }),
                (current, actor, _) => current.TakeSample(current.Slot(input.SlotId), input, actor));
        }, ct);

    public Task<IqcTaskReceiptV1> MeasureAsync(Guid key, Guid task, string? tag, IqcMeasurementInputV1 input, CancellationToken ct) =>
        Change(key, task, tag, "MEASURE", input, "edit", (original, state) =>
            One(PlanMeasurement(original, state, input),
                (current, actor, cut) => current.Measure(current.Slot(input.SlotId), input, actor, Required(cut))), ct);

    public Task<IqcTaskReceiptV1> MeasureBatchAsync(Guid key, Guid task, string? tag, IqcMeasurementBatchV1 input, CancellationToken ct) =>
        Change(key, task, tag, "MEASURE_BATCH", input, "edit", (original, state) =>
        {
            if (input.Items is not { Length: > 0 and <= 200 } || input.Items.Any(i => i == null) ||
                input.Items.Select(i => i.SlotId).Distinct().Count() != input.Items.Length)
                throw Invalid("IQC_MEASUREMENT_BATCH_INVALID", 400);
            var commands = input.Items.OrderBy(i => i.Method?.Owner, StringComparer.Ordinal)
                .ThenBy(i => i.Method?.Id).ThenBy(i => i.SlotId).ToArray();
            var proofs = commands.Select(i => PlanMeasurement(original, state, i)).ToArray();
            return new ChangePlan(proofs, (current, actor, cuts) => new(MeasurementBatch: commands.Select((i, index) =>
                current.Measure(current.Slot(i.SlotId), i, actor, cuts[index]).Measurement!).ToArray()));
        }, ct);

    private static IqcProfessionalRequestV1 PlanMeasurement(IqcFrozenTaskV1 original, IqcObservationStateV1 state, IqcMeasurementInputV1 input)
    {
        var entry = state.Slot(input.SlotId);
        if (entry.Sample?.Id != input.SampleId || input.SampleId == Guid.Empty) throw Hidden();
        if (input.Previous != null && entry.History.All(m => m.Reference != input.Previous)) throw Hidden();
        CheckTime(input.ObservedAt);
        if (input.Conditions == null || input.Conditions.Length > 100 || input.Value is not { Length: > 0 and <= 160 }
            || input.Reason?.Length > 2000 || input.ValueKind == "NOT_OBSERVED" && string.IsNullOrWhiteSpace(input.Reason))
            throw Invalid("IQC_MEASUREMENT_INVALID", 400);
        CheckReferences([input.Method, input.Equipment, input.Scan]);
        var evidence = MeasurementEvidence(input).Append(entry.Sample.MemberEvidence).Append(entry.Sample.Scan).ToArray();
        CheckReferences(evidence);
        return Request(original, "MEASURE", input.Method, input.ObservedAt, evidence, null, new { entry.Slot, entry.Sample, input });
    }

    public Task<IqcTaskReceiptV1> ReviewAsync(Guid key, Guid task, string? tag, IqcReviewInputV1 input, CancellationToken ct) =>
        Change(key, task, tag, "REVIEW", input, "judge", (original, state) =>
        {
            var entry = state.Slot(input.SlotId);
            if (entry.Head is not { } measured || !entry.History.Any(m => m.Reference == input.Measurement)) throw Hidden();
            if (input.Reason?.Length > 2000) throw Invalid("IQC_REVIEW_INVALID", 400);
            var evidence = MeasurementEvidence(measured.Original).Append(measured.Qualification).ToArray();
            return One(Request(original, "REVIEW", measured.Original.Method, measured.Original.ObservedAt, evidence,
                    null, new { entry.Slot, measured, input }),
                (current, actor, cut) => current.Review(current.Slot(input.SlotId), input, actor, Required(cut)));
        }, ct);

    public Task<IqcTaskReceiptV1> SubmitAsync(Guid key, Guid task, string? tag, IqcSubmitInputV1 input, CancellationToken ct) =>
        Change(key, task, tag, "SUBMIT", input, "edit", (original, state) =>
        {
            var snapshot = state.RequireSnapshot(input.ObservationSnapshotRef);
            var evidence = VerifiedEvidence(snapshot);
            var verification = evidence.Length != 0
                ? Request(original, "SUBMIT", null, null, evidence, null, new { snapshot.Digest }) : null;
            return One(verification, (current, _, cut) =>
            {
                if (verification != null && !Required(cut).EvaluationUsable) throw Invalid("IQC_QUALIFICATION_CHANGED", 409);
                return new(Submission: current.RequireSnapshot(input.ObservationSnapshotRef));
            });
        }, ct);

    public Task<IqcTaskReceiptV1> ActivateEpisodeAsync(Guid key, Guid task, string? tag, IqcEpisodeInputV1 input, CancellationToken ct) =>
        Change(key, task, tag, "EPISODE", input, "judge", (original, state) =>
        {
            var entry = state.Slot(input.SlotId);
            var rule = state.Rule(entry.Slot);
            if (rule.Retest == null || entry.Head == null) throw Invalid("IQC_RETEST_NOT_AUTHORIZED");
            CheckReferences([input.Approval]);
            var snapshot = state.RequireSnapshot(input.ObservationSnapshotRef);
            return One(Request(original, "EPISODE", rule.Method, null, [rule.Retest.Reference, entry.Head.Reference],
                    input.Approval, new { entry.Slot, entry.Head.Reference, rule.Retest, snapshot.Digest }),
                (current, actor, cut) => current.CreateEpisode(input, current.Slot(input.SlotId), actor, Required(cut)));
        }, ct);

    public Task<IqcTaskReceiptV1> RuleEpisodeAsync(Guid key, Guid task, string? tag, IqcRulingInputV1 input, CancellationToken ct) =>
        Change(key, task, tag, "RULING", input, "judge", (original, state) =>
        {
            var episode = state.Episodes.SingleOrDefault(e => e.Id == input.EpisodeId) ?? throw Hidden();
            CheckReferences([input.Approval]);
            if (input.InvalidityProof != null) CheckReferences([input.InvalidityProof]);
            var snapshot = state.RequireSnapshot(input.ObservationSnapshotRef);
            var evidence = new[] { episode.OriginalHead, episode.Rule.Reference, episode.Approval, input.InvalidityProof }
                .OfType<EngineeringSourceRefV1>().ToArray();
            return One(Request(original, "RULING", state.Rule(state.Slot(episode.BaseSlotId).Slot).Method,
                    null, evidence, input.Approval, new { episode, snapshot.Digest, input.InvalidityProof }),
                (current, actor, cut) => current.RuleEpisode(input, episode, actor, Required(cut)));
        }, ct);

    private sealed record ChangePlan(IqcProfessionalRequestV1[] Evidence,
        Func<IqcObservationStateV1, Guid, IReadOnlyList<IqcProfessionalCutV1>, IqcObservationEventV1> Apply);

    private static ChangePlan One(IqcProfessionalRequestV1? evidence,
        Func<IqcObservationStateV1, Guid, IqcProfessionalCutV1?, IqcObservationEventV1> apply) =>
        new(evidence == null ? [] : [evidence], (state, actor, cuts) => apply(state, actor, cuts.SingleOrDefault()));

    private Task<IqcTaskReceiptV1> Change<T>(Guid key, Guid taskId, string? tag, string action, T input, string permission,
        Func<IqcFrozenTaskV1, IqcObservationStateV1, ChangePlan> plan, CancellationToken ct) =>
        Execute(key, action, input, taskId, tag, permission, async (reader, gate, lease, bytes, token) =>
        {
            var locator = TaskFrom(await Store.TaskAsync(taskId, token) ?? throw Hidden());
            var observed = await Store.Read(locator, token);
            RequireTaskScope(gate, locator, observed.Assignee);
            var held = await HoldTaskSource(reader, lease, locator, action, token);
            if (held != null) await EngineeringBaselineSourceFenceV1.Begin(db, token);
            _ = await View(reader, locator, observed, token);
            if (action == "START" && observed.Assignee is { } assignee && assignee != reader.ActorId)
                throw Hidden();
            if (action is not ("ASSIGN" or "START" or "CANCEL"))
            {
                if (observed.ExecutionState is not ("IN_PROGRESS" or "AWAITING_REVIEW"))
                    throw Invalid("IQC_TASK_NOT_EXECUTING", 409);
                if (action is ("SAMPLE" or "MEASURE" or "MEASURE_BATCH" or "SUBMIT") && observed.Assignee != reader.ActorId)
                    throw Hidden();
            }
            var proposed = plan(locator, observed);
            IqcObservationProgramV1? program = null;
            var evidence = new List<IqcProfessionalCutV1>();
            async Task Qualify(CancellationToken t)
            {
                foreach (var request in proposed.Evidence) evidence.Add(await HoldAction(reader, request, t));
            }
            var writer = action is not ("ASSIGN" or "START" or "SUBMIT");
            var context = held == null ? await HoldCycle(reader, gate, lease, locator, action, writer, Qualify, token)
                : await Enlist(reader, held, false, async (policy, t) =>
            {
                if (policy.Mode == "REQUIRED")
                {
                    program = await HoldProgram(reader, held, policy, t);
                    await Qualify(t);
                }
            }, token, familyWriter: writer);
            await Store.HoldTask(locator.Part, token);
            var task = TaskFrom(await Store.TaskAsync(taskId, token) ?? throw Hidden());
            var current = await Store.Read(task, token);
            RequireTaskScope(gate, task, current.Assignee);
            if (held != null) await RequireTaskCurrent(reader, gate, task, observed, held, context, program, token);
            if (current.Revision != observed.Revision || tag != Tag(task, current))
                throw Invalid("IQC_TASK_HEAD_CHANGED", 412);
            var effect = proposed.Apply(current, reader.ActorId, evidence);
            if (action == "SUBMIT" && task.Cycle != null) IqcPartitionV1.RequireComplete(current.Snapshot());
            if (effect != new IqcObservationEventV1())
            {
                await Store.Append(taskId, reader.ActorId, key, action == "MEASURE_BATCH" ? "MEASURE" : action,
                    current.Revision + 1, effect, token);
                current = current.Append(effect);
                if (action is not ("ASSIGN" or "START" or "SUBMIT"))
                    await ReopenAfterChange(reader, context, task, current, action, key, token);
                if (effect.Transition is { } transition)
                    return await Save(key, action, reader, bytes, task, current, transition.State, token);
            }
            return await Save(key, action, reader, bytes, task, current, "COMMITTED", token);
        }, ct);

    private async Task<IqcProfessionalCutV1> HoldAction(OperationsAccessV1 reader, IqcProfessionalRequestV1 request,
        CancellationToken ct)
    {
        var provider = professional ?? throw Invalid("IQC_PROFESSIONAL_SOURCE_NOT_READY", 503);
        var original = await Read(ct);
        reader.AtCommit(async t =>
        {
            if (await Read(t) != original) throw Invalid("IQC_PROFESSIONAL_EVIDENCE_CHANGED", 409);
        });
        return original;

        async Task<IqcProfessionalCutV1> Read(CancellationToken token)
        {
            var cut = await provider.HoldActionAsync(db, reader.ActorId, scope.EnvironmentId, request, token);
            if (cut == null || cut.Tenant != db.CurrentTenantId || cut.Environment != scope.EnvironmentId ||
                cut.Actor != reader.ActorId || cut.InputDigest != request.InputDigest || !Evidence(cut.Authority) ||
                !ReferenceEquals(cut.Transaction, db.Database.CurrentTransaction))
                throw Hidden();
            return cut;
        }
    }

    private static IqcProfessionalCutV1 Required(IqcProfessionalCutV1? cut) =>
        cut ?? throw Invalid("IQC_PROFESSIONAL_EVIDENCE_CHANGED", 409);

    private static IqcProfessionalRequestV1 Request<T>(IqcFrozenTaskV1 task, string kind, EngineeringSourceRefV1? method,
        DateTimeOffset? time, EngineeringSourceRefV1[] evidence, EngineeringSourceRefV1? approval, T body,
        Guid? qualificationSubject = null) =>
        new(kind, task.Id, task.Source, task.Program.Reference, method, time, evidence, approval,
            IqcEvidenceV1.Digest(new { kind, task.Id, task.Source, task.Program.Reference, method, time, evidence, approval, body, qualificationSubject }),
            qualificationSubject);

    private static IEnumerable<EngineeringSourceRefV1> MeasurementEvidence(IqcMeasurementInputV1 input) =>
        new[] { input.Equipment, input.Method, input.Scan, input.Conversion }.OfType<EngineeringSourceRefV1>().Concat(input.Conditions);

    private static EngineeringSourceRefV1[] VerifiedEvidence(IqcObservationSnapshotV1 snapshot) =>
        snapshot.SlotEntries.Where(s => s.CurrentReview?.Disposition == "VERIFIED" && s.Head != null)
            .SelectMany(s => MeasurementEvidence(s.Head!.Original).Append(s.Head.Qualification)
                .Append(s.CurrentReview!.Qualification)).Distinct().ToArray();

    private static void CheckReferences(IEnumerable<EngineeringSourceRefV1> references)
    {
        if (references.Any(r => !Evidence(r))) throw Invalid("IQC_EVIDENCE_REFERENCE_INVALID", 400);
    }

    private static void CheckTime(DateTimeOffset time)
    {
        if (time == default || time > DateTimeOffset.UtcNow) throw Invalid("IQC_OBSERVATION_TIME_INVALID", 400);
    }
}
