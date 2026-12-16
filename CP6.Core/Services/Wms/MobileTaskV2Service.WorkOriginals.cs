using System.Text;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pub;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.MobileWorkProtocolV3;

namespace CP6.Core.Services.Wms;

public sealed partial class MobileTaskV2Service
{
    private async Task CheckFile(OperationsAccessV1 access, FileContentRefV1 reference, bool newUse, CancellationToken ct)
    {
        if (_workFiles == null) throw Fenced();
        if (reference == null || reference.Owner != FileContentBytesV1.Owner || reference.Id == Guid.Empty
            || reference.Version != "1" || reference.HashAlgorithm != "SHA256" || reference.Digest?.Length != 64
            || reference.ByteLength <= 0 || !Text(reference.MediaType, 256)) throw Invalid("WORK_FILE_REFERENCE_INVALID");
        if (!EngineeringBaselineSourceFenceV1.Active(_db)) await EngineeringBaselineSourceFenceV1.Begin(_db, ct);
        var current = newUse ? await _workFiles.ReadPriceOriginalAsync(access, reference.Id, ct)
            : await _workFiles.ReadOwnedAsync(access, reference.Id, ct);
        if (current.TenantId != _db.CurrentTenantId || current.ContentRef != reference) throw Conflict("WORK_FILE_CHANGED");
    }

    private async Task<WorkChange> ChangeCopy(OperationsAccessV1 a, MobileWorkStateV3 state, MobileWorkCommandV3 command,
        CancellationToken ct)
    {
        var input = command.Copy!;
        if (input.CopyId == Guid.Empty || input.Content == null) throw Invalid();
        var old = state.ActiveCopy;
        if (old != null) await CheckFile(a, old.Content, false, ct);
        if (command.Action == "seal-copy")
        {
            if (old?.CopyId != input.CopyId || old.Content != input.Content || input.Replaces != null)
                throw Conflict("WORK_COPY_CHANGED");
            return new(state with { ActiveCopy = null }, "COPY_SEALED",
                Copy: old with { SealedBy = command.OperationId, Status = "SEALED" });
        }
        if (command.Action == "adopt-copy" && (old != null || input.Replaces != null)
            || command.Action == "replace-copy" && (old == null || input.Replaces != old.CopyId || old.Content == input.Content))
            throw Conflict("WORK_COPY_CHANGED");
        if (await WorkStore.Entries().AnyAsync(x => x.CopyId == input.CopyId, ct))
        {
            if (!await a.VisibleWork(WorkStore.Entries()).AnyAsync(x => x.TaskId == state.Task.Id && x.CopyId == input.CopyId, ct))
                throw Hidden();
            throw Conflict("WORK_COPY_ID_USED");
        }
        await CheckFile(a, input.Content, true, ct);
        var copy = new MobileCopyV3(state.Task.Id, input.CopyId, input.Content, input.Replaces, command.OperationId, null, "ACTIVE");
        return new(state with { ActiveCopy = copy }, old == null ? "COPY_ADOPTED" : "COPY_REPLACED", Copy: copy);
    }

    public Task<MobileCopyV3> WorkCopyAsync(Guid taskId, Guid copyId, CancellationToken ct = default) =>
        WorkTransaction(false, async (a, token) =>
        {
            var current = await CurrentWork(a, taskId, token);
            var history = a.VisibleWork(WorkStore.Entries()).Where(x => x.TaskId == taskId);
            var issued = await history.SingleOrDefaultAsync(x => x.CopyId == copyId, token) ?? throw Hidden();
            var copy = issued.Read().ActiveCopy ?? throw Fenced();
            await CheckFile(a, copy.Content, false, token);
            if (current.ActiveCopy?.CopyId == copyId)
            {
                try { await CheckFile(a, copy.Content, true, token); }
                catch (OrderPriceCorrectionException e) when (e.Message == "FILE_CONTENT_NOT_AVAILABLE")
                { return copy with { Status = "UNAVAILABLE" }; }
                return copy;
            }
            var seal = await history.Where(x => x.Revision > issued.Revision && x.Seals == copyId)
                .Select(x => x.Operation).SingleAsync(token);
            return copy with { Status = "SEALED", SealedBy = seal };
        }, ct);

    private async Task<MobilePrintV3> BindPrint(OperationsAccessV1 a, MobileWorkSourceV3 source, string root, Guid operation,
        CancellationToken ct)
    {
        await a.ActionAsync(OperationsOwnerV1.Mobile, "label-print", ct);
        await _db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."T_LabelJob" IN SHARE MODE""", ct);
        var job = await _db.LabelJobs.AsNoTracking().SingleOrDefaultAsync(x => !x.IsDeleted
            && x.OperationId == operation && x.WarehouseCd == source.WarehouseCd, ct) ?? throw Hidden();
        var frame = await _db.TaskCommandReceipts.AsNoTracking().SingleOrDefaultAsync(x => x.OperationId == operation
            && x.CommandName == "label-create" && x.TaskNo == job.JobNo, ct) ?? throw Fenced();
        var original = ReadLabelFrame(frame, job);
        if (original.Format is not ("ZPL" or "PDF") || string.IsNullOrEmpty(original.TemplateBody)
            || original.RequestedDeviceId == null || original.RequestedDeviceId != job.RequestedDeviceId)
            throw Fenced();
        // 旧协议没有可验证的多份合同，只采用一份、明确设备且已有冻结原件的作业。
        return new(job.Id, job.JobNo, Digest(new { root, source.Purpose }), BytesDigest(original.TemplateBody),
            BytesDigest(original.PayloadJson), 1, null, null, "NOT_OBSERVED", "UNPROVEN");
    }

    private static string BytesDigest(string value) => MainOwnerOperationJournalV1.Digest(Encoding.UTF8.GetBytes(value));

    private static LabelJobDto ReadLabelFrame(TaskCommandReceipt frame, LabelJob job)
    {
        var value = LabelReceiptV1.Read(frame.ResultJson, job.JobNo);
        using var envelope = JsonDocument.Parse(frame.ResultJson);
        if (!envelope.RootElement.TryGetProperty("Protocol", out _)) throw Fenced();
        if (value.OperationId != job.OperationId || value.WarehouseCd != job.WarehouseCd
            || value.TemplateName != job.TemplateName || value.PayloadJson != job.PayloadJson
            || value.RequestedDeviceId != job.RequestedDeviceId) throw Fenced();
        return value;
    }

    private async Task RequirePrintUnclaimed(MobileWorkTaskV3 task, CancellationToken ct)
    {
        var print = task.Print!;
        await _db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."T_LabelJob" IN SHARE MODE""", ct);
        var pending = await _db.LabelJobs.AsNoTracking().AnyAsync(job => job.Id == print.JobId
            && job.JobNo == print.JobNo && job.OperationId == task.Source.LabelOperationId
            && job.WarehouseCd == task.Source.WarehouseCd && !job.IsDeleted
            && job.Status == LabelJobStatus.Pending && job.AttemptCount == 0, ct);
        if (!pending || await _db.TaskCommandReceipts.AsNoTracking().AnyAsync(r => r.TaskNo == print.JobNo
            && (r.CommandName == "label-claim" || r.CommandName == "label-complete" || r.CommandName == "label-fail"), ct))
            throw Conflict("WORK_QUERY_ORIGINAL_ONLY");
    }

    private async Task<WorkChange> ObservePrint(OperationsAccessV1 a, MobileWorkStateV3 state, MobileOwnerIntentV3 intent,
        CancellationToken ct)
    {
        var print = state.Task.Print!;
        var source = state.Task.Source;
        var bound = await BindPrint(a, source, state.Task.WorkIntentRoot, source.LabelOperationId!.Value, ct);
        if (bound != print) throw Conflict("WORK_LABEL_CHANGED");
        var job = await _db.LabelJobs.AsNoTracking().SingleAsync(x => x.Id == print.JobId, ct);
        if (job.RequestedDeviceId != state.Device) throw Hidden();
        var frames = await _db.TaskCommandReceipts.AsNoTracking().Where(x => x.TaskNo == job.JobNo
            && (x.CommandName == "label-claim" || x.CommandName == "label-complete" || x.CommandName == "label-fail")).ToArrayAsync(ct);
        var claims = frames.Where(x => x.CommandName == "label-claim").ToArray();
        if (job.Status == LabelJobStatus.Pending && frames.Length == 0 && job.AttemptCount == 0)
            return new(state with { Intent = intent }, "REQUIRED_FENCED", OwnerKey: intent.OwnerCommandKey);
        // 已有原生受理时，缺失、矛盾或无法精确查询的设备结果只能留待调查，不重新调用打印端。
        var claim = claims.Length == 1 ? claims[0] : null;
        var gateway = "UNKNOWN";
        if (claim != null && job.AttemptCount == 1)
        {
            var result = ReadLabelFrame(claim, job);
            if (result.Status == LabelJobStatus.Printing && result.AttemptCount == 1
                && BytesDigest(result.TemplateBody) == print.TemplateDigest)
            {
                var finish = frames.Length == 2 ? frames.SingleOrDefault(x => x.CommandName == "label-complete") : null;
                if (frames.Length == 2 && finish != null && job.Status == LabelJobStatus.Completed)
                {
                    var ack = ReadLabelFrame(finish, job);
                    if (ack.Status == LabelJobStatus.Completed && ack.AttemptCount == 1 && BytesDigest(ack.TemplateBody) == print.TemplateDigest)
                        gateway = "ACKNOWLEDGED";
                }
            }
        }
        // 原 V2 没有写前设备 submissionKey；不得用任务键或事后生成的键冒充。
        var key = claim?.OperationId ?? source.LabelOperationId!.Value;
        var status = intent.Observe("LABEL", "UNKNOWN");
        return new(state with { Intent = intent with { Knowledge = status, OwnerCommandKey = key },
            Task = state.Task with { Status = status, SourceSyncStatus = "UNKNOWN",
                Print = print with { Attempt = claim?.OperationId, Gateway = gateway } } }, status, OwnerKey: key);
    }

    public Task<MobileOutcomeV3> WorkOutcomeAsync(Guid operationId, CancellationToken ct = default) =>
        WorkTransaction(false, async (a, token) =>
        {
            var original = await FindWorkOriginal(a, operationId, null, token) ?? throw Hidden();
            if (original.Action != "complete") throw Hidden();
            var row = await a.VisibleWork(WorkStore.Entries()).SingleAsync(x => x.Operation == operationId, token);
            var state = row.Read();
            var intent = state.Intent ?? throw Fenced();
            if (intent.OperationId != original.OperationId || intent.OwnerCommandKey != original.OwnerCommandKey
                || intent.Root != original.Task.WorkIntentRoot || intent.ExecutionId != original.Task.ExecutionId)
                throw Fenced();
            var print = original.Task.Print;
            if (print != null && intent.Knowledge == "OUTCOME_UNKNOWN")
            {
                // 仅依据原作业和原领取键观察迟到的网关回执。历史命令、设备派送以及实物资格均不改变。
                var pending = print with { Attempt = null, Gateway = "NOT_OBSERVED" };
                try
                {
                    var observed = await ObservePrint(a, state with { Task = state.Task with { Print = pending } }, intent, token);
                    if (observed.OwnerKey == intent.OwnerCommandKey && observed.State.Task.Print?.Attempt == print.Attempt
                        && observed.Outcome == "OUTCOME_UNKNOWN") print = observed.State.Task.Print;
                }
                catch (OrderPriceCorrectionException e) when (e.Message is "REQUIRED_FENCED" or "WORK_LABEL_CHANGED" or "LABEL_RECEIPT_UNAVAILABLE")
                {
                    // 已受理之后缺件仍返回原未知，不换键或推断未打印。
                }
            }
            return new MobileOutcomeV3(operationId, row.TaskId, intent.OwnerCommandKey, intent.Digest, intent.Root,
                intent.ExecutionId, intent.Knowledge, print);
        }, ct);
}
