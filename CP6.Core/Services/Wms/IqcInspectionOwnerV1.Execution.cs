namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    public Task<IqcTaskReceiptV1> AssignAsync(Guid key, Guid task, string? tag, IqcAssignmentInputV1 input, CancellationToken ct) =>
        Change(key, task, tag, "ASSIGN", input, "edit", (original, state) =>
        {
            CheckExecutionInput(input.ExpectedTaskRevision, input.Reason, state);
            if (input.Assignee == Guid.Empty) throw Invalid("IQC_ASSIGNEE_INVALID", 400);
            if (state.ExecutionState is not ("CREATED" or "ASSIGNED")) throw Invalid("IQC_TASK_STATE_CHANGED", 409);
            return ExecutionPlan(original, "ASSIGN", "ASSIGNED", input.Assignee, input.Reason, input);
        }, ct);

    public Task<IqcTaskReceiptV1> StartAsync(Guid key, Guid task, string? tag, IqcTaskActionInputV1 input, CancellationToken ct) =>
        Change(key, task, tag, "START", input, "edit", (original, state) =>
        {
            CheckExecutionInput(input.ExpectedTaskRevision, input.Reason, state);
            if (state is not { ExecutionState: "ASSIGNED", Assignee: { } assignee })
                throw Invalid("IQC_TASK_STATE_CHANGED", 409);
            return ExecutionPlan(original, "START", "IN_PROGRESS", assignee, input.Reason, input);
        }, ct);

    public Task<IqcTaskReceiptV1> CancelAsync(Guid key, Guid task, string? tag, IqcTaskActionInputV1 input, CancellationToken ct) =>
        Change(key, task, tag, "CANCEL", input, "cancel", (_, state) =>
        {
            CheckExecutionInput(input.ExpectedTaskRevision, input.Reason, state);
            if (state.ExecutionState == "CANCELLED") throw Invalid("IQC_TASK_STATE_CHANGED", 409);
            // 执行壳停用后，原任务、采样、原命令及 QAP 未履行义务均保留。
            return One(null, (current, actor, _) => new(
                Transition: new("CANCELLED", actor, current.Assignee, input.Reason, [])));
        }, ct);

    private static void CheckExecutionInput(long expected, string reason, IqcObservationStateV1 current)
    {
        if (expected <= 0 || string.IsNullOrWhiteSpace(reason) || reason.Length > 2000)
            throw Invalid("IQC_TASK_ACTION_INVALID", 400);
        if (expected != current.Revision) throw Invalid("IQC_TASK_STATE_CHANGED", 409);
    }

    private static ChangePlan ExecutionPlan<T>(IqcFrozenTaskV1 task, string action, string next, Guid assignee, string reason, T input)
    {
        var proofs = task.Program.Requirements.Select(r => (r.Method, r.Standard)).Distinct()
            .OrderBy(p => p.Method.Owner, StringComparer.Ordinal).ThenBy(p => p.Method.Id)
            .ThenBy(p => p.Standard.Owner, StringComparer.Ordinal).ThenBy(p => p.Standard.Id)
            .Select(p => Request(task, action, p.Method, null, [p.Standard], null, new { task.Site, input }, assignee))
            .ToArray();
        return new(proofs, (_, actor, cuts) =>
        {
            if (cuts.Any(c => !c.EvaluationUsable)) throw Invalid("IQC_ASSIGNEE_NOT_QUALIFIED", 422);
            return new(Transition: new(next, actor, assignee, reason, cuts.Select(c => c.Authority).Distinct().ToArray()));
        });
    }
}
