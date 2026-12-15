using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Mes;

public sealed partial class WorkOrderReleaseOwnerV1
{
    private const string SuspendJournal = "Main.Mes.WorkOrderRelease.Suspend.v1";
    private const string SuspendRootJournal = "Main.Mes.WorkOrderRelease.SuspendRoot.v1";

    public Task<WorkOrderReleaseContextV1> ContextAsync(Guid root, Guid snapshot, CancellationToken ct) =>
        Visible(() => owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (access, token) =>
        {
            var (receipt, original) = await WorkOrders.ReadIntakeWithinOwner(access, root, snapshot, token, committedOnly: true);
            var binding = await ReadReleaseBinding(root, token);
            if (binding is { } operation)
            {
                var saved = await Journal.ReadCommitted(ReleaseJournal, operation, token) ?? throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
                await DiscloseOriginal(access, operation, saved, token);
            }

            var suspension = await Journal.ReadCommitted(SuspendRootJournal, root, token);
            Guid? control = binding;
            if (suspension is not null)
            {
                if (suspension is not { Contract: SuspendRootJournal, State: "COMMITTED" } || !suspension.Objects.SequenceEqual([root]))
                    throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
                control = JsonSerializer.Deserialize<Guid>(suspension.Result);
            }
            var admission = binding is null ? "NOT_RELEASED" : suspension is null ? "REQUIRES_CURRENT_ADMISSION" : "SUSPENDED";
            return new WorkOrderReleaseContextV1(root, snapshot, receipt.SnapshotDigest, receipt.WorkOrderNo, original.Source.Purpose,
                binding is null ? "DRAFT" : "RELEASED", admission, binding,
                original.Operations.Select(o => new WorkOrderReleaseOccurrenceContextV1(o.Operation.OccurrenceId,
                    o.Operation.ProcessCode, o.Operation.Name, o.Operation.Resources.Length > 0)).ToArray(),
                control is null ? [] : await ReadHandoffs(root, snapshot, control.Value, token));
        }, ct));

    private static WorkOrderReleaseHandoffV1[] HandoffsPending() => [new("EXEC", "PENDING"), new("MAT", "PENDING"), new("SUP", "PENDING")];

    private async Task<WorkOrderReleaseHandoffV1[]> ReadHandoffs(Guid root, Guid snapshot, Guid operation, CancellationToken ct)
    {
        var handoffs = await db.Database.SqlQuery<WorkOrderReleaseHandoffV1>($"""
            SELECT target AS "Owner",state AS "State" FROM cp6_mes_work_order_release_v1.handoffs
            WHERE tenant_id={db.CurrentTenantId} AND root_id={root} AND snapshot_id={snapshot} AND operation_id={operation}
            """).OrderBy(handoff => handoff.Owner).ToArrayAsync(ct);
        return handoffs.Length == 3 ? handoffs : throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
    }

    private async Task<Guid?> ReadReleaseBinding(Guid root, CancellationToken ct)
    {
        var binding = await Journal.ReadCommitted(RootJournal, root, ct);
        if (binding is null) return null;
        if (binding is not { Contract: RootJournal, State: "COMMITTED" } || !binding.Objects.SequenceEqual([root]))
            throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
        var operation = JsonSerializer.Deserialize<Guid>(binding.Result);
        return operation != Guid.Empty ? operation : throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
    }

    public Task<WorkOrderReleaseControlReceiptV1> SuspendAsync(WorkOrderReleaseSuspendV1 input, CancellationToken ct)
    {
        if (input is null || input.OperationId == Guid.Empty || input.RootId == Guid.Empty || input.ReleaseOperationId == Guid.Empty)
            throw Fail("WORK_ORDER_RELEASE_INVALID", 400);
        var body = MainOwnerOperationJournalV1.Encode(input);
        return Visible(() => EngineeringIterationService.RetrySerialization(() =>
            owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (access, token) =>
            {
                await access.RequireWorkOrderIdentity(input.RootId, token);
                // 暂停原键不区分工单根。同号请求须先核对本根下达及动作权，不能受其他根的暂停原件影响。
                if (input.OperationId == input.ReleaseOperationId)
                {
                    await RequireSuspensionAccess(access, input, token);
                    throw Fail("WORK_ORDER_SUSPEND_OPERATION_CONFLICT", 409);
                }

                await Hold("suspend-command", input.OperationId, token);
                var journal = Journal;
                var prior = await journal.ReadCommitted(SuspendJournal, input.OperationId, token);
                if (prior is not null)
                {
                    var original = await DiscloseSuspension(access, input.RootId, input.OperationId, prior, token);
                    if (!MainOwnerOperationJournalV1.Matches(prior, body)) throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                    return original;
                }

                var (release, write) = await RequireSuspensionAccess(access, input, token);
                write.AtCommit(last => write.RequireWorkOrderIdentity(input.RootId, last));
                await Hold("root", input.RootId, token);
                if (await journal.ReadCommitted(SuspendRootJournal, input.RootId, token) is not null)
                    throw Fail("WORK_ORDER_RELEASE_STATE_CHANGED", 409);
                var receipt = new WorkOrderReleaseControlReceiptV1(input.OperationId, input.RootId, input.ReleaseOperationId,
                    release.SnapshotId, "SUSPENDED", HandoffsPending());
                await journal.Store(SuspendJournal, SuspendJournal, input.OperationId, access.ActorId, body, receipt, [input.RootId],
                    new { action = "suspend-work-order-admissions", access.ReadScopeVersion }, token);
                await journal.Store(SuspendRootJournal, SuspendRootJournal, input.RootId, access.ActorId, body, input.OperationId,
                    [input.RootId], new { action = "fence-work-order-admissions", input.ReleaseOperationId }, token);
                await EnqueueHandoffs(input.RootId, release.SnapshotId, input.OperationId, "SUSPENDED", token);
                return receipt;
            }, ct), ct, retryDeadlock: true));
    }

    private async Task<(WorkOrderReleaseDecisionV1 Release, OperationsAccessV1 Write)> RequireSuspensionAccess(
        OperationsAccessV1 access, WorkOrderReleaseSuspendV1 input, CancellationToken ct)
    {
        var release = await ReadControlledRelease(access, input.RootId, input.ReleaseOperationId, ct);
        var write = await access.ActionAsync(OperationsOwnerV1.Mes, "release.suspend", ct);
        await write.RequireWorkOrderIdentity(input.RootId, ct);
        return (release, write);
    }

    public Task<WorkOrderReleaseControlReceiptV1> OriginalSuspensionAsync(Guid root, Guid operation, CancellationToken ct) =>
        Visible(() => owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (access, token) =>
        {
            await access.RequireWorkOrderIdentity(root, token);
            var original = await Journal.ReadCommitted(SuspendJournal, operation, token) ?? throw Missing();
            return await DiscloseSuspension(access, root, operation, original, token);
        }, ct));

    private async Task<WorkOrderReleaseControlReceiptV1> DiscloseSuspension(OperationsAccessV1 access,
        Guid root, Guid operation, MainOwnerOperationJournalV1.Original original, CancellationToken ct)
    {
        if (original.Actor != access.ActorId || !original.Objects.SequenceEqual([root])) throw Missing();
        if (original is not { Contract: SuspendJournal, State: "COMMITTED", Input: { } body } ||
            !MainOwnerOperationJournalV1.Matches(original, body) ||
            JsonSerializer.Deserialize<WorkOrderReleaseControlReceiptV1>(original.Result) is not { } receipt ||
            receipt.RootId != root || receipt.OperationId != operation)
            throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
        await ReadControlledRelease(access, root, receipt.ReleaseOperationId, ct);
        return receipt;
    }

    private async Task<WorkOrderReleaseDecisionV1> ReadControlledRelease(OperationsAccessV1 access, Guid root,
        Guid operation, CancellationToken ct)
    {
        if (await ReadReleaseBinding(root, ct) != operation) throw Missing();
        var row = await Journal.ReadCommitted(ReleaseJournal, operation, ct) ?? throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
        var receipt = await DiscloseOriginal(access, operation, row, ct);
        return receipt.Roots.SingleOrDefault(r => r.RootId == root) ?? throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
    }

    // EXEC 在自己的原生事务里调用。得到 WO 当前准入后仍须登记并复核自己的执行原件。
    internal async Task<WorkOrderReleaseDecisionV1> HoldCurrentExecutionAsync(CP6Context transaction,
        OperationsAccessV1 caller, Guid root, Guid operation, CancellationToken ct)
    {
        if (!ReferenceEquals(db, transaction) || !caller.OwnsContext(db) || !caller.HoldsWriteFence ||
            caller.Authorities[0] is not { Resource: OperationsOwnerV1.Mes, Action: "start" })
            throw Fail("WORK_ORDER_EXECUTION_OWNER_REQUIRED", 403);

        await caller.RequireWorkOrderIdentity(root, ct);
        var reader = await caller.SourceAsync(OperationsOwnerV1.Mes, ct);
        var release = await ReadControlledRelease(reader, root, operation, ct);
        var row = await Journal.ReadCommitted(ReleaseJournal, operation, ct) ?? throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
        var command = JsonSerializer.Deserialize<WorkOrderReleaseCommandV1>(row.Input!)!;
        var original = await ReadRoot(caller, command.Roots.Single(r => r.RootId == root), ct);
        var lease = await fence.AcquireAsync(ct);
        var permit = await WorkOrders.HoldReleasedIntakeWithinOwner(caller, lease, original.Receipt, original.Snapshot, ct);
        await Hold("root", root, ct);
        if (await Journal.ReadCommitted(SuspendRootJournal, root, ct) is not null)
            throw Fail("WORK_ORDER_EXECUTION_SUSPENDED", 409);
        await HoldRequirements(caller, [original with { UseScope = permit }], ct);
        caller.AtCommit(last => fence.ValidateAsync(lease, last));
        return release;
    }
}
