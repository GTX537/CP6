using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Transfer.TransferEnvironmentStoreV1;
using static CP6.Core.Services.Wms.Transfer.TransferManagedStoreV1;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using Store = CP6.Core.Services.Wms.Transfer.TransferRequestStoreV1;
using Formal = CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms.Transfer;

// 受信的签发机构按阶段取同一连接内的当前原件。缺登记时不从请求正文推断任何现场事实。
internal sealed record TransferMoveOrderV1(Guid Tenant, TransferDeploymentV1 Deployment, Guid RequestId,
    string Version, string ContentDigest, Guid ApprovalId, Guid StageId, Guid Performer, string Device,
    string Scan, DateTimeOffset ValidUntil, ReturnStockPlanRefV1 Intent, Guid[] Segments);
internal sealed record TransferMoveEvidenceV1(TransferMoveOrderV1 Order, FulfilmentRefV1 Approval,
    IStockMoveOwnerV1 Source, RsvUseInput[] Uses);
internal interface ITransferInstructionSourceV1
{
    Task<TransferMoveEvidenceV1?> ReadAsync(CP6Context db, OperationsAccessV1 actor, Guid stage, CancellationToken ct);
}

public sealed partial class TransferRequestOwnerV1
{
    internal ITransferInstructionSourceV1? InstructionSource { get; init; }

    internal static FulfilmentRefV1 MoveApproval(TransferManagedViewV1 v, TransferManagedStageV1 s) =>
        new("TRANSFER", s.Id.ToString("D"), v.Version,
            Store.Digest(new { v.Id, v.Version, v.Deployment, v.ContentDigest, v.Approval, Stage = s.Id, s.Lines }));

    private Task<TransferManagedResultV1> MoveManaged(Guid id, string action, TransferManagedDecisionV1 c, CancellationToken ct)
    {
        if (c.StageId is not { } stageId || stageId == Guid.Empty || c.Lines is not { Length: 0 })
            throw Error("TRANSFER_COMMAND_INVALID", 400);
        var bytes = Journal.Encode(new { Action = action, Id = id, Command = c with { OperationId = Guid.Empty } });
        if (bytes.Length > 2 * 1024 * 1024) throw Error("TRANSFER_BODY_TOO_LARGE", 413);
        var permission = action switch
        {
            "ISSUE" => "managed-issue", "PREPARE" => "managed-prepare", "EXECUTE" => "managed-execute",
            _ => throw Error("TRANSFER_ACTION_INVALID", 400)
        };
        return RunManaged(() => Authority.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, async (root, t) =>
        {
            OperationsOwnerV1.RequireStockRoot(db, root);
            var a = await root.SourceAsync(OperationsOwnerV1.TransferRequest, t);
            await a.RequireManagedTransferScope(t);
            var registration = await EnvironmentStore().Acquire(a, t);
            var store = new TransferManagedStoreV1(db, registration.Original.Deployment);
            Guid[] future = action == "ISSUE" ? [Guid.NewGuid(), Guid.NewGuid()] : [];
            await store.LockCommand(c.OperationId, a.ActorId, null, t, future);
            var journal = new Journal(db);
            if (await journal.ReadCommitted(JournalOwner, c.OperationId, t) is { } original)
                return await ManagedOriginal(a, original, bytes, false, t);
            var v = await store.Current(id, t);
            await ManagedVisible(a, v, t);
            var stage = v.Stages.SingleOrDefault(s => s.Id == stageId) ?? throw HiddenManaged();
            await a.ActionAsync(OperationsOwnerV1.TransferRequest, permission, t);
            if (action == "ISSUE") await RequireUnreserved(a, store, c.OperationId, t);
            if (action == "ISSUE" && stage.Move is { } prior)
            {
                var issued = await journal.ReadCommitted(JournalOwner, prior.IssueOperationId, t);
                var saved = await ManagedOriginal(a, issued, null, false, t);
                if (!Journal.Matches(issued!, bytes)) throw Error("TRANSFER_INSTRUCTION_CONFLICT", 409);
                await journal.Store(JournalOwner, JournalContract, c.OperationId, a.ActorId, bytes, saved, [id],
                    new { permission, originalOperation = saved.OperationId }, t);
                return saved;
            }
            if (string.IsNullOrEmpty(c.ExpectedRevision) || string.IsNullOrEmpty(c.Etag))
                throw Error("TRANSFER_EXPECTED_REQUIRED", 428);
            if (v.Revision != c.ExpectedRevision || v.Etag != c.Etag) throw Error("TRANSFER_REQUEST_CHANGED", 412);
            if (v.ContentDigest != c.ContentDigest) throw Error("TRANSFER_CONTENT_CHANGED", 412);
            if (v.State != "APPROVED" || (action, stage.State) is not (("ISSUE", "ALLOCATED")
                or ("PREPARE", "ISSUED") or ("EXECUTE", "PREPARED"))) throw Error("TRANSFER_STATE_CONFLICT", 409);
            if (action != "ISSUE")
            {
                var bound = stage.Move ?? throw Error("TRANSFER_INSTRUCTION_MISMATCH", 409);
                if (a.ActorId != bound.Performer) throw HiddenManaged();
                if (c.OperationId != (action == "PREPARE" ? bound.PrepareOperationId : bound.ExecuteOperationId))
                    throw Error("TRANSFER_ORIGINAL_OPERATION_REQUIRED", 409);
                await RequireIssuer(a, v, bound.Issuer, t);
            }
            await RequireManagedApproval(a, v, t);
            var resolved = await ResolveManaged(a, registration,
                v.Lines.Select(l => new TransferManagedLineInputV1(l.Request.Input, l.Route)).ToArray(),
                id, v.Lines.Select(l => l.Request).ToArray(), t);
            RequireCurrentLines(v, resolved);
            var budget = await Budget(v.Deployment, v.Lines.Select(l => l.Request.BudgetKey), t);
            foreach (var line in v.Lines.Select(l => l.Request))
                if (await budget.ReadState(line.BudgetKey, line.BindingId, t) != "ACTIVE")
                    throw Error("TRANSFER_SOURCE_BINDING_CLOSED", 409);
            var selected = await LocalSelection(root, a, v, stage, t);
            var order = selected.Evidence.Order;
            var instruction = stage.Move ?? new TransferManagedMoveV1(c.OperationId, a.ActorId, order.Performer,
                order.Device, order.Scan, future[0], future[1], order.Intent, selected.Digest,
                StockMoveBatchV1.PlanDigest(selected.Plan), selected.CapacityDigest, [], null, "NOT_POSTED", null, [], null, null);
            if (instruction.InstructionDigest != selected.Digest) throw Error("TRANSFER_INSTRUCTION_CONFLICT", 409);
            TransferManagedStageV1 next;
            if (action == "ISSUE")
                next = stage with { State = "ISSUED", Move = instruction };
            else if (action == "PREPARE")
            {
                var prepared = await PrepareLocal(root, selected, instruction, t);
                next = stage with { State = "PREPARED", Move = prepared };
            }
            else
            {
                var posted = await ExecuteLocal(root, selected, instruction, v, stage, budget, t);
                next = stage with { State = "COMPLETED", Move = posted };
            }
            var changed = SealManaged(v with { Revision = Next(v.Revision),
                Stages = v.Stages.Select(s => s.Id == stage.Id ? next : s).ToArray() });
            var result = new TransferManagedResultV1(c.OperationId, changed);
            await store.Append(result, t);
            // 仅内部原件保存完整的准备输入。公开视图只披露可恢复的引用和真实结果。
            await journal.Store(JournalOwner, JournalContract, c.OperationId, a.ActorId, bytes, result, [id],
                new { permission, stageId, v.Approval, v.ContentDigest, changed.Revision, next.Move,
                    frozen = selected.Original }, t);
            root.TransferFinalCheck = async token =>
            {
                await a.TransferFinalCheck!(token);
                var current = await ReadOrder(a, stage.Id, token);
                if (OrderDigest(current) != selected.OrderDigest) throw Error("TRANSFER_INSTRUCTION_CONFLICT", 409);
                var now = await db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(token);
                if (now >= order.ValidUntil || resolved.Any(r => r.Rule.ValidUntil <= now))
                    throw Error("TRANSFER_RULE_EXPIRED", 409);
                if (root.StockMoveWindow is { } m && (now < m.From || now >= m.Until) ||
                    root.KindWindow?.Value is { } k && (now < k.From || now >= k.Until))
                    throw Error("STOCK_MOVE_QUALITY_UNPROVEN", 409);
            };
            return result;
        }, ct, retrySerialization: false, managedTransfer: true), true, ct);
    }

    private async Task RequireIssuer(OperationsAccessV1 a, TransferManagedViewV1 v, Guid actor, CancellationToken ct)
    {
        async Task Check(CancellationToken t)
        {
            await owner.TransferIssuerAuthorityAsync(actor, t);
            var access = await owner.ManagedTransferApproverReadAsync(actor, t);
            await access.RequireManagedTransferScope(t);
            await CheckManagedVisibility(access, v, t);
        }
        await Check(ct);
        a.AtCommit(Check);
    }

    private async Task<TransferMoveEvidenceV1> ReadOrder(OperationsAccessV1 a, Guid stage, CancellationToken ct)
    {
        var source = InstructionSource ?? throw Error("TRANSFER_INSTRUCTION_UNAVAILABLE");
        var current = await source.ReadAsync(db, a, stage, ct) ?? throw HiddenManaged();
        if (current.Order is not { Segments: { Length: > 0 and <= ManagedLineLimit }, Intent: not null }
            || current.Uses == null || current.Source == null || current.Approval == null)
            throw Error("TRANSFER_INSTRUCTION_MISMATCH", 409);
        return current with { Order = OperationsOwnerV1.Freeze(current.Order), Uses = OperationsOwnerV1.Freeze(current.Uses) };
    }

    private static string OrderDigest(TransferMoveEvidenceV1 e) => Store.Digest(new
    {
        Order = e.Order with { Segments = e.Order.Segments.Order().ToArray() }, e.Approval,
        Uses = e.Uses.OrderBy(u => u.ClaimId)
    });

    private async Task ReadMovePools(OperationsAccessV1 reader, TransferDeploymentV1 space,
        IEnumerable<TransferManagedPieceV1> pieces, CancellationToken ct)
    {
        var cut = await StockCommittedCutV1.Capture(db, ct);
        if (space != EnvironmentStore().Deployment()) throw HiddenManaged();
        await StockIqcStoreV1.RequireReadableHistory(db, reader, pieces.Select(p => p.RootId).Distinct().ToArray(), cut, ct);
    }

    private async Task RequirePosition(TransferManagedLineV1 line, ReturnStockSpanV1 span, CancellationToken ct)
    {
        var pools = await StockControlRangesV1.Located(db, span, ct);
        if (pools.Count != 1 || pools.GetValueOrDefault(line.Route.StockId) != N(span.To) - N(span.From))
            throw Error("STOCK_ROOT_POSITION_MISMATCH", 409);
    }
}
