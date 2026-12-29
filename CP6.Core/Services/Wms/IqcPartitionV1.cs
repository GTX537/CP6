using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Wms;

internal static class IqcPartitionV1
{
    internal static IqcSegmentV1[] Resolve(IqcFreezeInputV1 input, IqcDispositionHistoryV1 history,
        IqcFrozenTaskV1 task, IqcObservationSnapshotV1 snapshot)
    {
        if (input.Kind is not ("FULL_SNAPSHOT" or "DELTA" or "WITHDRAW" or "TRANSFER") ||
            input.Partition is not { Length: > 0 and <= 500 } || input.DeclaredRanges is not { Length: <= 500 } ||
            input.Partition.Any(s => s == null || s.Quality is not ("PENDING" or "ACCEPTED" or "REJECTED" or "HOLD")) ||
            string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000)
            throw Error("IQC_PACKET_INVALID", 400);
        var ranges = task.Context.CanonicalRanges;
        var changes = input.Partition.OrderBy(s => Quantity(s.From)).ToArray();
        var original = history.Current?.Decision;
        if (task.Cycle != null && history.LastDecision == null && input.Kind != "FULL_SNAPSHOT")
            throw Error("NEW_SCOPE_REQUIRES_FULL_SNAPSHOT");
        if (input.Kind == "TRANSFER")
        {
            if (original != null || input.Successor is not { Length: 64 } successor ||
                successor == task.Context.FamilyId || successor.Any(c => !char.IsAsciiHexDigitLower(c)) ||
                changes.Any(s => s.Quality != "PENDING") || !Covers(ranges, input.DeclaredRanges))
                throw Error("FAMILY_TRANSFER_INCOMPLETE");
        }
        else if (input.Successor != null) throw Error("IQC_PACKET_INVALID", 400);
        if (input.Kind == "DELTA")
        {
            if (original == null || history.Current?.Packet?.ScopeTag != task.ScopeTag)
                throw Error("NEW_SCOPE_REQUIRES_FULL_SNAPSHOT");
            Complete(input.DeclaredRanges, changes);
            var retained = original.Partition.SelectMany(s => Except([s.Range], input.DeclaredRanges)
                .Select(r => new IqcSegmentV1(r.From, r.To, s.Quality)));
            changes = changes.Concat(retained).OrderBy(s => Quantity(s.From)).ToArray();
        }
        else if (input.Kind != "TRANSFER" && input.DeclaredRanges.Length != 0)
            throw Error("IQC_PACKET_INVALID", 400);
        Complete(ranges, changes);
        if (input.Kind == "WITHDRAW" && (original == null || changes.Any(s => s.Quality != "PENDING")))
            throw Error("IQC_WITHDRAWAL_INVALID");
        if (input.Kind != "TRANSFER") VerifyResults(changes, task, snapshot);
        return changes;
    }

    internal static void Complete(QualityRangeV1[] expected, IqcSegmentV1[] segments)
    {
        var allowed = Ranges(expected);
        if (segments.Length is 0 or > 500) throw Error("IQC_PARTITION_INVALID", 400);
        decimal? previous = null;
        foreach (var s in segments)
        {
            var from = Quantity(s.From);
            var to = Quantity(s.To);
            if (from >= to || from < allowed[0].From || to > allowed[^1].To) throw Error("RANGE_OUTSIDE_SCOPE");
            if (!allowed.Any(r => r.From <= from && to <= r.To)) throw Error("CROSSES_VOID");
            if (previous > from) throw Error("RANGE_OVERLAP");
            previous = to;
        }
        if (!Ranges(segments.Select(s => s.Range).ToArray()).SequenceEqual(allowed)) throw Error("RANGE_GAP");
    }

    // 转移只拆原族当前的开放义务。全待定展示分区可能还包含非开放段。
    internal static IqcTransferScopeV1 TransferScope(QualityFamilyHeadV1 head, QualityRangeV1[] declared)
    {
        if (head.State != "OPEN" || head.Obligations.Count(o => o.State == "OPEN") != 1)
            throw Error("FAMILY_TRANSFER_INCOMPLETE");
        var open = Normalize(head.Obligations.Single(o => o.State == "OPEN").Ranges);
        if (!Covers(open, declared)) throw Error("FAMILY_TRANSFER_INCOMPLETE");
        return new(head.FamilyId, open, Except(open, declared));
    }

    internal static QualityRangeV1[] Except(QualityRangeV1[] source, QualityRangeV1[] excluded)
    {
        if (excluded.Length == 0) return Normalize(source);
        var result = new List<QualityRangeV1>();
        var cuts = Ranges(excluded);
        foreach (var r in Ranges(source))
        {
            var start = r.From;
            foreach (var cut in cuts)
            {
                if (cut.To <= start || cut.From >= r.To) continue;
                if (cut.From > start) result.Add(new(Text(start), Text(cut.From)));
                start = cut.To;
            }
            if (start < r.To) result.Add(new(Text(start), Text(r.To)));
        }
        return result.ToArray();
    }

    internal static void RequireComplete(IqcObservationSnapshotV1 snapshot)
    {
        if (snapshot.State is not ("REVIEWED" or "FAIL") || snapshot.TotalSlots == 0 ||
            snapshot.TotalSlots != snapshot.VerifiedSlots || snapshot.SlotEntries.Length != snapshot.TotalSlots ||
            snapshot.SlotEntries.Any(e => e.CurrentReview?.Disposition != "VERIFIED" || e.Head == null ||
                e.Sample == null || e.CurrentReview.Measurement != e.Head.Reference || e.Head.Evaluation is not ("PASS" or "FAIL")))
            throw Error("IQC_RESULT_INCOMPLETE");
    }

    private static void VerifyResults(IqcSegmentV1[] partition, IqcFrozenTaskV1 task, IqcObservationSnapshotV1 snapshot)
    {
        RequireComplete(snapshot);
        // 只按批准的成员映射推广。复测必须覆盖原测量、全部历史和当前复核。
        var entries = snapshot.SlotEntries.Where(s => s.Slot.EpisodeId == null).ToArray();
        var members = entries.GroupBy(e => e.Slot.MemberId).Select(group =>
        {
            var range = group.First().Slot.MemberRange ?? throw Error("IQC_MEMBER_UNPROVEN");
            if (group.Any(s => s.Slot.MemberRange != range)) throw Error("IQC_MEMBER_UNPROVEN");
            var fail = group.Any(entry =>
            {
                if (IqcObservationStateV1.HasRetestFailure(entry)) return true;
                var episodes = snapshot.Episodes.Where(e => e.BaseSlotId == entry.Slot.Id).ToArray();
                if (episodes.Length == 0) return entry.History.Any(m => m.Evaluation == "FAIL");
                return episodes.Any(e => snapshot.Rulings.LastOrDefault(r => r.EpisodeId == e.Id &&
                    IqcObservationStateV1.RulingCovers(e, r, snapshot.SlotEntries))?.Outcome != "ACCEPTABLE");
            });
            return (Range: range, Fail: fail);
        }).ToArray();
        foreach (var s in partition.Where(s => s.Quality is "ACCEPTED" or "REJECTED"))
        {
            if (task.Policy.Sampling.Any(i => i.Kind != "FULL_COUNT")) throw Error("UNSUPPORTED_PLAN");
            var selected = members.Where(m => QualityEffectCoordinatesV1.Intersects([m.Range], [s.Range])).ToArray();
            if (selected.Length == 0 || selected.Any(m => m.Fail != (s.Quality == "REJECTED")) ||
                !Normalize(selected.Select(m => m.Range).ToArray()).SequenceEqual([s.Range]))
                throw Error("IQC_PARTITION_UNPROVEN");
        }
    }
}
