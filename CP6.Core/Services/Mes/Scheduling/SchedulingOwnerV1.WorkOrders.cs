using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.Scheduling.SchedulingValuesV1;

namespace CP6.Core.Services.Mes.Scheduling;

public sealed partial class SchedulingOwnerV1
{
    private const string WorkOrderCaptureKind = "wo-capture";
    private const string WorkOrderCandidateKind = "wo-candidate";
    private static OrderPriceCorrectionException Hidden() => Error("RESOURCE_NOT_FOUND", 404);

    private WorkOrderService Intake => workOrders is WorkOrderService service && service.Owns(db)
        ? service : throw Error("AUTHORITY_FENCE_UNAVAILABLE", 503);

    internal async Task<T> CandidateTransaction<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> body,
        CancellationToken ct)
    {
        try
        {
            return await EngineeringIterationService.RetrySerialization(() =>
                Authority.ExecuteAsync(OperationsOwnerV1.Planning, "query", write, async (a, t) =>
                {
                    await Lease(a, write, t);
                    // 在查文档前先核对三个当前范围，零范围与未命中同体。
                    if (!await (await a.PlanningOrders(t)).AnyAsync(t)) throw Hidden();
                    return await body(a, t);
                }, ct), ct, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Hidden(); }
        // 最终复核先校验范围租约。撤权可能先表现为租约变化，仍按同一读门隐藏。
        catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404 || e.Message == "SCOPE_AUTHORITY_CHANGED")
        { throw Hidden(); }
    }

    private async Task<WorkOrderScheduleRootV1> ReadSource(OperationsAccessV1 a, Guid id, SchedRefV1? expected, CancellationToken ct)
    {
        try
        {
            var root = await Intake.ReadSchedulingSnapshotWithinOwnerAsync(a, id, expected, ct);
            var actuals = await ProductionExecutionOwnerV1.ReadSchedulingActualsAsync(db, execution, a, id, root.SnapshotRef, ct);
            if (actuals.Keys.Except(root.Operations.Select(op => op.OccurrenceId)).Any()) throw Hidden();
            return root with { Operations = root.Operations.Select(op => actuals.TryGetValue(op.OccurrenceId, out var fact)
                ? WithActual(op, fact) : op).ToArray() };
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 409 or 412 or 422 ||
            e.Message is "OPERATIONS_OUTCOME_UNKNOWN" or "REL_RESERVATION_ORIGINAL_UNAVAILABLE" or
                "DEV_CLAIM_ORIGINAL_UNAVAILABLE" or "ENGINEERING_BASELINE_ORIGINAL_UNAVAILABLE" or "EXECUTION_ORIGINAL_UNAVAILABLE")
        { throw Hidden(); }
    }

    internal static WorkOrderScheduleOperationV1 WithActual(WorkOrderScheduleOperationV1 op, SchedulingActualV1 fact)
    {
        var interval = fact.End is { } end && end > fact.Start ? new SchedIntervalV1(fact.Start, end) : null;
        return op with
        {
            ExecutionState = fact.State, ActualInterval = interval, ActualStart = fact.Start, ActualEnd = fact.End,
            ActualReason = fact.End == null ? "EXECUTION_END_UNKNOWN" : interval == null ? "EXECUTION_TIME_UNRESOLVED" : null,
            ActualStartLocal = null, ActualEndLocal = null, GoodQty = fact.Good, DefectQty = fact.Defect,
            ExecutionGeneration = fact.Generation, ExecutionRevision = fact.Revision, ExecutionOperationId = fact.OperationId
        };
    }

    public Task<WorkOrderScheduleCaptureV1> WorkOrderCaptureAsync(Guid[] rootIds, CancellationToken ct = default)
    {
        if (rootIds is not { Length: > 0 and <= 100 } || rootIds.Distinct().Count() != rootIds.Length)
            throw Error("SCHED_ROOT_SELECTION_INVALID");
        var ids = rootIds.Order().ToArray();
        return CandidateTransaction(true, async (a, t) =>
        {
            var roots = new List<WorkOrderScheduleRootV1>();
            foreach (var id in ids)
                roots.Add(await ReadSource(a, id, null, t));
            return await SaveCapture(a, roots.ToArray(), t);
        }, ct);
    }

    internal async Task<WorkOrderScheduleCaptureV1> SaveCapture(OperationsAccessV1 a,
        WorkOrderScheduleRootV1[] roots, CancellationToken ct)
    {
        RequireParticipant(a, write: true);
        if (roots.Length is 0 or > 100 || roots.DistinctBy(r => r.RootId).Count() != roots.Length ||
            roots.Any(r => r.SiteRef != roots[0].SiteRef) || roots.Sum(r => r.Operations.Length) > 500)
            throw Error("SCHED_ROOT_SELECTION_INVALID");
        var now = Now();
        var capture = new WorkOrderScheduleCaptureV1(Guid.NewGuid(), now, now.AddMinutes(30), roots[0].SiteRef,
            roots, Digest(roots));
        await Store.SaveArrangement(capture.CaptureId, capture.SiteRef.Id, WorkOrderCaptureKind, a.ActorId, capture, ct);
        return capture;
    }

    // 文档主键在租户及环境内共享。按主体和原命令分域，避免与捕获、模拟预览或他人的原键互相占用。
    private static Guid CandidateId(Guid actor, Guid command) =>
        new(Convert.FromHexString(Digest(new { kind = WorkOrderCandidateKind, actor, command })).AsSpan(0, 16));

    private void RequireParticipant(OperationsAccessV1 a, bool write)
    {
        if (!a.OwnsContext(db) || db.Database.CurrentTransaction == null || write && !a.HoldsWriteFence ||
            a.Authorities[0].Resource != OperationsOwnerV1.Planning || a.Authorities[0].Action != "query")
            throw Error("AUTHORITY_FENCE_UNAVAILABLE", 503);
    }

    // 本地文档只在调度事务内使用。返回 HTTP 或比较异体前仍须逐根复核 WO、RES 和 EXEC。
    internal async Task<WorkOrderCandidateV1?> CandidateDocument(OperationsAccessV1 a, Guid key, CancellationToken ct)
    {
        RequireParticipant(a, write: false);
        await a.ActionAsync(OperationsOwnerV1.Planning, "preview.read", ct);
        await a.ActionAsync(OperationsOwnerV1.Planning, "queue.read", ct);
        var saved = await Store.FindArrangement(CandidateId(a.ActorId, key), WorkOrderCandidateKind, ct);
        if (saved == null) return null;
        var result = Decode<WorkOrderCandidateV1>(saved.Body);
        if (saved.ActorId != a.ActorId || saved.RootId != result.Capture.SiteRef.Id || result.CommandId != key)
            throw Hidden();
        var ids = result.Capture.Roots.Select(r => r.RootId).ToArray();
        var allowed = await a.PlanningOrders(ct);
        if (await allowed.CountAsync(w => ids.Contains(w.Id), ct) != ids.Length) throw Hidden();
        return result;
    }

    private async Task<WorkOrderCandidateV1?> OriginalCandidate(OperationsAccessV1 a, Guid key, CancellationToken ct)
    {
        var result = await CandidateDocument(a, key, ct);
        if (result == null) return null;
        foreach (var root in result.Capture.Roots)
            await ReadSource(a, root.RootId, root.SnapshotRef, ct);
        return result;
    }

    public Task<WorkOrderCandidateV1> WorkOrderCandidateAsync(Guid commandId, CancellationToken ct = default) =>
        CandidateTransaction(false, async (a, t) => await OriginalCandidate(a, commandId, t) ?? throw Hidden(), ct);

    public Task<WorkOrderCandidateV1> FreezeWorkOrderCandidateAsync(WorkOrderCandidateRequestV1 input, CancellationToken ct = default)
    {
        if (input == null || input.CommandId == Guid.Empty || input.Roots is not { Length: > 0 and <= 100 } ||
            input.Roots.Any(r => r == null || r.Changes == null || r.Changes.Any(c => c?.Interval == null)))
            throw Error("SCHED_INPUT_INVALID");
        var request = Decode<WorkOrderCandidateRequestV1>(Bytes(input));
        return CandidateTransaction(true, async (a, t) =>
        {
            var original = await OriginalCandidate(a, request.CommandId, t);
            if (original != null) return Replay(original, request);
            var capture = await CaptureDocument(a, request, t);
            var current = new List<WorkOrderScheduleRootV1>();
            foreach (var root in capture.Roots)
                current.Add(await ReadSource(a, root.RootId, root.SnapshotRef, t));
            return await SaveCandidate(a, capture, request, current.ToArray(), t);
        }, ct);
    }

    internal static WorkOrderCandidateV1 Replay(WorkOrderCandidateV1 original, WorkOrderCandidateRequestV1 request) =>
        Digest(original.Input) == Digest(request) ? original : throw Error("SCHED_COMMAND_CONFLICT", 409);

    internal async Task<WorkOrderScheduleCaptureV1> CaptureDocument(OperationsAccessV1 a,
        WorkOrderCandidateRequestV1 request, CancellationToken ct)
    {
        RequireParticipant(a, write: true);
        await a.ActionAsync(OperationsOwnerV1.Planning, "plan.prepare", ct);
        await a.ActionAsync(OperationsOwnerV1.Planning, "arrange.preview", ct);
        var document = await Store.FindArrangement(request.CaptureId, WorkOrderCaptureKind, ct);
        if (document == null || document.ActorId != a.ActorId) throw Hidden();
        var capture = Decode<WorkOrderScheduleCaptureV1>(document.Body);
        if (document.RootId != capture.SiteRef.Id || request.CaptureId != capture.CaptureId ||
            request.Roots.Length != capture.Roots.Length || capture.Roots.Any(r =>
                request.Roots.Count(choice => choice.RootId == r.RootId && choice.SnapshotRef == WorkOrderSnapshotPinV1.From(r.SnapshotRef)) != 1))
            throw Hidden();
        return capture;
    }

    internal async Task<WorkOrderCandidateV1> SaveCandidate(OperationsAccessV1 a, WorkOrderScheduleCaptureV1 capture,
        WorkOrderCandidateRequestV1 request, WorkOrderScheduleRootV1[] current, CancellationToken ct)
    {
        RequireParticipant(a, write: true);
        if (capture.ExpiresAt <= Now()) throw Error("SCHED_CAPTURE_EXPIRED", 409);
        if (capture.Digest != Digest(current)) throw Error("SCHED_CAPTURE_STALE", 409);
        var candidate = ArrangementAlgorithmV1.PrepareWorkOrders(capture, request);
        await Store.SaveArrangement(CandidateId(a.ActorId, request.CommandId), capture.SiteRef.Id,
            WorkOrderCandidateKind, a.ActorId, candidate, ct);
        a.AtCommit(_ => capture.ExpiresAt <= Now() ? throw Error("SCHED_CAPTURE_EXPIRED", 409) : Task.CompletedTask);
        return candidate;
    }
}
