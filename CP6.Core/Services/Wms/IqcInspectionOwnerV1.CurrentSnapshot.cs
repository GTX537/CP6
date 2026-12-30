using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Wms;

internal sealed record IqcCurrentSnapshotV1(Guid Tenant, Guid Environment, IDbContextTransaction Transaction,
    IqcFrozenTaskV1 Task, long TaskRevision, IqcObservationSnapshotV1 Snapshot);

public sealed partial class IqcInspectionOwnerV1
{
    // 下游在原生外层事务中先参加来源前缀，再采用完整且已提交的观察快照。
    internal async Task<IqcCurrentSnapshotV1> HoldCurrentSnapshotWithinOwnerAsync(CP6Context transaction,
        OperationsAccessV1 caller, ScopeAuthorizationLeaseV1 lease, Guid taskId, string digest, CancellationToken ct)
    {
        if (!ReferenceEquals(transaction, db) || !caller.OwnsContext(db) || !scope.Owns(db))
            throw Invalid("IQC_OWNER_CONTEXT_UNAVAILABLE", 503);
        await scope.ValidateAsync(lease, ct);
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (caller.ActorId != gate.Actor.UserId) throw Hidden();
        var reader = await caller.SourceAsync(Resource, ct);
        RequireTaskScope(gate);
        var task = TaskFrom(await Store.TaskAsync(taskId, ct) ?? throw Hidden());
        var observed = await Store.Read(task, ct);
        RequireTaskScope(gate, task, observed.Assignee);
        var held = await HoldTaskSource(reader, lease, task, "CURRENT", ct);
        if (held != null) await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        _ = await View(reader, task, observed, ct);
        IqcObservationProgramV1? program = null;
        async Task Qualify(CancellationToken token)
        {
            var snapshot = observed.Snapshot();
            var evidence = VerifiedEvidence(snapshot);
            if (evidence.Length == 0) return;
            var cut = await HoldAction(reader, Request(task, "SUBMIT", null, null, evidence, null, new { snapshot.Digest }), token);
            if (!cut.EvaluationUsable) throw Invalid("IQC_QUALIFICATION_CHANGED", 409);
        }
        var context = held == null ? await HoldCycle(reader, gate, lease, task, "CURRENT", false, Qualify, ct)
            : await Enlist(reader, held, false, async (policy, token) =>
        {
            if (policy.Mode != "REQUIRED") return;
            program = await HoldProgram(reader, held, policy, token);
            await Qualify(token);
        }, ct);
        await Store.HoldTask(task.Part, ct);
        if (held != null) await RequireTaskCurrent(reader, gate, task, observed, held, context, program, ct, snapshotOnly: true);
        var current = await Store.Read(task, ct);
        RequireTaskScope(gate, task, current.Assignee);
        if (current.ExecutionState != "AWAITING_REVIEW" || current.Revision != observed.Revision ||
            current.Submission?.Digest != digest)
            throw Invalid("IQC_OBSERVATION_SET_CHANGED", 409);
        var original = current.RequireSnapshot(digest);
        caller.AtCommit(async token =>
        {
            var final = await Store.Read(task, token);
            if (final.Revision != current.Revision || final.Submission?.Digest != original.Digest ||
                final.Snapshot().Digest != original.Digest)
                throw Invalid("IQC_OBSERVATION_SET_CHANGED", 409);
        });
        return new(db.CurrentTenantId, task.Environment, db.Database.CurrentTransaction!, task, current.Revision, original);
    }
}
