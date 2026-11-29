using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductStoreV1;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;
using static CP6.Core.Services.Plm.ToolAssociationStoreV1;

namespace CP6.Core.Services.Plm;

public sealed partial class ToolAssociationOwnerV1
{
    private static async Task<T> RetrySerialization<T>(Func<Task<T>> execute, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await execute(); }
            catch (Exception error) when (SerializationFailure(error) is { } conflict)
            {
                ct.ThrowIfCancellationRequested();
                if (attempt == 3) throw new OrderPriceCorrectionException("TOOL_ASSOCIATION_RETRY_REQUIRED", 503, conflict);
            }
        }
    }

    private static Npgsql.PostgresException? SerializationFailure(Exception error)
    {
        Exception? cause = error;
        if (error is OrderPriceCorrectionException ownerError)
        {
            if (ownerError.Message is not ("AUTHORITY_FENCE_UNAVAILABLE" or "OPERATIONS_OUTCOME_UNKNOWN")) return null;
            cause = ownerError.InnerException;
            if (cause is AggregateException aggregate)
            {
                // 只认原执行／提交收到的 40001；清理错误本身不能证明原提交已经回滚。
                if (ownerError.Message != "OPERATIONS_OUTCOME_UNKNOWN" || aggregate.InnerExceptions.Count != 2) return null;
                cause = aggregate.InnerExceptions[0];
            }
        }
        else if (error is not (Npgsql.PostgresException or DbUpdateException or InvalidOperationException)) return null;
        return cause?.GetBaseException() is Npgsql.PostgresException { SqlState: "40001" } conflict ? conflict : null;
    }

    private async Task<ToolAssociationProjectionV1> Quarantine(OperationsAccessV1 access, ToolAssociationStoreV1 store, Guid proposal, CancellationToken ct)
    {
        var (subject, _) = await store.Subject(proposal, ct);
        await PairCurrent(access, subject, false, ct);
        var current = await store.Projection(proposal, null, ct);
        if (current.State is "REJECTED" or "REVOKED" || current.Knowledge == "CONFLICT") return current;
        var next = current with { Revision = Next(current.Revision), Generation = Next(current.Generation),
            State = "UNKNOWN", Engineering = null, Physical = null, Knowledge = "CONFLICT", UpdatedAt = DateTimeOffset.UtcNow };
        await store.Append(next, subject.Physical.Id, ct);
        return next;
    }

    public Task<ToolAssociationResultV1> RedeliverAsync(Guid proposal, ToolAssociationRedeliveryV1 input, CancellationToken ct = default)
    {
        var command = OperationsOwnerV1.Freeze(input);
        if (proposal == Guid.Empty || command == null || command.OperationId == Guid.Empty || command.DeliveryId == Guid.Empty
            || command.Receipt == null || command.Receipt.Id == Guid.Empty || command.Receipt.Version != "1"
            || !ValidDigest(command.Receipt.Digest) || command.Receipt.Owner is not (EngineeringOwner or PhysicalOwner))
            throw Error("TOOL_EVIDENCE_REFERENCE_INVALID", 400);
        var engineering = command.Receipt.Owner == EngineeringOwner;
        var resource = engineering ? OperationsOwnerV1.ToolSpecification : OperationsOwnerV1.ToolInstance;
        var bytes = MainOwnerOperationJournalV1.Encode(new { proposal, command });
        return Command(command.OperationId, bytes, resource, engineering ? "instance-associate" : "engineering-link", async (access, stores, token) =>
        {
            var (subject, _) = await stores.Store.Subject(proposal, token);
            var pairCurrent = await PairCurrent(access, subject, false, token);
            if (engineering) await access.RequireSpecificationTool(subject.Technical.Id, token);
            else await access.RequireToolInstance(db, subject.Physical.Id, token);
            var current = await stores.Store.Projection(proposal, null, token);
            if (!await stores.Store.OwnsNative(proposal, command.Receipt, token)) throw Error("TOOL_EVIDENCE_NOT_FOUND", 404);
            var (envelope, original) = await stores.Store.NativeEvidence(command.Receipt, token);
            if (envelope.ProposalId != proposal) throw Error("TOOL_EVIDENCE_SUBJECT_MISMATCH", 409);
            var received = await stores.Store.Receive(command.DeliveryId, envelope, original, current, token);
            foreach (var affected in received.Conflicts) await Quarantine(access, stores.Store, affected, token);
            current = await stores.Store.Projection(proposal, null, token);
            if (current.State is not ("REJECTED" or "REVOKED") && current.Knowledge != "CONFLICT"
                && current.RoundId == envelope.RoundId && current.Generation == envelope.Generation
                && (!pairCurrent
                    || current.Engineering != null && !await DecisionCurrent(access, subject, current, current.Engineering, EngineeringRole, false, token)
                    || current.Physical != null && !await DecisionCurrent(access, subject, current, current.Physical, PhysicalRole, false, token)))
            {
                // 当前相关通知观察到来源或权限变化，持久失效；迟到重投不再重复推进代次。
                current = current with { Revision = Next(current.Revision), Generation = Next(current.Generation),
                    State = "UNKNOWN", Engineering = null, Physical = null, UpdatedAt = DateTimeOffset.UtcNow };
                await stores.Store.Append(current, subject.Physical.Id, token);
            }
            var stale = envelope.RoundId != current.RoundId || envelope.Generation != current.Generation
                || envelope.ControlRevision != current.ControlRevision || current.State is "REJECTED" or "REVOKED";
            var outcome = received.Receipt.Outcome == "CONFLICT" ? "EVIDENCE_CONFLICT" : stale ? "STALE_OBSERVATION" : received.Receipt.Outcome;
            // 重投只恢复接收及已有应用原件；它不能以旧 Owner 决定重新确认当前事实。
            return Result(command.OperationId, subject, current, Digest(Encode(current)), false, outcome)
                with { EvidenceReceipt = received.Receipt, Application = await stores.Store.Application(envelope.RoundId, token) };
        }, ct);
    }

    public Task<ToolAssociationEvidenceHistoryV1> EvidenceAsync(Guid proposal, int page = 1, CancellationToken ct = default)
    {
        if (proposal == Guid.Empty || page is < 1 or > 100000) throw Error("TOOL_EVIDENCE_QUERY_INVALID", 400);
        return Authority.ExecuteAsync(OperationsOwnerV1.ToolInstance, "query", false, async (access, token) =>
        {
            var view = await View(access, proposal, null, token);
            var store = new ToolAssociationStoreV1(db); await store.Fence(false, token);
            return new ToolAssociationEvidenceHistoryV1(await store.Inbox(proposal, page, token), page, view.Application);
        }, ct);
    }
}
