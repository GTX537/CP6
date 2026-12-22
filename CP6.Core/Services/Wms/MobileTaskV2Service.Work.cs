using System.Text;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.MobileWorkProtocolV3;

namespace CP6.Core.Services.Wms;

public sealed partial class MobileTaskV2Service
{
    private MobileWorkStoreV3 WorkStore => new(_db);

    private async Task<T> WorkTransaction<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        try
        {
            return await EngineeringIterationService.RetrySerialization(() => Owner.ExecuteAsync(
                OperationsOwnerV1.Mobile, "view", write, body, ct), ct, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Hidden(); }
    }

    private async Task<MobileWorkStateV3> CurrentWork(OperationsAccessV1 access, Guid id, CancellationToken ct)
    {
        var row = await access.VisibleWork(WorkStore.Heads()).SingleOrDefaultAsync(x => x.TaskId == id, ct) ?? throw Hidden();
        var state = row.Read();
        if (state.Task.Print != null) await access.ActionAsync(OperationsOwnerV1.Mobile, "label-print", ct);
        return state;
    }

    public Task<MobileWorkTaskV3> WorkAsync(Guid taskId, CancellationToken ct = default) =>
        WorkTransaction(false, async (a, token) => (await CurrentWork(a, taskId, token)).Task, ct);

    public Task<IReadOnlyList<MobileWorkTaskV3>> ListWorkAsync(int page, bool openOnly, CancellationToken ct = default) =>
        WorkTransaction<IReadOnlyList<MobileWorkTaskV3>>(false, async (a, token) =>
        {
            var rows = a.VisibleWork(WorkStore.Heads());
            try { await a.ActionAsync(OperationsOwnerV1.Mobile, "label-print", token); }
            catch (OrderPriceCorrectionException e) when (e.Status == 403) { rows = rows.Where(x => x.Kind != "LABEL"); }
            if (openOnly) rows = rows.Where(x => x.Status != "COMPLETED" && x.Status != "CANCELLED"
                && (x.AssignedTo == null || x.AssignedTo == a.Actor));
            var visible = await rows.OrderBy(x => x.TaskId).Skip((Math.Clamp(page, 1, 1000000) - 1) * 50)
                .Take(50).ToArrayAsync(token);
            return visible.Select(row => row.Read().Task).ToArray();
        }, ct);

    private async Task<MobileWorkReceiptV3?> FindWorkOriginal(OperationsAccessV1 a, Guid operation, byte[]? input, CancellationToken ct)
    {
        var row = await a.VisibleWork(WorkStore.Entries()).SingleOrDefaultAsync(x => x.Operation == operation, ct);
        if (row == null) return null;
        if (row.JobId != null) await a.ActionAsync(OperationsOwnerV1.Mobile, "label-print", ct);
        var (original, frame) = await WorkStore.Original(row, a.ActorId, ct);
        if (original.Copy != null) await CheckFile(a, original.Copy.Content, false, ct);
        if (input != null && !MainOwnerOperationJournalV1.Matches(frame, input)) throw Conflict("WORK_OPERATION_CONFLICT");
        return original;
    }

    public Task<MobileWorkReceiptV3> WorkOriginalAsync(Guid operationId, CancellationToken ct = default) =>
        WorkTransaction(false, async (a, token) => await FindWorkOriginal(a, operationId, null, token) ?? throw Hidden(), ct);

    public async Task<MobileWorkReceiptV3> ExecuteWorkAsync(Guid? target, JsonElement body, string? signature,
        CancellationToken ct = default)
    {
        var command = Decode(body);
        var raw = body.GetRawText();
        // 强类型值按规范序列化，保留可选字段的出现集合，避免缺字段与显式 null 被折叠。
        var input = MainOwnerOperationJournalV1.Encode(new { target, command, fields = PresentFields(body) });
        try
        {
            return await WorkTransaction(true, async (a, token) =>
            {
                var prior = await FindWorkOriginal(a, command.OperationId, input, token);
                if (prior != null) return prior;
                // 不可披露的已用键也不允许重新登记，冲突详情只在当前可读范围内给出。
                if (await WorkStore.Entries().AnyAsync(x => x.Operation == command.OperationId, token)) throw Hidden();
                var action = Permission(command);
                if (target != command.TaskId) throw Invalid();
                var writer = await a.ActionAsync(OperationsOwnerV1.Mobile, action, token);
                writer.WorkFields(true);
                var state = target is Guid id ? await CurrentWork(a, id, token) : await CreateWork(a, command.Source!, token);
                var task = state.Task;
                if (target != null)
                {
                    if (task.Status is "OUTCOME_UNKNOWN" or "COMPLETION_PENDING" or "RECOVERY_REQUIRED")
                        throw Conflict("WORK_QUERY_ORIGINAL_ONLY");
                    if (command.ExpectedTag != task.Tag || command.ExecutionId != task.ExecutionId
                        || command.ExecutionVersion != task.ExecutionVersion) throw Conflict("WORK_STALE");
                    if (task.Status is "CANCELLED" or "COMPLETED") throw Conflict("WORK_CLOSED");
                }
                if (command.DeviceId != null)
                {
                    Task Check(CancellationToken t) => RequireWorkDevice(a, command.DeviceId, task.Source, raw, signature, t);
                    await Check(token);
                    a.AtCommit(Check);
                }
                else if (command.Action is "create" or "assign" or "adopt-copy" or "replace-copy")
                    await writer.RequireWorkLocation(task.Source, target == null, null, token);

                if (command.Action is not ("cancel" or "pause") &&
                    await FeatureGate.Blocks(_db, task.Source.WarehouseCd, task.Source.Kind == "MOVE", token))
                    throw Conflict("FEATURE-DRAIN-REQUIRED");
                var next = await ChangeWork(a, state, command, input, token);
                var revision = checked(task.Revision + 1);
                var saved = next.State with { Task = next.State.Task with
                    { Revision = revision, Tag = $"MW3:{task.Id:D}:{revision}:{Guid.NewGuid():N}" } };
                var result = new MobileWorkReceiptV3(command.OperationId, command.Action, command.ExpectedTag, saved.Task,
                    next.Outcome, 0, next.ScanId, next.Copy, next.OwnerKey);
                await WorkStore.Append(a, command, input, saved, result, token);
                return result;
            }, ct);
        }
        catch (OrderPriceCorrectionException unknown) when (unknown.Message == "OPERATIONS_OUTCOME_UNKNOWN")
        {
            // 丢失 COMMIT 响应时只开新的读事务。任何未观察到的结果都不能推导为回滚。
            var original = await WorkTransaction(false, (a, t) => FindWorkOriginal(a, command.OperationId, input, t), ct);
            if (original != null) return original;
            throw;
        }
    }

    private static IEnumerable<string> PresentFields(JsonElement value, string prefix = "")
    {
        if (value.ValueKind != JsonValueKind.Object) yield break;
        foreach (var field in value.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            var name = prefix + field.Name;
            yield return name;
            foreach (var child in PresentFields(field.Value, name + ".")) yield return child;
        }
    }

    private async Task RequireWorkDevice(OperationsAccessV1 a, string device, MobileWorkSourceV3 source,
        string raw, string? signature, CancellationToken ct)
    {
        var user = _workHttp?.HttpContext?.User;
        var jti = user?.FindFirst("jti")?.Value;
        if (user?.Identity?.IsAuthenticated != true || string.IsNullOrEmpty(jti) || user.HasClaim(x => x.Type == "impersonator_id")
            || string.IsNullOrWhiteSpace(signature)) throw Hidden();
        var session = await new AuthenticationInteractionStoreV1(_db).ReadSessionAsync(jti, ct);
        if (session is not { Rejected: false }) throw Hidden();
        var evidence = session.Parse();
        if (evidence.Restricted || evidence.Primary.UserId != a.ActorId || evidence.Primary.TenantId != _db.CurrentTenantId
            || evidence.OriginalExpiresAtUtc <= DateTimeOffset.UtcNow || evidence.Device?.DeviceId != device
            || evidence.Device.ClientKind is not ("Windows" or "Android") || evidence.Device.RegistrationVersion == "unregistered")
            throw Hidden();
        try { await new AuthenticationDeviceAuthorityV1(_db).ValidateAsync(evidence, ct); }
        catch (InvalidOperationException e) when (e.Message is "REAUTH_REQUIRED" or "AUTHENTICATION_DENIED") { throw Hidden(); }
        var current = await _db.ClientDevices.AsNoTracking().SingleOrDefaultAsync(x => x.DeviceId == device
            && x.TenantId == _db.CurrentTenantId && !x.IsDeleted && x.Status == ClientDeviceStatus.Active, ct);
        if (current == null || current.Platform != evidence.Device.ClientKind || current.WarehouseCd != source.WarehouseCd)
            throw Hidden();
        if (source.Kind == "LABEL" && !await _db.LabelJobs.AsNoTracking().AnyAsync(x => !x.IsDeleted
            && x.OperationId == source.LabelOperationId && x.RequestedDeviceId == device && x.WarehouseCd == source.WarehouseCd, ct))
            throw Hidden();
        await a.RequireWorkLocation(source, false, current.AreaCd, ct);
        var message = Encoding.UTF8.GetBytes($"{Contract}\n{_db.CurrentTenantId:D}\n{a.ActorId:D}\n{raw}");
        byte[] signed;
        try { signed = Convert.FromBase64String(signature); }
        catch (FormatException) { throw Hidden(); }
        if (!ClientDeviceService.VerifyRsa(current.PublicKey, message, signed)
            && !ClientDeviceService.VerifyEcdsa(current.PublicKey, message, signed)) throw Hidden();
    }
}
