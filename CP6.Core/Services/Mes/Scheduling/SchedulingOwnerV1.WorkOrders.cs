using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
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

    private async Task<T> CandidateTransaction<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> body,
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
    }

    private async Task<WorkOrderScheduleRootV1> ReadSource(OperationsAccessV1 a, Guid id, SchedRefV1? expected, CancellationToken ct)
    {
        try { return await Intake.ReadSchedulingSnapshotWithinOwnerAsync(a, id, expected, ct); }
        catch (OrderPriceCorrectionException e) when (e.Status is 409 or 412 or 422 ||
            e.Message is "OPERATIONS_OUTCOME_UNKNOWN" or "REL_RESERVATION_ORIGINAL_UNAVAILABLE" or
                "DEV_CLAIM_ORIGINAL_UNAVAILABLE" or "ENGINEERING_BASELINE_ORIGINAL_UNAVAILABLE" or "EXECUTION_ORIGINAL_UNAVAILABLE")
        { throw Hidden(); }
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
            var site = roots[0].SiteRef;
            if (roots.Any(r => r.SiteRef != site) || roots.Sum(r => r.Operations.Length) > 500)
                throw Error("SCHED_ROOT_SELECTION_INVALID");
            var now = Now();
            var capture = new WorkOrderScheduleCaptureV1(Guid.NewGuid(), now, now.AddMinutes(30), site,
                roots.ToArray(), Digest(roots));
            await Store.SaveArrangement(capture.CaptureId, site.Id, WorkOrderCaptureKind, a.ActorId, capture, t);
            return capture;
        }, ct);
    }

    // 文档主键在租户及环境内共享。按主体和原命令分域，避免与捕获、模拟预览或他人的原键互相占用。
    private static Guid CandidateId(Guid actor, Guid command) =>
        new(Convert.FromHexString(Digest(new { kind = WorkOrderCandidateKind, actor, command })).AsSpan(0, 16));

    private async Task<WorkOrderCandidateV1?> OriginalCandidate(OperationsAccessV1 a, Guid key, CancellationToken ct)
    {
        await a.ActionAsync(OperationsOwnerV1.Planning, "preview.read", ct);
        await a.ActionAsync(OperationsOwnerV1.Planning, "queue.read", ct);
        var saved = await Store.FindArrangement(CandidateId(a.ActorId, key), WorkOrderCandidateKind, ct);
        if (saved == null) return null;
        var result = Decode<WorkOrderCandidateV1>(saved.Body);
        if (saved.ActorId != a.ActorId || saved.RootId != result.Capture.SiteRef.Id || result.CommandId != key)
            throw Hidden();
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
            if (original != null)
            {
                if (Digest(original.Input) != Digest(request)) throw Error("SCHED_COMMAND_CONFLICT", 409);
                return original;
            }
            await a.ActionAsync(OperationsOwnerV1.Planning, "plan.prepare", t);
            await a.ActionAsync(OperationsOwnerV1.Planning, "arrange.preview", t);
            var document = await Store.FindArrangement(request.CaptureId, WorkOrderCaptureKind, t);
            if (document == null || document.ActorId != a.ActorId) throw Hidden();
            var capture = Decode<WorkOrderScheduleCaptureV1>(document.Body);
            // 原件引用不一致与不可见同体。先重核整组可见性，再判断过期与冲突。
            if (request.Roots.Length != capture.Roots.Length || capture.Roots.Any(r =>
                request.Roots.Count(choice => choice.RootId == r.RootId && choice.SnapshotRef == WorkOrderSnapshotPinV1.From(r.SnapshotRef)) != 1))
                throw Hidden();
            var current = new List<WorkOrderScheduleRootV1>();
            foreach (var root in capture.Roots)
                current.Add(await ReadSource(a, root.RootId, root.SnapshotRef, t));
            if (capture.ExpiresAt <= Now()) throw Error("SCHED_CAPTURE_EXPIRED", 409);
            if (capture.Digest != Digest(current)) throw Error("SCHED_CAPTURE_STALE", 409);
            var candidate = ArrangementAlgorithmV1.PrepareWorkOrders(capture, request);
            await Store.SaveArrangement(CandidateId(a.ActorId, request.CommandId), capture.SiteRef.Id,
                WorkOrderCandidateKind, a.ActorId, candidate, t);
            return candidate;
        }, ct);
    }
}
