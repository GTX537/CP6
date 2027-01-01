using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Transfer.TransferEnvironmentStoreV1;
using static CP6.Core.Services.Wms.Transfer.TransferManagedStoreV1;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Wms.Transfer;

public sealed partial class TransferRequestOwnerV1
{
    // 上限取有十份占用实测的最大档。超过时拒绝整个请求，不在服务内拆出第二次执行。
    internal const int ManagedLineLimit = 50;
    internal ITransferManagedRulesV1? ManagedRules { get; init; }

    private static OrderPriceCorrectionException HiddenManaged() => Error("TRANSFER_NOT_FOUND", 404);

    private async Task<T> Managed<T>(bool write,
        Func<OperationsAccessV1, TransferEnvironmentRegistrationV1, TransferManagedStoreV1, CancellationToken, Task<T>> body,
        CancellationToken ct)
    {
        Task<T> Attempt() => Authority.ExecuteAsync(OperationsOwnerV1.TransferRequest, "query", write, async (a, t) =>
        {
            await a.RequireManagedTransferScope(t);
            var registration = await EnvironmentStore().Acquire(a, t);
            return await body(a, registration, new(db, registration.Original.Deployment), t);
        }, ct, managedTransfer: write);
        return await RunManaged(Attempt, write, ct);
    }

    private static async Task<T> RunManaged<T>(Func<Task<T>> attempt, bool write, CancellationToken ct)
    {
        try { return write ? await StockProfileExecutorV1.RetryPosting(attempt, ct) : await attempt(); }
        catch (OrderPriceCorrectionException ex) when (ex.Status is 401 or 403 or 404 &&
            ex.Message is not ("TRANSFER_INDEPENDENT_APPROVER_REQUIRED" or "TRANSFER_INDEPENDENT_CONFIRMATION_REQUIRED"))
        { throw HiddenManaged(); }
        catch (ScopeAuthorizationExceptionV1 ex) when (ex.Message is "SCOPE_AUTHORITY_CHANGED" or "SCOPE_MAPPING_DISABLED")
        { throw HiddenManaged(); }
        catch (InvalidOperationException ex) when (ex.Message is "SOURCE_BUDGET_CONFLICT" or "TRANSFER_SOURCE_STALE"
            or "TRANSFER_SOURCE_IDENTITY_CONFLICT" or "TRANSFER_SOURCE_VERSION_CONFLICT" or "TRANSFER_SOURCE_NOT_OPEN"
            or "TRANSFER_SOURCE_BINDING_CLOSED" or "TRANSFER_SOURCE_CLOSED")
        { throw Error(ex.Message, 409); }
    }

    private async Task ManagedVisible(OperationsAccessV1 a, TransferManagedViewV1 view, CancellationToken ct)
    {
        await CheckManagedVisibility(a, view, ct);
        a.AtCommit(t => CheckManagedVisibility(a, view, t));
    }

    private async Task CheckManagedVisibility(OperationsAccessV1 a, TransferManagedViewV1 view, CancellationToken ct)
    {
        if (view.Deployment != EnvironmentStore().Deployment()) throw HiddenManaged();
        var pools = view.Lines.SelectMany(l => l.StockRows).Distinct().ToArray();
        var locations = view.Lines.SelectMany(l => new[] { l.Route.Origin.LocationId,
            l.Route.Destination.LocationId, l.Route.Transit.LocationId }).Distinct().ToArray();
        var reader = await a.SourceAsync(OperationsOwnerV1.Stock, ct);
        await a.RequireReplenishPlanningDocument(view.CreatorId, view.DepartmentId, ct);
        if (await a.TransferLocations().CountAsync(x => locations.Contains(x.Id), ct) != locations.Length)
            throw HiddenManaged();
        await StockQuantityControlV1.RequireReadablePools(reader, pools, ct);
        var roots = view.Lines.Where(l => l.Identity != null).Select(l => l.Route.Origin.RootId)
            .Concat(view.Stages.Where(s => s.Move != null).SelectMany(s => s.Lines).Select(p => p.RootId)).Distinct().ToArray();
        if (roots.Length != 0)
        {
            await StockIqcStoreV1.RequireReadableHistory(db, reader, roots, await StockCommittedCutV1.Capture(db, ct), ct);
            var movements = view.Stages.SelectMany(s => s.Move?.Movements ?? []).Distinct().ToArray();
            if (movements.Length != 0 &&
                await reader.InventoryTransactions().CountAsync(row => movements.Contains(row.Id), ct) != movements.Length)
                throw HiddenManaged();
        }
    }

    private async Task<TransferManagedResultV1> ManagedOriginal(OperationsAccessV1 a, Journal.Original? saved,
        byte[]? input, bool alias, CancellationToken ct)
    {
        if (saved == null || saved.Actor != a.ActorId || saved.Contract != JournalContract || saved.State != "COMMITTED")
            throw HiddenManaged();
        var result = JsonSerializer.Deserialize<TransferManagedResultV1>(saved.Result)!;
        if (saved.Objects is not [var id] || id != result.Request.Id ||
            !await new TransferManagedStoreV1(db, EnvironmentStore().Deployment()).Committed(result, ct))
            throw HiddenManaged();
        await ManagedVisible(a, result.Request, ct);
        if (input != null && !Journal.Matches(saved, input))
            throw Error(alias ? "TRANSFER_DRAFT_CONFLICT" : "ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
        return result;
    }

    public Task<TransferManagedViewV1> ReadManagedAsync(Guid id, CancellationToken ct = default) =>
        Managed(false, async (a, _, store, t) =>
        {
            var view = await store.Current(id, t);
            await ManagedVisible(a, view, t);
            return view with { Planning = await store.PlanningReceived(view, t) };
        }, ct);

    public Task<TransferManagedResultV1> ManagedOperationAsync(Guid operation, CancellationToken ct = default) =>
        Managed(false, async (a, _, _, t) =>
        {
            var saved = await new Journal(db).ReadCommitted(JournalOwner, operation, t);
            return await ManagedOriginal(a, saved, null, false, t);
        }, ct);

    public Task<MatEvidence> ReadManagedMatLinkAsync(Guid source, CancellationToken ct = default) =>
        Managed(false, async (a, registration, _, t) =>
        {
            var rule = await CurrentManagedRule(a, registration, source, t);
            if (rule.Kind is not ("WO" or "MATERIAL_OBLIGATION" or "MAT_ISSUE" or "MAT_RETURN")
                || rule.MatLink is not { Ref.Owner: "MES_MAT" } link || string.IsNullOrWhiteSpace(link.Ref.Id)
                || string.IsNullOrWhiteSpace(link.Ref.Version) || !ManagedDigest(link.Digest)) throw HiddenManaged();
            await StockQuantityControlV1.RequireReadablePools(await a.SourceAsync(OperationsOwnerV1.Stock, t), rule.StockRows, t);
            await ValidateManagedRules(a, registration, [rule], t);
            return link;
        }, ct);

    public Task<TransferManagedResultV1> CreateManagedAsync(TransferManagedCreateV1 input, CancellationToken ct = default)
    {
        Command(input.OperationId, input.Reason);
        var c = OperationsOwnerV1.Freeze(input);
        if (string.IsNullOrWhiteSpace(c.DraftKey) || c.DraftKey.Length > 200) throw Error("TRANSFER_DRAFT_KEY_INVALID", 400);
        c = c with { Lines = ManagedInputs(c.Lines) };
        // 命令号是日志槽的键。创建正文去掉该键后用于同一主体和草稿的别名核对。
        return WriteManaged(c.OperationId, "add", c.DraftKey, new { Action = "CREATE", Command = c with { OperationId = Guid.Empty } },
            async (a, registration, _, t) => new(c.OperationId, await CreateManagedDraft(a, registration, c, t)), ct);
    }

    private static TransferManagedLineInputV1[] ManagedInputs(TransferManagedLineInputV1[] lines)
    {
        if (lines is not { Length: > 0 and <= ManagedLineLimit } || lines.Any(l => l?.Request == null || l.Route == null))
            throw Error("TRANSFER_LINES_INVALID", 400);
        var ordered = Inputs(lines.Select(l => l.Request).ToArray());
        var byKey = lines.ToDictionary(l => l.Request.ClientLineKey, StringComparer.Ordinal);
        return ordered.Select(l =>
        {
            var line = byKey[l.ClientLineKey];
            return line with { Route = CanonicalManagedRoute(line.Route) };
        }).ToArray();
    }

    public Task<TransferManagedResultV1> EditManagedAsync(Guid id, TransferManagedEditV1 input, CancellationToken ct = default)
    {
        Command(input.OperationId, input.Reason);
        var c = OperationsOwnerV1.Freeze(input);
        c = c with { Lines = ManagedInputs(c.Lines) };
        return WriteManaged(c.OperationId, "edit", null, new { Action = "EDIT", Id = id, Command = c },
            (a, registration, store, t) => EditManagedDraft(a, registration, store, id, c, t), ct);
    }

    public Task<TransferManagedResultV1> DecideManagedAsync(Guid id, string action, TransferManagedDecisionV1 input,
        CancellationToken ct = default)
    {
        Command(input.OperationId, input.Reason);
        if (action is "ISSUE" or "PREPARE" or "EXECUTE")
            return MoveManaged(id, action, OperationsOwnerV1.Freeze(input), ct);
        var permission = action switch
        {
            "SUBMIT" => "submit", "APPROVE" or "REJECT" => "approve", "WITHDRAW" => "withdraw",
            "ALLOCATE" or "MARK_UNKNOWN" => "managed-stage", "STOP" or "STOP_STAGE" => "managed-stop",
            "NO_EFFECT" => "managed-confirm", _ => throw Error("TRANSFER_ACTION_INVALID", 400)
        };
        var c = OperationsOwnerV1.Freeze(input);
        if (c.Lines == null || c.Lines.Length > ManagedLineLimit || c.Lines.Any(l => l == null)
            || (action == "ALLOCATE") != (c.Lines.Length > 0)
            || (action is "STOP_STAGE" or "MARK_UNKNOWN" or "NO_EFFECT") != c.StageId.HasValue)
            throw Error("TRANSFER_COMMAND_INVALID", 400);
        c = c with { Lines = c.Lines.OrderBy(l => l.RequestLineId).ThenBy(l => l.RequestFrom, StringComparer.Ordinal)
            .ThenBy(l => l.StockId).ToArray() };
        return WriteManaged(c.OperationId, permission, null, new { Action = action, Id = id, Command = c },
            async (a, registration, store, t) => new(c.OperationId, await ChangeManaged(a, registration, store, id, action, c, t)), ct);
    }

    private async Task RequireUnreserved(OperationsAccessV1 a, TransferManagedStoreV1 store, Guid operation,
        CancellationToken ct)
    {
        if (await store.ReservedBy([operation], ct) is not { } request) return;
        var view = await store.Current(request, ct);
        await CheckManagedVisibility(a, view, ct);
        throw Error("TRANSFER_OPERATION_RESERVED", 409);
    }

    private Task<TransferManagedResultV1> WriteManaged(Guid operation, string permission, string? draft, object command,
        Func<OperationsAccessV1, TransferEnvironmentRegistrationV1, TransferManagedStoreV1, CancellationToken, Task<TransferManagedResultV1>> change,
        CancellationToken ct)
    {
        var bytes = Journal.Encode(command);
        if (bytes.Length > 2 * 1024 * 1024) throw Error("TRANSFER_BODY_TOO_LARGE", 413);
        return Managed(true, async (a, registration, store, t) =>
        {
            await store.LockCommand(operation, a.ActorId, draft, t);
            var journal = new Journal(db);
            if (await journal.ReadCommitted(JournalOwner, operation, t) is { } original)
                return await ManagedOriginal(a, original, bytes, false, t);
            TransferManagedResultV1 result;
            if (draft != null && await store.Creation(a.ActorId, draft, t) is { } first)
            {
                result = await ManagedOriginal(a, await journal.ReadCommitted(JournalOwner, first, t), bytes, true, t);
                await RequireUnreserved(a, store, operation, t);
            }
            else
            {
                await a.ActionAsync(OperationsOwnerV1.TransferRequest, permission, t);
                if (draft != null) await RequireUnreserved(a, store, operation, t);
                result = await change(a, registration, store, t);
                if (result.Outcome != "NO_CHANGE") await store.Append(result, t);
            }
            // 等值命令没有自己的业务修订，单独记录顶层事务，排除保存点内的自写。
            object audit = result.Outcome == "NO_CHANGE"
                ? new { permission, result.Request.Revision, result.Outcome, writerXid = await store.WriterXid(t) }
                : new { permission, result.Request.Revision, originalOperation = result.OperationId };
            await journal.Store(JournalOwner, JournalContract, operation, a.ActorId, bytes, result, [result.Request.Id],
                audit, t);
            return result;
        }, ct);
    }
}
