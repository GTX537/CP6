using System.Globalization;
using System.Text.RegularExpressions;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.QualityPolicyRules;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;

namespace CP6.Core.Services.Wms;

internal sealed class IqcObservationStateV1(IqcFrozenTaskV1 task, IReadOnlyList<IqcObservationEventV1> events)
{
    internal long Revision => events.Count + 1L;
    internal long ObservationRevision => events.Count(e => e.Submission == null && e.Transition == null) + 1L;
    internal IqcObservationSnapshotV1? Submission => events.LastOrDefault(e => e.Submission != null)?.Submission;
    internal IqcTaskTransitionV1[] Transitions => events.Select(e => e.Transition).OfType<IqcTaskTransitionV1>().ToArray();
    internal Guid? Assignee => Transitions.LastOrDefault()?.Assignee;
    internal string ExecutionState
    {
        get
        {
            var state = Transitions.LastOrDefault()?.State ?? "CREATED";
            return state == "IN_PROGRESS" && Submission?.Revision == ObservationRevision ? "AWAITING_REVIEW" : state;
        }
    }
    internal IqcEpisodeV1[] Episodes => events.Select(e => e.Episode).OfType<IqcEpisodeV1>().ToArray();
    internal IqcObservationStateV1 Append(IqcObservationEventV1 change) => new(task, [..events, change]);

    internal IqcSlotEntryV1 Slot(Guid id) => Entries().SingleOrDefault(s => s.Slot.Id == id) ?? throw Hidden();

    internal IqcRequirementProgramV1 Rule(IqcSlotV1 slot) =>
        task.Program.Requirements.Single(r => r.RequirementId == slot.RequirementId);

    internal static IqcSlotV1[] CreateSlots(IqcObservationProgramV1 program, QualityPolicyResolutionV1 policy,
        QualityTaskContextV1 context)
    {
        if (!Evidence(program.Reference) || program.Plan != policy.Plan || program.Requirements is not { Length: > 0 }
            || policy.Sampling is not { Length: > 0 } || program.Requirements.Length != policy.Sampling.Length
            || program.Requirements.Select(r => r.RequirementId).Distinct(StringComparer.Ordinal).Count() != program.Requirements.Length)
            throw Invalid("IQC_OBSERVATION_PROGRAM_UNPROVEN");
        var slots = new List<IqcSlotV1>();
        foreach (var instruction in policy.Sampling)
        {
            var rule = program.Requirements.SingleOrDefault(r => r.RequirementId == instruction.RequirementId);
            var planned = policy.Instructions.SingleOrDefault(r => r.RequirementId == instruction.RequirementId);
            if (rule == null || planned == null || !Evidence(rule.Method) || !Evidence(rule.Standard) ||
                rule.Standard != planned.StandardDocument || planned.Method != null && rule.Method != planned.Method ||
                rule.Points is not { Length: > 0 } || rule.Points.Any(string.IsNullOrWhiteSpace) ||
                rule.Points.Distinct(StringComparer.Ordinal).Count() != rule.Points.Length || rule.Replicates is < 1 or > 200 ||
                rule.ValueKind is not ("NUMERIC_INTERVAL" or "EXACT_NUMERIC" or "CATEGORICAL_SET") ||
                !ValidEvaluationRule(rule) ||
                rule.Retest is { } retest && (!Evidence(retest.Reference) || retest.Observations is < 1 or > 200 ||
                    retest.MaxEpisodes < 1 || retest.Kind is not ("ALL_OBSERVATIONS_PASS" or "ALL_NEW_PASS_WITH_APPROVED_RETEST" or "REPLACE_PROVEN_INVALID")))
                throw Invalid("IQC_OBSERVATION_PROGRAM_UNPROVEN");
            var points = instruction.Kind == "MEASUREMENT_POINTS"
                ? ContinuousPoints(instruction, rule, context) : SelectedPoints(instruction, rule);
            foreach (var point in points)
                for (var replicate = 1; replicate <= rule.Replicates; replicate++)
                    slots.Add(new(Guid.NewGuid(), point.MemberId, point.Evidence, rule.RequirementId, point.Point, null, replicate, point.CanonicalRange));
        }
        return slots.ToArray();
    }

    private static IEnumerable<IqcApprovedPointV1> SelectedPoints(QualitySamplingInstructionV1 instruction, IqcRequirementProgramV1 rule)
    {
        if (instruction.Kind is not ("FULL_COUNT" or "COUNT_TABLE") || instruction.Members.LongLength != instruction.RequiredCount ||
            instruction.Members.Length == 0 || rule.ApprovedPoints != null || rule.PointTemplate != null)
            throw Invalid("IQC_SAMPLING_POPULATION_UNPROVEN");
        return instruction.Members.SelectMany(member => rule.Points.Select(point =>
            new IqcApprovedPointV1(member.MemberId, point, member.Range, member.Evidence)));
    }

    private static IqcApprovedPointV1[] ContinuousPoints(QualitySamplingInstructionV1 instruction, IqcRequirementProgramV1 rule,
        QualityTaskContextV1 context)
    {
        if (!Evidence(rule.PointTemplate) || rule.PointTemplate != instruction.PointTemplate ||
            rule.ApprovedPoints is not { Length: > 0 } points ||
            points.Select(p => (p.MemberId, p.Point)).Distinct().Count() != points.Length ||
            !points.Select(p => p.Point).ToHashSet(StringComparer.Ordinal).SetEquals(rule.Points) ||
            points.Any(p => string.IsNullOrWhiteSpace(p.MemberId) || !Evidence(p.Evidence) || p.CanonicalRange == null ||
                !Covers(context.CanonicalRanges, [p.CanonicalRange])))
            throw Invalid("IQC_POINT_TEMPLATE_UNPROVEN");
        return points;
    }

    private static bool ValidEvaluationRule(IqcRequirementProgramV1 rule)
    {
        if (rule.ValueKind == "CATEGORICAL_SET")
            return rule.Unit == null && rule.ObservationCodes is { Length: > 0 } &&
                rule.ObservationCodes.All(c => !string.IsNullOrWhiteSpace(c)) &&
                rule.ObservationCodes.Distinct(StringComparer.Ordinal).Count() == rule.ObservationCodes.Length &&
                rule.AcceptCodes is { Length: > 0 } && rule.AcceptCodes.All(c => rule.ObservationCodes.Contains(c, StringComparer.Ordinal));
        if (rule.Unit == null || rule.Lower == null && rule.Upper == null) return false;
        var lower = Number(rule.Lower, out var low);
        var upper = Number(rule.Upper, out var high);
        if (rule.Lower != null && !lower || rule.Upper != null && !upper) return false;
        if (rule.ValueKind == "EXACT_NUMERIC")
            return lower && upper && low == high && rule.LowerInclusive && rule.UpperInclusive;
        return !lower || !upper || low < high || low == high && rule.LowerInclusive && rule.UpperInclusive;
    }

    internal IqcObservationEventV1 TakeSample(IqcSlotEntryV1 entry, IqcSamplingV1 input, Guid actor)
    {
        if (entry.Sample is { } saved)
        {
            if (saved.TakenAt == input.TakenAt && saved.Collector == actor && saved.Scan == input.Scan &&
                saved.Location == input.Location && saved.Seal == input.Seal) return new();
            throw Invalid("IQC_SAMPLE_ALREADY_TAKEN", 409);
        }
        var slot = entry.Slot;
        return new(Sample: new(Guid.NewGuid(), slot.MemberId, slot.Point, actor, input.TakenAt,
            slot.MemberEvidence, input.Scan, input.Location, input.Seal));
    }

    internal IqcObservationEventV1 Measure(IqcSlotEntryV1 entry, IqcMeasurementInputV1 input, Guid actor,
        IqcProfessionalCutV1 cut)
    {
        if (entry.Sample == null || entry.Sample.Id != input.SampleId) throw Hidden();
        var existing = entry.Head;
        if (input.MeasurementId == null && existing != null) throw Invalid("SLOT_ALREADY_OBSERVED", 409);
        if (existing == null && (input.MeasurementId != null || input.Previous != null) ||
            existing != null && (input.MeasurementId != existing.Reference.Id || input.Previous != existing.Reference ||
                string.IsNullOrWhiteSpace(input.Reason)) || entry.HeadRevision != input.ExpectedSlotRevision)
            throw Invalid("IQC_SLOT_HEAD_CHANGED", 409);
        var rule = Rule(entry.Slot);
        if (input.Method != rule.Method || input.ObservedAt < entry.Sample.TakenAt)
            throw Invalid("IQC_METHOD_OR_TIME_MISMATCH");
        var (status, normalized, unit) = Evaluate(rule, input, cut);
        var id = existing?.Reference.Id ?? Guid.NewGuid();
        var revision = entry.HeadRevision + 1;
        var basisDigest = IqcEvidenceV1.Digest(new { task.Id, slot = entry.Slot, sample = entry.Sample, input.Method,
            input.Equipment, input.Scan, input.Conditions, input.Conversion, input.ObservedAt, cut.Authority, cut.InputDigest });
        var reference = MeasurementReference(id, revision, actor, input, status, normalized, unit, basisDigest);
        return new(Measurement: new(reference, entry.Slot.Id, revision, actor, input, status, normalized, unit,
            existing?.Reference, cut.Authority, basisDigest));
    }

    private static EngineeringSourceRefV1 MeasurementReference(Guid id, long revision, Guid actor,
        IqcMeasurementInputV1 input, string status, string? normalized, UomProfileRefV1? unit, string basisDigest) =>
        new(IqcInspectionOwnerV1.Protocol, id, revision.ToString(CultureInfo.InvariantCulture),
            IqcEvidenceV1.Digest(new { id, revision, actor, input, status, normalized, unit, basisDigest }));

    internal static bool MatchesReference(IqcMeasurementV1 item) => Evidence(item.Reference) &&
        item.Reference == MeasurementReference(item.Reference.Id, item.Revision, item.Author, item.Original,
            item.Evaluation, item.NormalizedValue, item.NormalizedUnit, item.BasisDigest);

    private static (string State, string? Normalized, UomProfileRefV1? Unit) Evaluate(IqcRequirementProgramV1 rule,
        IqcMeasurementInputV1 input, IqcProfessionalCutV1 cut)
    {
        if (!cut.EvaluationUsable || input.ValueKind == "NOT_OBSERVED") return ("UNKNOWN", null, null);
        if (rule.ValueKind == "CATEGORICAL_SET")
        {
            if (input.ValueKind != "CATEGORICAL" || input.Unit != null || !rule.ObservationCodes.Contains(input.Value, StringComparer.Ordinal))
                throw Invalid("IQC_OBSERVATION_CODE_INVALID");
            return (rule.AcceptCodes.Contains(input.Value, StringComparer.Ordinal) ? "PASS" : "FAIL", input.Value, null);
        }
        if (input.ValueKind != "NUMERIC" || !Number(input.Value, out _)) throw Invalid("IQC_MEASUREMENT_NUMBER_INVALID");
        var value = input.Unit != null && input.Unit == rule.Unit ? input.Value
            : input.Conversion != null && cut.NormalizedUnit == rule.Unit ? cut.NormalizedValue : null;
        if (!Number(value, out var number) || rule.Unit == null) return ("UNKNOWN", null, null);
        var low = rule.Lower == null || Number(rule.Lower, out var minimum) &&
            (number > minimum || rule.LowerInclusive && number == minimum);
        var high = rule.Upper == null || Number(rule.Upper, out var maximum) &&
            (number < maximum || rule.UpperInclusive && number == maximum);
        return (low && high ? "PASS" : "FAIL", value, rule.Unit);
    }

    private static bool Number(string? value, out decimal number)
    {
        number = 0;
        if (value is not { Length: > 0 and <= 27 } || !Regex.IsMatch(value, @"^-?(0|[1-9][0-9]*)(\.[0-9]+)?$",
                RegexOptions.CultureInvariant | RegexOptions.NonBacktracking) ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out number))
            return false;
        return value[0] != '-' || number != 0;
    }

    internal IqcObservationEventV1 Review(IqcSlotEntryV1 entry, IqcReviewInputV1 input, Guid actor,
        IqcProfessionalCutV1 cut)
    {
        if (entry.Head is not { } measured || measured.Reference != input.Measurement) throw Hidden();
        if (measured.Author == actor || entry.Sample?.Collector == actor) throw Invalid("SEGREGATION_VIOLATION");
        if (input.Disposition is not ("VERIFIED" or "RETURN") || string.IsNullOrWhiteSpace(input.Reason))
            throw Invalid("IQC_REVIEW_INVALID");
        if (input.Disposition == "VERIFIED" && (!cut.EvaluationUsable || measured.Evaluation == "UNKNOWN" ||
            measured.Qualification != cut.Authority)) throw Invalid("IQC_QUALIFICATION_CHANGED", 409);
        return new(Review: new(Guid.NewGuid(), actor, measured.Reference, input.Disposition, input.Reason, cut.Authority));
    }

    internal IqcObservationEventV1 CreateEpisode(IqcEpisodeInputV1 input, IqcSlotEntryV1 entry, Guid actor,
        IqcProfessionalCutV1 cut)
    {
        RequireSnapshot(input.ObservationSnapshotRef);
        var baseSlot = entry.Slot;
        var rule = Rule(baseSlot).Retest;
        if (baseSlot.EpisodeId != null || entry.Head is not { } original || rule == null ||
            Episodes.Count(e => e.BaseSlotId == baseSlot.Id) >= rule.MaxEpisodes)
            throw Invalid("IQC_RETEST_NOT_AUTHORIZED");
        RequireIndependentApproval(actor, cut);
        var id = Guid.NewGuid();
        var slots = Enumerable.Range(1, rule.Observations).Select(i =>
            baseSlot with { Id = Guid.NewGuid(), EpisodeId = id, Replicate = i }).ToArray();
        return new(Episode: new(id, baseSlot.Id, actor, cut.InputDigest, input.Approval, rule, original.Reference,
            slots.Select(s => s.Id).ToArray()), Slots: slots);
    }

    internal IqcObservationEventV1 RuleEpisode(IqcRulingInputV1 input, IqcEpisodeV1 episode, Guid actor,
        IqcProfessionalCutV1 cut)
    {
        RequireSnapshot(input.ObservationSnapshotRef);
        RequireIndependentApproval(actor, cut);
        var group = Entries().Where(s => s.Slot.Id == episode.BaseSlotId || s.Slot.EpisodeId == episode.Id).ToArray();
        var original = group.Single(s => s.Slot.Id == episode.BaseSlotId);
        if (original.Head?.Reference != episode.OriginalHead ||
            group.Length != episode.SlotIds.Length + 1 || group.Any(s => s.Head == null || s.CurrentReview?.Disposition != "VERIFIED"))
            throw Invalid("IQC_RETEST_INCOMPLETE", 409);
        if (group.Any(s => s.Head!.Author == actor || s.Sample?.Collector == actor))
            throw Invalid("SEGREGATION_VIOLATION");
        var passes = !HasRetestFailure(original) &&
            group.Where(s => s.Slot.EpisodeId != null).All(s => s.Head!.Evaluation == "PASS");
        var accepted = episode.Rule.Kind switch
        {
            "ALL_OBSERVATIONS_PASS" => passes && group.All(s => s.History.All(m => m.Evaluation == "PASS")),
            "ALL_NEW_PASS_WITH_APPROVED_RETEST" => passes && group.Where(s => s.Slot.EpisodeId != null)
                .All(s => s.History.All(m => m.Evaluation == "PASS")),
            "REPLACE_PROVEN_INVALID" => passes && input.InvalidityProof != null && cut.EvaluationUsable,
            _ => false
        };
        return new(Ruling: new(episode.Id, actor, cut.InputDigest, input.Approval, accepted ? "ACCEPTABLE" : "UNACCEPTABLE",
            group.SelectMany(s => s.History).Select(m => m.Reference).ToArray(),
            group.Select(s => s.CurrentReview!.Id).ToArray(), input.InvalidityProof));
    }

    private static void RequireIndependentApproval(Guid actor, IqcProfessionalCutV1 cut)
    {
        if (cut.ContentAuthor is not { } author || cut.ContentApprover is not { } approver ||
            author == Guid.Empty || approver == Guid.Empty || author == approver || actor != approver)
            throw Invalid("IQC_CONTENT_APPROVAL_REQUIRED");
    }

    internal IqcObservationSnapshotV1 RequireSnapshot(string expected)
    {
        var snapshot = Snapshot();
        if (snapshot.Digest != expected) throw Invalid("IQC_OBSERVATION_SET_CHANGED", 409);
        return snapshot;
    }

    internal IqcObservationSnapshotV1 Snapshot()
    {
        var slots = Entries();
        var episodes = Episodes;
        var rulings = events.Select(e => e.Ruling).OfType<IqcRulingV1>().ToArray();
        var current = episodes.Select(e => (Episode: e, Ruling: rulings.LastOrDefault(r => r.EpisodeId == e.Id &&
            RulingCovers(e, r, slots)))).ToArray();
        var verified = slots.Count(s => s.CurrentReview?.Disposition == "VERIFIED" && s.Head?.Evaluation != "UNKNOWN");
        var state = verified != slots.Length ? "INCOMPLETE" : current.Any(x => x.Ruling == null) ? "INCONCLUSIVE"
            : current.Any(x => x.Ruling?.Outcome == "UNACCEPTABLE") || slots.Any(s => HasRetestFailure(s) || HasFailure(s) &&
                !current.Any(x => x.Ruling?.Outcome == "ACCEPTABLE" &&
                    (x.Episode.BaseSlotId == s.Slot.Id || x.Episode.Id == s.Slot.EpisodeId))) ? "FAIL" : "REVIEWED";
        var snapshot = new IqcObservationSnapshotV1(task.Id, ObservationRevision, slots.Length, verified, state,
            slots, episodes, rulings, slots.Select(s => s.Head?.Reference).OfType<EngineeringSourceRefV1>().ToArray(),
            IqcEvidenceV1.Digest(slots.Select(s => s.Slot).ToArray()), "");
        return snapshot with { Digest = IqcEvidenceV1.Digest(new
        {
            snapshot.TaskId, snapshot.Revision, snapshot.TotalSlots, snapshot.VerifiedSlots, snapshot.State,
            snapshot.SlotEntries, snapshot.Episodes, snapshot.Rulings, snapshot.MeasurementRefs, snapshot.ObligationDigest
        }) };
    }

    internal static bool HasRetestFailure(IqcSlotEntryV1 entry) => entry.RetestFailures is { Length: > 0 };
    internal static bool HasFailure(IqcSlotEntryV1 entry) =>
        HasRetestFailure(entry) || entry.History.Any(m => m.Evaluation == "FAIL");

    internal static bool RulingCovers(IqcEpisodeV1 episode, IqcRulingV1 ruling, IqcSlotEntryV1[] slots)
    {
        var group = slots.Where(s => s.Slot.Id == episode.BaseSlotId || s.Slot.EpisodeId == episode.Id).ToArray();
        return group.SelectMany(s => s.History).Select(m => m.Reference).SequenceEqual(ruling.ConsideredMeasurements)
            && group.Select(s => s.CurrentReview?.Id ?? Guid.Empty).SequenceEqual(ruling.Reviews);
    }

    private IqcSlotEntryV1[] Entries()
    {
        var reused = task.Cycle?.Reuse.ToDictionary(e => e.Slot.Id);
        var pending = task.Cycle?.Pending?.ToDictionary(e => e.Slot.Id);
        var samples = events.Select(e => e.Sample).OfType<IqcSampleV1>().ToDictionary(s => (s.MemberId, s.Point));
        // 样本按成员和测点共享。仅复用获批的样本身份，待测特性仍须单独采集读数并复核。
        foreach (var prior in task.Cycle?.Inherited() ?? [])
        {
            var address = (prior.Slot.MemberId, prior.Slot.Point);
            if (prior.Sample is not { } sample || sample.MemberId != address.MemberId || sample.Point != address.Point ||
                sample.MemberEvidence != prior.Slot.MemberEvidence ||
                !samples.TryAdd(address, sample) && samples[address] != sample)
                throw Invalid("IQC_REUSE_IMMUTABLE", 409);
        }
        var measurements = events.SelectMany(e => e.Measurement != null ? [e.Measurement] : e.MeasurementBatch ?? [])
            .ToLookup(m => m.SlotId);
        var reviews = events.Select(e => e.Review).OfType<IqcMeasurementReviewV1>().ToLookup(r => r.Measurement.Id);
        return task.BaseSlots.Concat(events.SelectMany(e => e.Slots ?? []))
            .OrderBy(s => s.MemberId, StringComparer.Ordinal).ThenBy(s => s.RequirementId, StringComparer.Ordinal)
            .ThenBy(s => s.Point, StringComparer.Ordinal).ThenBy(s => s.EpisodeId).ThenBy(s => s.Replicate)
            .Select(slot =>
            {
                // 沿用保留原测量的槽号、时间和完整历史。目标槽与源槽的对应关系由独立批准确定。
                if (reused != null && reused.TryGetValue(slot.Id, out var prior))
                {
                    if (prior.Slot != slot || measurements[slot.Id].Any() || reviews[prior.Head!.Reference.Id].Any())
                        throw Invalid("IQC_REUSE_IMMUTABLE", 409);
                    return prior;
                }
                // 带入的历史只读。更正以新槽号追加，测量号和版本链仍从带入的读数继续。
                var carried = pending?.GetValueOrDefault(slot.Id);
                if (carried != null && (carried.Slot != slot || carried.Head == null ||
                    carried.CurrentReview?.Disposition == "VERIFIED" || !HasFailure(carried)))
                    throw Invalid("IQC_REUSE_IMMUTABLE", 409);
                var history = carried == null ? measurements[slot.Id].ToArray()
                    : [..carried.History, ..measurements[slot.Id]];
                var head = history.LastOrDefault();
                var recorded = head == null ? [] : carried == null ? reviews[head.Reference.Id].ToArray()
                    : [..carried.Reviews, ..reviews[head.Reference.Id]];
                var sample = samples.GetValueOrDefault((slot.MemberId, slot.Point));
                if (reused != null && sample != null && sample.MemberEvidence != slot.MemberEvidence)
                    throw Invalid("IQC_MEMBER_UNPROVEN");
                return new IqcSlotEntryV1(slot, sample, head?.Revision ?? 0,
                    head, history, recorded, recorded.LastOrDefault(r => r.Measurement == head?.Reference),
                    carried?.RetestFailures);
            }).ToArray();
    }

    private static OrderPriceCorrectionException Hidden() => Invalid("NOT_FOUND_OR_NOT_VISIBLE", 404);
    private static OrderPriceCorrectionException Invalid(string code, int status = 422) => new(code, status);
}
