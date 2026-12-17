using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.MobileWorkProtocolV3;

namespace CP6.Core.Services.Wms;

public sealed partial class MobileTaskV2Service
{
    private async Task<MobileWorkStateV3> CreateWork(OperationsAccessV1 access, MobileWorkSourceV3 source, CancellationToken ct)
    {
        if (!Text(source.Kind, 12) || source.SourceLine == Guid.Empty || source.ScopeVersion != "1"
            || !Text(source.WarehouseCd, 10) || !Text(source.From, 50) || !Text(source.To, 50)) throw Invalid();
        await access.RequireWorkLocation(source, true, null, ct);
        var root = Root(_db.CurrentTenantId, source);
        MobilePrintV3? print = null;
        switch (source.Kind)
        {
            case "MOVE":
                if (source.From == source.To || !Text(source.Product, 100) || !Text(source.Uom, 20)
                    || source.LabelOperationId != null || source.Purpose != null) throw Invalid();
                _ = Quantity(source.Quantity);
                break;
            case "LABEL":
                if (source.Product != null || source.Quantity != null || source.Uom != null
                    || !Text(source.Purpose, 64) || source.LabelOperationId is not Guid job || job == Guid.Empty) throw Invalid();
                print = await BindPrint(access, source, root, job, ct);
                break;
            case "COUNT" or "RECEIVE" or "PUTAWAY" or "PICK": throw Fenced();
            default: throw Invalid();
        }
        var jobId = print?.JobId;
        var collision = WorkStore.Entries().Where(x => x.Revision == 1 && (x.Root == root || jobId != null && x.JobId == jobId));
        if (await collision.AnyAsync(ct))
        {
            if (!await access.VisibleWork(collision).AnyAsync(ct)) throw Hidden();
            throw Conflict("WORK_SOURCE_ALREADY_BOUND");
        }
        var task = new MobileWorkTaskV3(Guid.NewGuid(), "", 0, source, root, "PENDING", null, Guid.Empty, 0,
            Profile(source), "NOT_DISPATCHED", print);
        return new(task, access.ActorId, null, null, [], null, null);
    }

    private sealed record WorkChange(MobileWorkStateV3 State, string Outcome = "RECORDED",
        Guid? ScanId = null, MobileCopyV3? Copy = null, Guid? OwnerKey = null);

    private async Task<WorkChange> ChangeWork(OperationsAccessV1 a, MobileWorkStateV3 state,
        MobileWorkCommandV3 c, byte[] input, CancellationToken ct)
    {
        var task = state.Task;
        void RequireOperator()
        {
            if (state.Operator != a.ActorId || state.Device != c.DeviceId || task.ExecutionId == Guid.Empty) throw Hidden();
        }
        void RequireRunning()
        {
            RequireOperator();
            if (task.Status != "IN_PROGRESS") throw Conflict(task.Status == "PAUSED" ? "WORK_PAUSED" : "WORK_NOT_STARTED");
        }
        WorkChange Begin() => new(state with
        {
            Assignee = a.ActorId, Operator = a.ActorId, Device = c.DeviceId, Accepted = [], Intent = null,
            Task = task with { Status = "CLAIMED", AssignedTo = a.Actor, ExecutionId = Guid.NewGuid(),
                ExecutionVersion = checked(task.ExecutionVersion + 1) }
        });
        // 原网关可在移动端第一次查询前领取。此时本地仍可能显示执行中。
        if (task.Print != null && c.Action is "pause" or "release" or "takeover" or "cancel")
            await RequirePrintUnclaimed(task, ct);
        switch (c.Action)
        {
            case "create": return new(state);
            case "assign":
                if (task.Status != "PENDING") throw Conflict("WORK_NOT_PENDING");
                if (!Text(c.AssignedTo, 100)) throw Invalid("WORK_ASSIGNEE_INVALID");
                var assignee = await _db.Sys_Users.AsNoTracking().Where(x => x.TenantId == _db.CurrentTenantId
                    && x.UserName == c.AssignedTo && x.Enable).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
                if (assignee == null) throw Invalid("WORK_ASSIGNEE_INVALID");
                return new(state with { Assignee = assignee, Task = task with { AssignedTo = c.AssignedTo } });
            case "claim":
                if (task.Status != "PENDING") throw Conflict("WORK_ALREADY_CLAIMED");
                if (task.AssignedTo != null && state.Assignee != a.ActorId) throw Hidden();
                return Begin();
            case "takeover":
                if (task.Status is not ("CLAIMED" or "IN_PROGRESS" or "PAUSED")) throw Conflict("WORK_NOT_CLAIMED");
                return Begin();
            case "start":
                RequireOperator();
                if (task.Status == "PAUSED")
                {
                    var resumed = Begin().State;
                    return new(resumed with { Task = resumed.Task with { Status = "IN_PROGRESS" } });
                }
                if (task.Status != "CLAIMED") throw Conflict("WORK_NOT_CLAIMED");
                return new(state with { Task = task with { Status = "IN_PROGRESS" } });
            case "pause":
                if (c.DeviceId != null) RequireOperator();
                if (task.Status != "IN_PROGRESS") throw Conflict("WORK_NOT_STARTED");
                return new(state with { Task = task with { Status = "PAUSED" } });
            case "release":
                RequireOperator();
                return new(state with { Assignee = null, Operator = null, Device = null, Accepted = [], Intent = null,
                    Task = task with { Status = "PENDING", AssignedTo = null, ExecutionId = Guid.Empty } });
            case "cancel":
                return new(state with { Task = task with { Status = "CANCELLED" } });
            case "adopt-copy" or "replace-copy" or "seal-copy":
                return await ChangeCopy(a, state, c, ct);
            case "scan":
                RequireRunning();
                return await ScanWork(a, state, c.Scan!, ct);
            case "complete":
                RequireRunning();
                return await CompleteWork(a, state, c, input, ct);
            default: throw Invalid();
        }
    }

    private async Task<WorkChange> ScanWork(OperationsAccessV1 a, MobileWorkStateV3 state, MobileScanV3 scan, CancellationToken ct)
    {
        var task = state.Task;
        if (!Text(scan.ClientScanNo, 128) || !Text(scan.Raw, 512) || !Text(scan.Step, 32)) throw Invalid("WORK_SCAN_INVALID");
        var existing = await WorkStore.Entries().SingleOrDefaultAsync(x => x.Device == state.Device && x.ScanNo == scan.ClientScanNo, ct);
        if (existing != null)
        {
            if (existing.TaskId != task.Id && !await a.VisibleWork(WorkStore.Entries()).AnyAsync(x => x.Operation == existing.Operation, ct))
                throw Hidden();
            var prior = existing.Read().Accepted.Last();
            if (existing.TaskId != task.Id || prior.Actor != a.ActorId || prior.Execution != task.ExecutionId
                || prior.Generation != task.ExecutionVersion || prior.Scan != scan) throw Conflict("WORK_SCAN_CONFLICT");
            return new(state, "SCAN_RETRANSMISSION", prior.Id);
        }
        if (scan.ProfileDigest != task.Profile.Digest) throw Conflict("WORK_PROFILE_CHANGED");
        if (state.Accepted.Length >= task.Profile.RequiredSteps.Length || task.Profile.RequiredSteps[state.Accepted.Length] != scan.Step)
            throw Conflict("WORK_STEP_MISMATCH");
        // EXACT 不做截断、大小写折叠或部分字段匹配。未核实的换算不会进入此版本。
        var valid = scan.Step switch
        {
            "FROM" => scan.Raw == task.Source.From,
            "TO" => scan.Raw == task.Source.To,
            "PRODUCT" => scan.Raw == task.Source.Product,
            "QUANTITY" => Quantity(scan.Raw) <= Quantity(task.Source.Quantity),
            _ => false
        };
        if (!valid || scan.InputKind != (scan.Step == "QUANTITY" ? "MANUAL" : "BARCODE")) throw Conflict("WORK_SCAN_MISMATCH");
        var value = new MobileObservationV3(Guid.NewGuid(), a.ActorId, state.Device!, task.ExecutionId,
            task.ExecutionVersion, scan, scan.Raw);
        return new(state with { Accepted = [.. state.Accepted, value] }, "SCAN_ACCEPTED", value.Id);
    }

    private async Task<WorkChange> CompleteWork(OperationsAccessV1 a, MobileWorkStateV3 state,
        MobileWorkCommandV3 c, byte[] input, CancellationToken ct)
    {
        var task = state.Task;
        var completion = c.Completion!;
        if (completion.ProfileDigest != task.Profile.Digest) throw Conflict("WORK_PROFILE_CHANGED");
        if (completion.AcceptedScanRefs == null || !completion.AcceptedScanRefs.SequenceEqual(state.Accepted.Select(x => x.Id))
            || !task.Profile.RequiredSteps.SequenceEqual(state.Accepted.Select(x => x.Scan.Step))
            || state.Accepted.Any(x => x.Actor != a.ActorId || x.Device != state.Device || x.Execution != task.ExecutionId
                || x.Generation != task.ExecutionVersion || x.Scan.ProfileDigest != completion.ProfileDigest))
            throw Conflict("WORK_SCANS_INCOMPLETE");
        if (task.Source.Kind == "MOVE" && Quantity(completion.Quantity) != Quantity(state.Accepted.Last().Normalized)
            || task.Source.Kind == "LABEL" && completion.Quantity != null) throw Conflict("WORK_QUANTITY_MISMATCH");
        if (state.ActiveCopy != null) await CheckFile(a, state.ActiveCopy.Content, true, ct);
        var intent = new MobileOwnerIntentV3(c.OperationId, Guid.NewGuid(), MainOwnerOperationJournalV1.Digest(input),
            task.WorkIntentRoot, task.ExecutionId, completion.AcceptedScanRefs, "REQUIRED_FENCED");
        if (task.Print != null) return await ObservePrint(a, state, intent, ct);
        // 当前没有具备精确查询和最终资格的数量适配器，不调用旧 MOVE，也不扣减或释放份额。
        return new(state with { Intent = intent }, intent.Knowledge, OwnerKey: intent.OwnerCommandKey);
    }
}
