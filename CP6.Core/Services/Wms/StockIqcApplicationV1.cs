using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.StockKernel.StockIqcChainV1;

namespace CP6.Core.Services.Wms;

public sealed class StockIqcApplicationV1(CP6Context db, OperationsOwnerV1 owner,
    ScopeAuthorizationFenceV1 scope, IqcInspectionOwnerV1 iqc)
{
    private StockIqcStoreV1 Store => new(db, scope.EnvironmentId);
    private static OrderPriceCorrectionException Hidden() => new("NOT_FOUND_OR_NOT_VISIBLE", 404);

    public Task<StockIqcReceiptV1> ReadAsync(Guid task, Guid message, CancellationToken ct) =>
        Execute(task, message, false, false, ct);

    public Task<StockIqcReceiptV1> IngestAsync(Guid task, Guid message, CancellationToken ct) =>
        Execute(task, message, true, false, ct);

    public Task<StockIqcReceiptV1> ResumeAsync(Guid task, Guid message, CancellationToken ct) =>
        Execute(task, message, false, true, ct);

    public Task<StockIqcReceiptV1> RecoverAsync(Guid task, Guid message, CancellationToken ct) =>
        Execute(task, message, false, true, ct, recover: true);

    private async Task<StockIqcReceiptV1> Execute(Guid task, Guid message, bool ingest, bool resume, CancellationToken ct,
        bool recover = false)
    {
        if (!db.Database.IsNpgsql() || !owner.Owns(db) || !scope.Owns(db) || db.CurrentTenantId == Guid.Empty ||
            db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges() ||
            scope.EnvironmentId != iqc.StockEnvironment)
            throw new OrderPriceCorrectionException("OWNER_PROTOCOL_NOT_READY", 503);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var (notice, result, actor, chain) = await Visit(task, message, ingest, ct, recover);
                if (recover && result.State == "GAP")
                {
                    foreach (var prior in chain.Notices.TakeWhile(n => n.Decision.Sequence < notice.Decision.Sequence))
                    {
                        var receipt = await IngestAsync(prior.Task.Id, prior.Delivery.Key, ct);
                        if (receipt.State == "RECEIVED") receipt = await ResumeAsync(prior.Task.Id, prior.Delivery.Key, ct);
                        if (receipt.ApplicationId == null && receipt.State != "SUPERSEDED") return result;
                    }
                    return await ResumeAsync(task, message, ct);
                }
                if (!resume || result.ApplicationId != null || result.State != "RECEIVED") return result;
                return await Apply(notice, actor, chain, ct);
            }
            catch (Exception error) when (error.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" } ||
                error.GetBaseException() is PostgresException { SqlState: "23505", SchemaName: "cp6_main_owner_v1", TableName: "operations" })
            {
                ct.ThrowIfCancellationRequested();
                if (attempt >= 3) throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, error);
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Hidden(); }
            catch (ScopeAuthorizationExceptionV1 error) when (error.Status is 403 or 404) { throw Hidden(); }
            catch (PostgresException error) when (error.SqlState == "42501") { throw Hidden(); }
        }
    }

    private async Task<(StockIqcNoticeV1 Notice, StockIqcReceiptV1 Receipt, Guid Actor, StockIqcChainV1 Chain)> Visit(
        Guid task, Guid message, bool ingest, CancellationToken ct, bool recover = false)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (ingest) await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        else await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
        var gate = await owner.AuthorityAsync(OperationsOwnerV1.Stock, "query", ct);
        var access = new OperationsAccessV1(db, owner, gate) { HoldsWriteFence = ingest };
        var observed = await Observe(access, task, message, ingest, ct) ?? throw Hidden();
        if (recover && observed.Receipt.State == "GAP") _ = await access.ActionAsync(OperationsOwnerV1.Stock, "source.resume", ct);
        await owner.ValidateFinalAuthorityAsync(access, access.ActorId, ct);
        if (observed.Inserted) await Commit(transaction, ct);
        else await transaction.RollbackAsync(ct);
        return (observed.Notice, observed.Receipt, access.ActorId, observed.Chain);
    }

    // 采购已持有读围栏和可串行化快照。由外层负责终检和回滚，不开启第二个事务或替采购收件。
    internal async Task<StockIqcReceiptV1?> ReadWithin(OperationsAccessV1 reader, IqcFrozenTaskV1 task,
        IqcDecisionV1 decision, CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || !scope.Owns(db) || task.Environment != scope.EnvironmentId ||
            db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw Hidden();
        var access = await reader.SourceAsync(OperationsOwnerV1.Stock, ct);
        var observed = await Observe(access, task.Id, decision.StockKey, false, ct);
        if (observed == null) return null;
        var notice = observed.Notice;
        if (notice.Task.Part != task.Part || notice.Task.StockRoot != task.StockRoot ||
            notice.Task.Receipt != task.Receipt || notice.Decision.Reference != decision.Reference) throw Hidden();
        if (observed.Receipt.State == "RECEIVED" && !notice.Scale.CanPartition(task, decision))
            return notice.Receipt("UNIT_NOT_EXACT");
        return observed.Receipt;
    }

    private sealed record Observation(StockIqcNoticeV1 Notice, StockIqcReceiptV1 Receipt, StockIqcChainV1 Chain, bool Inserted);

    private async Task<Observation?> Observe(OperationsAccessV1 access, Guid task, Guid message, bool ingest, CancellationToken ct)
    {
        var (original, _) = await iqc.StockHistoryAsync(db, access, task, ct);
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var pools = await Store.Pools(original.StockRoot, cut, ct);
        if (pools.Length != 0) await StockQuantityControlV1.RequireReadablePools(access, pools, ct);
        var received = await Store.Received(message, ct, cut);
        if (!ingest && received == null) return null;
        var notice = received ?? await Store.Notice(task, message, ct) ?? throw Hidden();
        if (notice.Task.Id != task) throw Hidden();
        var chain = await iqc.StockChainAsync(access, original, cut, ct);
        chain.Require(notice);
        if (received == null)
        {
            _ = await access.ActionAsync(OperationsOwnerV1.Stock, "receipt.ingest", ct);
            await iqc.AcceptStockNoticeAsync(access, notice, ct);
            await Store.Accept(access, notice, ct);
        }
        var result = await chain.Processed(db, access, notice, cut, ct);
        var state = result?.Receipt ?? notice.Receipt(pools.Length == 0 ? "PENDING_SOURCE" :
            await chain.Ready(db, access, notice, cut, ct) ? "RECEIVED" : "GAP");
        return new(notice, state, chain, received == null);
    }

    private async Task<StockIqcReceiptV1> Apply(StockIqcNoticeV1 notice, Guid actor, StockIqcChainV1 chain, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var lease = await scope.AcquireAsync(ct);
        var permission = await owner.AuthorityAsync(OperationsOwnerV1.Stock, "query", ct);
        if (permission.Actor.UserId != actor) throw Hidden();
        var reader = new OperationsAccessV1(db, owner, permission) { HoldsWriteFence = true };
        _ = await reader.ActionAsync(OperationsOwnerV1.Stock, "source.resume", ct);
        var committed = await Store.Result(notice, await StockCommittedCutV1.Capture(db, ct), ct);
        if (committed != null)
        {
            await tx.RollbackAsync(ct);
            return (await Visit(notice.Task.Id, notice.Delivery.Key, false, ct)).Receipt;
        }
        var task = notice.Task;
        var address = notice.Address(db, reader);
        var head = chain.Head ?? throw new OrderPriceCorrectionException("IQC_CURRENT_BLOCKED", 409);
        IqcInspectionOwnerV1.StockGuard? guard = null;
        if (head.Decision.Sequence > notice.Decision.Sequence)
            await iqc.RequireSupersededStockAsync(reader, lease, notice, head, address, ct);
        else
            guard = await iqc.FinalCurrentGuardAsync(db, reader, lease, task.Id, notice.Effect,
                task.Context.LocalRanges, notice.Decision.SemanticDigest, ct, address);
        if (guard != null && guard.Decision != notice.Decision.Reference ||
            await Store.Received(notice.Delivery.Key, ct) is not { } locked ||
            !locked.Intent.AsSpan().SequenceEqual(notice.Intent)) throw Conflict();
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var lockedChain = await iqc.StockChainAsync(reader, task, cut, ct);
        if (lockedChain.Head?.Decision.Reference != head.Decision.Reference) throw Conflict();
        lockedChain.Require(head);
        var participant = (await StockPostingSourceLedgerV1.Hold(db, [address], async (original, token) =>
            await Store.Result(notice, cut, token) is { } found && original == Terminal(found), ct)).Single();
        if (participant.Original != null) throw Conflict();
        if (!await lockedChain.Ready(db, reader, notice, cut, ct)) throw Conflict();
        if (!await StockQuantityControlV1.PendingPurchaseRoots(db, cut).ContainsAsync(task.StockRoot, ct))
            throw new OrderPriceCorrectionException("STOCK_QUALITY_SOURCE_UNPROVEN", 409);
        if (guard == null) await StockIqcStoreV1.RequireReadableHistory(db, reader, [task.StockRoot], cut, ct);
        var slices = guard == null ? Array.Empty<StockIqcSliceV1>() : await Store.Partition(notice, cut, reader, ct);
        var receipt = guard == null ? notice.Receipt("SUPERSEDED") : notice.Applied(slices);
        var result = new StockIqcResultV1(receipt, actor, task.Environment, notice.Decision.Reference, Digest(notice.Intent), slices);
        var terminal = Terminal(result);
        await participant.Record(terminal, ct);
        await participant.Enqueue("STOCK_CONTINUATION_APPLIED", terminal, Encode(result), ct);
        if (guard != null) await iqc.RecordEffectUseAsync(db, reader, guard, ct);
        reader.AtCommit(async token =>
        {
            if (await Store.Result(notice, null, token) is not { } actual || Terminal(actual) != terminal)
                throw new OrderPriceCorrectionException("CONSUMER_RESULT_REQUIRED", 422);
        });
        await owner.ValidateFinalAuthorityAsync(reader, actor, ct);
        if (head.Task.Cycle is { } cycle) await IqcCycleStoreV1.CheckTime(db, cycle, ct);
        await Commit(tx, ct);
        return receipt;
    }

    private static async Task Commit(IDbContextTransaction tx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { await tx.CommitAsync(ct); }
        catch (Exception error) when (error.GetBaseException() is not PostgresException)
        {
            throw new OrderPriceCorrectionException("STOCK_QUALITY_OUTCOME_UNKNOWN", 503, error);
        }
    }
}
