using System.Globalization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

public sealed partial class IpqcOwnerV1
{
    private sealed record Change(Guid Operation, long Expected, string TaskDigest, string Action, byte[] Input,
        IpqcReadingV1[] Readings, IpqcReviewItemV1[] Items, Guid? Target = null,
        EngineeringSourceRefV1? Previous = null, string? Reason = null,
        IpqcProposeV1? Proposal = null, IpqcActivateV1? Activation = null, IpqcRuleV1? Ruling = null, IpqcFreezeV1? Freeze = null);

    private static string Permission(string action) => action switch
    {
        "I09" or "I10" => Inspect,
        "I11" => Review,
        "I12" => "ipqc.propose",
        "I13" or "I14" => "ipqc.approve",
        "I15" => "ipqc.freeze",
        _ => throw Missing()
    };

    public Task<IpqcObservationResultV1> ObserveAsync(Guid root, Guid task, IpqcBatchV1 command, CancellationToken ct = default)
    {
        if (command?.Readings is not { Length: > 0 }) throw Error("IPQC_COMMAND_INVALID", 400);
        command = OperationsOwnerV1.Freeze(command);
        return Write(root, task, new(command.OperationId, command.ExpectedRevision, command.TaskDigest, "I09",
            Bytes(new { root, task, command }), command.Readings, []), ct);
    }

    public Task<IpqcObservationResultV1> CorrectAsync(Guid root, Guid task, Guid observation, IpqcCorrectionV1 command,
        CancellationToken ct = default)
    {
        if (command?.Reading == null || command.Previous == null || !Text(command.Reason))
            throw Error("IPQC_COMMAND_INVALID", 400);
        command = OperationsOwnerV1.Freeze(command);
        return Write(root, task, new(command.OperationId, command.ExpectedRevision, command.TaskDigest, "I10",
            Bytes(new { root, task, observation, command }), [command.Reading], [], observation, command.Previous, command.Reason), ct);
    }

    public Task<IpqcObservationResultV1> ReviewAsync(Guid root, Guid task, IpqcReviewV1 command, CancellationToken ct = default)
    {
        if (command?.Items is not { Length: > 0 } || command.Items.Any(i => i?.Observation == null ||
            i.Action is not ("VERIFY" or "RETURN") || i.ReasonCodes is not { Length: > 0 } || i.ReasonCodes.Any(r => !Text(r))) ||
            command.Items.DistinctBy(x => x.Observation.Id).Count() != command.Items.Length)
            throw Error("IPQC_COMMAND_INVALID", 400);
        command = OperationsOwnerV1.Freeze(command);
        return Write(root, task, new(command.OperationId, command.ExpectedRevision, command.TaskDigest, "I11",
            Bytes(new { root, task, command }), [], command.Items), ct);
    }

    public Task<IpqcObservationResultV1> ObservationOriginalAsync(Guid root, Guid id, string action, Guid operation,
        CancellationToken ct = default) => Run(root, Permission(action), false, async (a, t) =>
    {
        var task = await VerifyTask(a, await Store.Read(root, id, false, t), t);
        var result = await Store.ObservationOriginal(root, id, operation, a.ActorId, action, t) ?? throw Hidden();
        VerifyIdentity(task, result);
        return result;
    }, ct);

    // 复核员按任务版本读取独立录入人的原件。按命令查回仍然限于原操作人。
    public Task<IpqcObservationResultV1> ObservationRevisionAsync(Guid root, Guid id, long revision,
        CancellationToken ct = default) => Run(root, Review, false, async (a, t) =>
    {
        var task = await VerifyTask(a, await Store.Read(root, id, false, t), t);
        var row = (await Store.History(root, id, t)).SingleOrDefault(x => x.Revision == revision) ?? throw Hidden();
        VerifyIdentity(task, row);
        return row;
    }, ct);

    // 只读核对不能签发准入。没有原件时只报告能确定的版本冲突，六类当前资格仍须在写入事务内取得。
    public Task<IpqcRegistrationV1> CheckObservationAsync(Guid root, Guid id, string action, Guid operation,
        long expectedRevision, CancellationToken ct = default) => Run<IpqcRegistrationV1>(root, Permission(action), false, async (a, t) =>
    {
        var task = await VerifyTask(a, await Store.Read(root, id, false, t), t);
        if (operation == Guid.Empty || expectedRevision < 1) throw Error("IPQC_COMMAND_INVALID", 400);
        var history = await Store.History(root, id, t);
        var saved = history.SingleOrDefault(r => r.OperationId == operation && r.ActorId == a.ActorId && r.Action == action);
        if (saved != null)
        {
            VerifyIdentity(task, saved);
            return new("REGISTERED", null, saved);
        }
        if (history.LastOrDefault()?.ResultSet != null)
            return new("REJECTED_BEFORE_REGISTRATION", "IPQC_RESULT_FROZEN", null);
        return expectedRevision == history.LongLength + 1
            ? new("NOT_REGISTERED", "UNDETERMINED", null)
            : new("REJECTED_BEFORE_REGISTRATION", "EXPECTED_MISMATCH", null);
    }, ct);

    private static void VerifyIdentity(IpqcTaskV1 task, IpqcObservationResultV1 result)
    {
        if (result.TaskId != task.Id || result.TaskDigest != task.Digest || result.PlanId != task.Plan.Id ||
            result.Source != task.Source.Head || result.Mapping != task.Source.Mapping) throw Unavailable();
    }

    private async Task HoldTask(OperationsAccessV1 a, IpqcTaskV1 task, Change change, CancellationToken ct)
    {
        var source = await VerifyResolution(a, task.Resolution, true, ct);
        await RequireNoLegacyInspection(a, task.Source.Key.RootId, ct);
        var current = await quality.ResolveMappedSourceAsync(db, a, source.Source.Head, source.Source.Mapping,
            source.Mapping.PartKey, source.Local, QualityPolicyRules.Digest(task.Resolution.Context), false, ct);
        if (!Equal(current.Context, task.Resolution.Context) || !Equal(current.Resolution, task.Resolution.Resolution) ||
            !Equal(source.Requirements, task.Requirements)) throw Error("EXPECTED_MISMATCH");
        await VerifyUse(a, task, ct);
        await Store.Hold("task", task.FamilyId, ct);
        await Store.Hold("observations", task.Id.ToString("D"), ct);
        await Store.Hold("command", change.Operation.ToString("D"), ct);
    }

    private Task<IpqcObservationResultV1> Write(Guid root, Guid id, Change change, CancellationToken ct)
    {
        if (change.Operation == Guid.Empty || change.Expected < 1 || !Hex(change.TaskDigest) ||
            change.Readings.Any(x => x == null || !Hex(x.SlotId)) ||
            change.Readings.DistinctBy(x => x.SlotId).Count() != change.Readings.Length)
            throw Error("IPQC_COMMAND_INVALID", 400);
        return Run(root, Permission(change.Action), true, async (a, t) =>
        {
            var task = await Store.Read(root, id, false, t);
            var saved = await Store.ObservationOriginal(root, id, change.Operation, a.ActorId, change.Action, t);
            if (saved != null)
            {
                await VerifyTask(a, task, t);
                VerifyIdentity(task, saved);
                await Store.Match(change.Operation, change.Input, t);
                return saved;
            }
            await HoldTask(a, task, change, t);
            await Store.RequireUnused(change.Operation, t);
            var history = await Store.History(root, id, t);
            foreach (var row in history) VerifyIdentity(task, row);
            if (history.LastOrDefault()?.ResultSet != null) throw Error("IPQC_RESULT_FROZEN");
            task = WithRetests(task, history);
            var chain = history.SelectMany(r => r.Observations).ToArray();
            var heads = chain.GroupBy(o => o.Reading.SlotId).ToDictionary(g => g.Key, g => g.Last());
            if (change.Action == "I09" && change.Readings.Any(x => heads.ContainsKey(x.SlotId)))
                throw Error("INITIAL_ALREADY_RECORDED");
            if (change.Expected != history.LongLength + 1 || change.TaskDigest != task.Digest)
                throw Error("EXPECTED_MISMATCH");
            if (change.Action == "I10" && (change.Target != change.Previous!.Id ||
                !heads.TryGetValue(change.Readings[0].SlotId, out var previous) || previous.Reference != change.Previous))
                throw Error("EXPECTED_MISMATCH");

            var checks = new List<IpqcReviewRecordV1>();
            foreach (var item in change.Items)
            {
                if (!heads.Values.Any(x => x.Reference == item.Observation)) throw Error("EXPECTED_MISMATCH");
                if (chain.Any(x => x.Reference.Id == item.Observation.Id && x.ActorId == a.ActorId))
                    throw Error("IPQC_REVIEW_NOT_INDEPENDENT", 422);
                checks.Add(new(a.ActorId, a.ReadScopeVersion, change.Expected, item));
            }
            var observations = new List<IpqcObservationV1>();
            if (change.Readings.Length != 0)
            {
                var readings = change.Readings.OrderBy(x => x.SlotId, StringComparer.Ordinal).ToArray();
                var cuts = await HoldEligibility(a, task, change.Expected, readings, t);
                for (var i = 0; i < readings.Length; i++)
                {
                    var reading = readings[i];
                    var (outcome, basis, scale) = await Evaluate(a, task, reading, t);
                    var number = change.Previous == null ? 1L : checked(long.Parse(change.Previous.Version, CultureInfo.InvariantCulture) + 1);
                    var reference = new EngineeringSourceRefV1(IpqcParticipantV1.TaskOwner,
                        change.Previous?.Id ?? Guid.NewGuid(), number.ToString(CultureInfo.InvariantCulture),
                        Digest(new { task.Id, task.Digest, change.Expected, change.Previous, change.Reason, a.ActorId,
                            reading, eligibility = cuts[i].Digest, outcome, basis, scale }));
                    var record = new IpqcObservationV1(reference, change.Previous, a.ActorId, reading, cuts[i],
                        outcome, change.Reason, basis, scale);
                    observations.Add(record);
                    heads[reading.SlotId] = record;
                }
            }

            var active = history.SelectMany(r => r.Reviews).Concat(checks)
                .Where(v => heads.Values.Any(o => o.Reference == v.Item.Observation))
                .GroupBy(v => v.Item.Observation).Select(g => g.Last()).ToArray();
            var state = active.Any(v => v.Item.Action == "RETURN") ? "RETURNED" :
                heads.Count < task.Slots.Length ? "MEASURING" : active.Length < heads.Count ? "MEASURED" : "REVIEWED";
            var result = new IpqcObservationResultV1(change.Operation, change.Action, a.ActorId, id, task.Digest,
                task.Plan.Id, task.Source.Head, task.Source.Mapping, checked(change.Expected + 1), state,
                await ObservationClock(t), observations.ToArray(), checks.ToArray(), active);
            if (change.Action is "I12" or "I13" or "I14" or "I15")
                result = await ResultChange(a, task, change, history, heads, chain, result, t);
            await Store.SaveObservation(a, task, change.Input, result, t);
            return result;
        }, ct);
    }
}
