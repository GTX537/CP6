using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Mes.WorkOrderTechnicalNoticeV1;

namespace CP6.Core.Services.Mes;

public sealed class WorkOrderTechnicalInboxV1(CP6Context db, OperationsOwnerV1 owner, IWorkOrderService workOrders,
    ScopeAuthorizationFenceV1 fence, TimeProvider? time = null)
{
    internal const string Responses = "Main.Mes.WorkOrderTechnicalResponse.v1";
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private MainOwnerOperationJournalV1 Journal => new(db);
    private WorkOrderService Work => workOrders is WorkOrderService service && service.Owns(db)
        ? service : throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
    private static OrderPriceCorrectionException Fail(string code, int status) => new(code, status);
    private static OrderPriceCorrectionException Missing() => Fail("RESOURCE_NOT_FOUND", 404);
    private static OrderPriceCorrectionException Unknown() => Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);

    internal async Task<T> Execute<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> run, CancellationToken ct)
    {
        if (!owner.Owns(db) || !fence.Owns(db)) throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
        try
        {
            return await EngineeringIterationService.RetrySerialization(() =>
                owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", write, async (access, t) =>
                {
                    var lease = await fence.AcquireAsync(t);
                    access.AtCommit(last => fence.ValidateAsync(lease, last));
                    return await access.ReadEngineeringSources(run, t);
                }, ct), ct, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Missing(); }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Status is 403 or 404) { throw Missing(); }
    }

    internal Task Lock(string kind, Guid id, CancellationToken ct)
    {
        var identity = $"{Receiver}/{db.CurrentTenantId:D}/{kind}/{id:D}";
        return OwnerAdmissionLocksV1.Hold(db, identity, () => db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({identity},0))
            """, ct), ct);
    }

    internal async Task<(WorkOrderIntakeReceiptV1 Receipt, WorkOrderManufacturingSnapshotV1 Snapshot)> ReadScope(
        OperationsAccessV1 access, Guid root, Guid snapshot, CancellationToken ct)
    {
        if (!access.OwnsContext(db)) throw Missing();
        await access.RequireWorkOrderIdentity(root, ct);
        await ResourceGateStoreV1.RequireNoLocalWrites(db, ["cp6_main_owner_v1.operations",
            "cp6_main_owner_v1.release_use_versions", "cp6_engineering_baseline_v1.release_intents"], ct);
        return await Work.ReadIntakeWithinOwner(access, root, snapshot, ct, committedOnly: true);
    }

    private static void Match(WorkOrderTechnicalNoticeV1 n, WorkOrderIntakeReceiptV1 receipt, WorkOrderManufacturingSnapshotV1 snapshot)
    {
        if (n.Scope != WorkOrderTechnicalScopeV1.FromIntake(receipt, snapshot))
            throw Fail("TECHNICAL_TARGET_MISMATCH", 409);
    }

    private static async Task WriteAccess(OperationsAccessV1 access, Guid root, string action, CancellationToken ct)
    {
        var writer = await access.ActionAsync(OperationsOwnerV1.Mes, action, ct);
        await writer.RequireWorkOrderIdentity(root, ct);
        writer.AtCommit(last => writer.RequireWorkOrderIdentity(root, last));
    }

    private WorkOrderTechnicalReceiptV1 Receipt(WorkOrderTechnicalNoticeV1 n, string digest, Guid operation,
        int version, string state, string reason, Guid actor) =>
        new(H46, Receiver, n.ReleaseId, n.Revision, n.TargetId, n.ScopeVersion, n.DeliveryId, n.Scope.RootId,
            digest, operation, version, state, reason, actor, clock.GetUtcNow());

    // 仅本地已登记的传输端可交付原字节。HTTP 不接受自报的发布、接收或就绪事实。
    internal Task<WorkOrderTechnicalReceiptV1> ReceiveAsync(byte[] input, CancellationToken ct)
    {
        var bytes = input.ToArray();
        var n = Decode(bytes);
        return Execute(true, async (access, t) =>
        {
            var root = n.Scope.RootId;
            var actual = await ReadScope(access, root, n.Scope.Snapshot.Id, t);
            await Lock("delivery", n.DeliveryId, t);
            var previous = await Journal.ReadCommitted(Receiver, n.DeliveryId, t);
            if (previous != null)
            {
                var first = DecodeReceipt(previous, root, n.DeliveryId, n.DeliveryId, Receiver, access.ActorId);
                if (!Matches(previous, bytes)) throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                Match(n, actual.Receipt, actual.Snapshot);
                return first;
            }
            await WriteAccess(access, root, "technical.receive", t);
            Match(n, actual.Receipt, actual.Snapshot);
            var receipt = Receipt(n, Digest(bytes), n.DeliveryId, 1, "RECEIVED", "工单技术原件已收存", access.ActorId);
            await Journal.Store(Receiver, Receiver, n.DeliveryId, access.ActorId, bytes, receipt, [root, n.DeliveryId],
                new { action = "technical.receive", access.ReadScopeVersion, n.Contract, n.DeliveryId }, t);
            return receipt;
        }, ct);
    }

    private static WorkOrderTechnicalReceiptV1 DecodeReceipt(Original row, Guid root, Guid delivery, Guid operation,
        string contract, Guid actor)
    {
        if (row.Actor != actor || !row.Objects.SequenceEqual([root, delivery])) throw Missing();
        if (row.Contract != contract || row.State != "COMMITTED" || row.Input is null || !Matches(row, row.Input) ||
            JsonSerializer.Deserialize<WorkOrderTechnicalReceiptV1>(row.Result) is not { } result ||
            result.Contract != H46 || result.Owner != Receiver || result.DeliveryId != delivery ||
            result.RootId != root || result.OperationId != operation || result.ActorId != actor ||
            result.RecordedAt == default || !ReleaseUsePolicy.Text(result.Reason)) throw Unknown();
        return result;
    }

    private sealed record Received(WorkOrderTechnicalNoticeV1 Notice, WorkOrderIntakeReceiptV1 Intake,
        WorkOrderManufacturingSnapshotV1 Snapshot, WorkOrderTechnicalReceiptV1[] History)
    {
        internal string Response => History.LastOrDefault(x => x.State is "ACCEPTED" or "REJECTED" or "NEEDS_DATA")?.State ?? "UNKNOWN";
    }

    private async Task<Received?> Load(OperationsAccessV1 access, Guid root, Guid delivery, CancellationToken ct,
        WorkOrderTechnicalNoticeV1? expected = null)
    {
        await access.RequireWorkOrderIdentity(root, ct);
        await ResourceGateStoreV1.RequireNoLocalWrites(db, ["cp6_main_owner_v1.operations"], ct);
        var row = await Journal.ReadCommitted(Receiver, delivery, ct);
        if (row == null) return null;
        var first = DecodeReceipt(row, root, delivery, delivery, Receiver, access.ActorId);
        var n = Decode(row.Input!);
        var actual = await ReadScope(access, root, n.Scope.Snapshot.Id, ct);
        Match(n, actual.Receipt, actual.Snapshot);
        if (expected != null && !Matches(row, Encode(expected))) throw Fail("TECHNICAL_TARGET_MISMATCH", 409);
        var history = new List<WorkOrderTechnicalReceiptV1> { first };
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT operation_id AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={db.CurrentTenantId} AND owner={Responses} AND object_ids=ARRAY[{root},{delivery}]
            """).ToArrayAsync(ct);
        foreach (var id in ids)
        {
            var prior = await Journal.ReadCommitted(Responses, id, ct) ?? throw Unknown();
            var result = DecodeReceipt(prior, root, delivery, id, Responses, access.ActorId);
            var command = JsonSerializer.Deserialize<WorkOrderTechnicalResponseV1>(prior.Input!) ?? throw Unknown();
            if (command.OperationId != id || command.DeliveryId != delivery || command.RootId != root ||
                command.PayloadDigest != first.PayloadDigest || command.ExpectedVersion != result.Version - 1 ||
                !ValidState(command.Action, result.State)) throw Unknown();
            history.Add(result);
        }
        var ordered = history.OrderBy(x => x.Version).ToArray();
        if (n.DeliveryId != delivery || first.State != "RECEIVED" || first.Version != 1 || first.PayloadDigest != row.Digest ||
            ordered.Where((r, index) => r.Version != index + 1 || r.PayloadDigest != first.PayloadDigest ||
                r.ReleaseId != n.ReleaseId || r.Revision != n.Revision || r.TargetId != n.TargetId ||
                r.ScopeVersion != n.ScopeVersion).Any()) throw Unknown();
        return new(n, actual.Receipt, actual.Snapshot, ordered);
    }

    private static bool ValidState(string action, string state) => (action, state) is
        ("ACCEPT", "ACCEPTED") or ("REJECT", "REJECTED") or ("REQUEST_DATA", "NEEDS_DATA") or
        ("REPORT_MISSING", "BLOCKED") or ("CHECK", "READY" or "BLOCKED");

    // 只核查工单级技术资料。任何缺项都不产生制造准入、现场应用或实际采用。
    private async Task<string?> Blocker(OperationsAccessV1 access, Received original, CancellationToken ct)
    {
        var n = original.Notice;
        var snapshot = original.Snapshot;
        if (clock.GetUtcNow() < n.From || clock.GetUtcNow() >= n.Until) return "TECHNICAL_WINDOW_CLOSED";
        if (snapshot.Operations.Length == 0 || snapshot.Operations.Any(o => o.Routing != o.FrozenUse.Routing ||
            o.Operation.OccurrenceId != o.FrozenUse.OccurrenceId || o.FrozenUse.Document is null)) return "MES_ROUTING_DOCUMENTS_REQUIRED";
        if (n.Requirements == "ROUTING_DOCUMENTS_MATERIALS" && snapshot.Materials.Length == 0) return "MES_MATERIALS_REQUIRED";
        try
        {
            var permit = await access.EngineeringObservation(async (a, t) =>
                await Work.HoldReleasedIntakeWithinOwner(a, await fence.AcquireAsync(t), original.Intake, snapshot, t), ct);
            if (n.From < permit.From || n.Until > permit.Until) return "TECHNICAL_WINDOW_MISMATCH";
            access.AtCommit(_ => clock.GetUtcNow() >= n.From && clock.GetUtcNow() < n.Until
                ? Task.CompletedTask : throw Fail("TECHNICAL_WINDOW_CLOSED", 409));
            return null;
        }
        // 原件披露已由 ReadScope 核实。缺少当前执行资格只阻塞准备，不抹除过去的检查。
        catch (OrderPriceCorrectionException error) when (error.Status == 403) { return "TECHNICAL_AUTHORITY_UNAVAILABLE"; }
        catch (OrderPriceCorrectionException error) when (error.Status is 409 or 412 or 422) { return error.Message; }
    }

    public Task<WorkOrderTechnicalReceiptV1> RespondAsync(WorkOrderTechnicalResponseV1 c, CancellationToken ct)
    {
        if (c == null || c.OperationId == Guid.Empty || c.RootId == Guid.Empty || c.DeliveryId == Guid.Empty ||
            !EngineeringProductValuesV1.ValidDigest(c.PayloadDigest) || !ReleaseUsePolicy.Text(c.Reason) ||
            c.ExpectedVersion < 1 || c.Action is not ("ACCEPT" or "REJECT" or "REQUEST_DATA" or "REPORT_MISSING" or "CHECK"))
            throw Fail("TECHNICAL_RESPONSE_INVALID", 400);
        return Execute(true, async (access, t) =>
        {
            await access.RequireWorkOrderIdentity(c.RootId, t);
            await Lock("response", c.OperationId, t);
            await Lock("delivery", c.DeliveryId, t);
            var original = await Load(access, c.RootId, c.DeliveryId, t) ?? throw Missing();
            var body = Encode(c);
            var prior = await Journal.ReadCommitted(Responses, c.OperationId, t);
            if (prior != null)
            {
                var result = DecodeReceipt(prior, c.RootId, c.DeliveryId, c.OperationId, Responses, access.ActorId);
                if (!Matches(prior, body)) throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                return original.History.Contains(result) ? result : throw Unknown();
            }
            var check = c.Action is "CHECK" or "REPORT_MISSING";
            var action = check ? "technical.check" : "technical.respond";
            await WriteAccess(access, c.RootId, action, t);
            if (original.History.Length != c.ExpectedVersion || original.History[0].PayloadDigest != c.PayloadDigest)
                throw Fail("TECHNICAL_RECEIPT_CHANGED", 412);
            if (original.Response == "REJECTED" || check != (original.Response == "ACCEPTED"))
                throw Fail("TECHNICAL_RESPONSE_CONFLICT", 409);
            var blocker = c.Action == "CHECK" ? await Blocker(access, original, t) : null;
            var state = c.Action switch
            {
                "ACCEPT" => "ACCEPTED", "REJECT" => "REJECTED", "REQUEST_DATA" => "NEEDS_DATA",
                "CHECK" when blocker == null => "READY", _ => "BLOCKED"
            };
            var receipt = Receipt(original.Notice, c.PayloadDigest, c.OperationId, c.ExpectedVersion + 1,
                state, blocker ?? c.Reason, access.ActorId);
            await Journal.Store(Responses, Responses, c.OperationId, access.ActorId, body, receipt, [c.RootId, c.DeliveryId],
                new { permission = action, access.ReadScopeVersion, c.Action, c.Reason, blocker }, t);
            return receipt;
        }, ct);
    }

    public Task<WorkOrderTechnicalOriginalV1> OriginalAsync(Guid root, Guid delivery, CancellationToken ct) =>
        Execute(false, async (access, t) => await ReadWithin(access, root, delivery, null, t) ?? throw Missing(), ct);

    internal async Task<WorkOrderTechnicalOriginalV1?> ReadWithin(OperationsAccessV1 access, Guid root, Guid delivery,
        WorkOrderTechnicalNoticeV1? expected, CancellationToken ct)
    {
        var original = await Load(access, root, delivery, ct, expected);
        if (original == null) return null;
        var last = original.History.Last();
        var blocker = last.State == "READY" ? await Blocker(access, original, ct) : last.State == "BLOCKED" ? last.Reason : null;
        return new(original.Notice, original.History, original.Response,
            blocker != null ? "BLOCKED" : last.State == "READY" ? "READY" : "UNKNOWN", blocker);
    }
}
