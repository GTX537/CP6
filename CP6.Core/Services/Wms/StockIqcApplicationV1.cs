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

namespace CP6.Core.Services.Wms;

public sealed class StockIqcApplicationV1(CP6Context db, OperationsOwnerV1 owner,
    ScopeAuthorizationFenceV1 scope, IqcInspectionOwnerV1 iqc)
{
    private StockIqcStoreV1 Store => new(db, scope.EnvironmentId);
    private static OrderPriceCorrectionException Hidden() => new("NOT_FOUND_OR_NOT_VISIBLE", 404);
    private static OrderPriceCorrectionException Conflict() => new("STOCK_QUALITY_INPUT_CONFLICT", 409);

    public Task<StockIqcReceiptV1> ReadAsync(Guid task, Guid message, CancellationToken ct) =>
        Execute(task, message, false, false, ct);

    public Task<StockIqcReceiptV1> IngestAsync(Guid task, Guid message, CancellationToken ct) =>
        Execute(task, message, true, false, ct);

    public Task<StockIqcReceiptV1> ResumeAsync(Guid task, Guid message, CancellationToken ct) =>
        Execute(task, message, false, true, ct);

    public async Task<StockIqcReceiptV1> RecoverAsync(Guid task, Guid message, CancellationToken ct)
    {
        var requested = await ReadAsync(task, message, ct);
        if (requested.State != "GAP") return await ResumeAsync(task, message, ct);
        var (notice, _, _) = await Visit(task, message, false, ct);
        for (long sequence = 1; sequence < notice.Decision.Sequence; sequence++)
        {
            var original = IqcQualityNoticeV1.MessageId(notice.Decision.Stream, notice.Decision.Epoch, sequence, "STOCK");
            var receipt = await IngestAsync(task, original, ct);
            if (receipt.State == "RECEIVED") receipt = await ResumeAsync(task, original, ct);
            if (receipt.ApplicationId == null && receipt.State != "SUPERSEDED") return requested;
        }
        return await ResumeAsync(task, message, ct);
    }

    private async Task<StockIqcReceiptV1> Execute(Guid task, Guid message, bool ingest, bool resume, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || !owner.Owns(db) || !scope.Owns(db) || db.CurrentTenantId == Guid.Empty ||
            db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges() ||
            scope.EnvironmentId != iqc.StockEnvironment)
            throw new OrderPriceCorrectionException("OWNER_PROTOCOL_NOT_READY", 503);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var (notice, result, actor) = await Visit(task, message, ingest, ct);
                if (!resume || result.ApplicationId != null || result.State != "RECEIVED") return result;
                return await Apply(notice, actor, ct);
            }
            catch (Exception error) when (error.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" } ||
                error.GetBaseException() is PostgresException { SqlState: "23505", SchemaName: "cp6_main_owner_v1", TableName: "operations" })
            {
                ct.ThrowIfCancellationRequested();
                if (attempt >= 3) throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, error);
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Hidden(); }
            catch (ScopeAuthorizationExceptionV1 error) when (error.Status is 403 or 404) { throw Hidden(); }
        }
    }

    private async Task<(StockIqcNoticeV1 Notice, StockIqcReceiptV1 Receipt, Guid Actor)> Visit(
        Guid task, Guid message, bool ingest, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (ingest) await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        else await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
        var gate = await owner.AuthorityAsync(OperationsOwnerV1.Stock, "query", ct);
        var access = new OperationsAccessV1(db, owner, gate) { HoldsWriteFence = ingest };
        var (original, _) = await iqc.StockHistoryAsync(db, access, task, ct);
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var pools = await Store.Pools(original.StockRoot, cut, ct);
        if (pools.Length != 0) await StockQuantityControlV1.RequireReadablePools(access, pools, ct);
        var notice = await Store.Notice(task, message, ct) ?? throw Hidden();
        var received = await Store.Received(message, ct);
        if (received == null)
        {
            if (!ingest) throw Hidden();
            _ = await access.ActionAsync(OperationsOwnerV1.Stock, "receipt.ingest", ct);
            await iqc.AcceptStockNoticeAsync(access, notice, ct);
            await Store.Accept(access, notice, ct);
        }
        else if (!notice.Intent.AsSpan().SequenceEqual(received.Intent)) throw Conflict();
        var result = await Store.Result(notice, cut, ct);
        var state = result?.Receipt ?? notice.Receipt(pools.Length == 0 ? "PENDING_SOURCE" :
            await PredecessorApplied(notice, access, ct) ? "RECEIVED" : "GAP");
        await owner.ValidateFinalAuthorityAsync(access, access.ActorId, ct);
        if (received == null) await Commit(transaction, ct);
        else await transaction.RollbackAsync(ct);
        return (notice, state, access.ActorId);
    }

    private async Task<bool> PredecessorApplied(StockIqcNoticeV1 notice, OperationsAccessV1 reader, CancellationToken ct)
    {
        if (notice.Decision.Sequence == 1) return notice.Decision.Previous == null;
        var prior = notice.Position with { Sequence = notice.Decision.Sequence - 1 };
        var message = IqcQualityNoticeV1.MessageId(prior.Stream, notice.Decision.Epoch, prior.Sequence, "STOCK");
        var previous = await Store.Received(message, ct);
        if (previous == null) return false;
        if (previous.Decision.Reference != notice.Decision.Previous || previous.Task.Id != notice.Task.Id ||
            previous.Position != prior) throw Conflict();
        return await StockPostingSourceLedgerV1.HasCommittedApplication(db, StockQuantityContinuationV1.InboxLocator(prior),
            notice.Address(db, reader).ScopeDigest, ct);
    }

    private async Task<StockIqcReceiptV1> Apply(StockIqcNoticeV1 notice, Guid actor, CancellationToken ct)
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
        var history = await new IqcDispositionStoreV1(db, task.Environment).Read(task.Id, ct);
        IqcInspectionOwnerV1.StockGuard? guard = null;
        if (history.Application?.Decision?.Sequence > notice.Decision.Sequence)
            await iqc.RequireSupersededStockAsync(reader, lease, notice, address, ct);
        else
            guard = await iqc.FinalCurrentGuardAsync(db, reader, lease, task.Id, notice.Effect,
                task.Context.LocalRanges, notice.Decision.SemanticDigest, ct, address);
        if (guard != null && guard.Decision != notice.Decision.Reference ||
            await Store.Received(notice.Delivery.Key, ct) is not { } locked ||
            !locked.Intent.AsSpan().SequenceEqual(notice.Intent)) throw Conflict();
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var participant = (await StockPostingSourceLedgerV1.Hold(db, [address], async (original, token) =>
            await Store.Result(notice, cut, token) is { } found && original == Terminal(found), ct)).Single();
        if (participant.Original != null) throw Conflict();
        if (!await PredecessorApplied(notice, reader, ct)) throw Conflict();
        if (!await StockQuantityControlV1.PendingPurchaseRoots(db, cut).ContainsAsync(task.StockRoot, ct))
            throw new OrderPriceCorrectionException("STOCK_QUALITY_SOURCE_UNPROVEN", 409);
        var slices = await Store.Partition(notice, cut, reader, ct);
        static decimal Measure(StockIqcSliceV1 slice) =>
            InboundReceiptContractV1.Quantity(slice.To) - InboundReceiptContractV1.Quantity(slice.From);
        var current = slices.Where(slice => slice.PoolId.HasValue).Sum(Measure);
        var holds = slices.Where(slice => slice.Quality == "HOLD").ToArray();
        var receipt = guard == null ? notice.Receipt("SUPERSEDED") :
            notice.Receipt(slices.Any(slice => slice.PoolId == null) ? "APPLIED_WITH_NONCURRENT_SUBJECTS" : "APPLIED",
                notice.Delivery.Key, current) with
            {
                CurrentHold = StockIqcNoticeV1.Quantity(holds.Where(slice => slice.PoolId.HasValue).Sum(Measure)),
                NoncurrentHold = StockIqcNoticeV1.Quantity(holds.Where(slice => !slice.PoolId.HasValue).Sum(Measure))
            };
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
        await Commit(tx, ct);
        return receipt;
    }

    private static StockPostingOriginalV1 Terminal(StockIqcResultV1 result) =>
        new(StockIqcStoreV1.Consumer, result.Receipt.MessageId, Digest(Encode(result)));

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
