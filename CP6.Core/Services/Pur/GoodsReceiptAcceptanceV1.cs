using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

/// <summary>接收、商业应用、原件读取分开提交。只有应用事务可以推进 GR 与 PO。</summary>
public sealed partial class GoodsReceiptAcceptanceV1(CP6Context db, OperationsOwnerV1 owner,
    ScopeAuthorizationFenceV1 scope, GoodsReceiptProviderV1 purchase, IqcInspectionOwnerV1 iqc)
{
    private GoodsReceiptStoreV1 Receipts => new(db);
    private GoodsReceiptAcceptanceStoreV1 Store => new(db);
    private PurchaseOrderAcceptanceV1 Orders => new(db);
    private static OrderPriceCorrectionException Missing() => Error("GR_ORIGINAL_NOT_FOUND", 404);
    private static OrderPriceCorrectionException Conflict() => Error("GR_ACCEPTANCE_CONFLICT", 409);

    private async Task<T> Execute<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || !owner.Owns(db) || !scope.Owns(db) || db.CurrentTenantId == Guid.Empty ||
            db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null ||
            db.ChangeTracker.HasChanges() || scope.EnvironmentId != iqc.StockEnvironment)
            throw Error("GR_OWNER_TRANSACTION_REQUIRED", 503);
        for (var attempt = 1; ; attempt++)
        {
            try { return await operation(ct); }
            catch (Exception e) when (e.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" } or
                PostgresException { SqlState: "23505", SchemaName: "cp6_pur_gr_v1", TableName: "quality_inbox" or "acceptance_commands" })
            {
                ct.ThrowIfCancellationRequested();
                if (attempt >= 3) throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, e);
            }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Missing(); }
            catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404 ||
                e.Message is "SCOPE_MAPPING_DISABLED" or "SCOPE_MAPPING_REQUIRED" or "SCOPE_ENVIRONMENT_MISMATCH") { throw Missing(); }
        }
    }

    private async Task<OperationsAccessV1> Access(string? action, CancellationToken ct)
    {
        var gate = await owner.AuthorityAsync(OperationsOwnerV1.InboundQc, "query", ct);
        IqcInspectionOwnerV1.RequireTaskScope(gate);
        var reader = new OperationsAccessV1(db, owner, gate) { HoldsWriteFence = action != null };
        await purchase.RequireInspection(reader, action, ct);
        reader.AtCommit(t => purchase.RequireInspection(reader, action, t));
        return reader;
    }

    private async Task<T> Visit<T>(string? action, Func<OperationsAccessV1, string, CancellationToken, Task<T>> operation,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (action == null) await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
        else await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        await scope.RequireStockSnapshot(ct);
        var reader = await Access(action, ct);
        var result = await operation(reader, await Receipts.Capture(ct), ct);
        await owner.ValidateFinalAuthorityAsync(reader, reader.ActorId, ct);
        if (action == null) await tx.RollbackAsync(ct);
        else await Commit(tx, ct);
        return result;
    }

    private static async Task Commit(IDbContextTransaction transaction, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { await transaction.CommitAsync(ct); }
        catch (Exception error) when (error.GetBaseException() is not PostgresException)
        {
            throw new OrderPriceCorrectionException("GR_OUTCOME_UNKNOWN", 503, error);
        }
    }

    public Task<GrAcceptanceResultV1> QueryAsync(Guid id, Guid key, CancellationToken ct) =>
        Execute(t => Visit(null, async (reader, cut, token) =>
        {
            await Disclose(reader, id, token);
            var saved = await Store.Command(reader.ActorId, key, id, cut, token) ?? throw Missing();
            return Read<GrAcceptanceResultV1>(saved.Result);
        }, t), ct);

    public Task<GrAcceptanceResultV1> ApplyAsync(Guid id, Guid key, string? tag, GrApplyV1 input, CancellationToken ct) =>
        Apply(id, key, tag, input, null, ct);

    private Task<GrAcceptanceResultV1> Apply(Guid id, Guid key, string? tag, GrApplyV1 input, GrClaimV1? claim,
        CancellationToken ct) => Execute(async t =>
    {
        var intent = Serialize(new { id, tag, input });
        var check = await Visit(null, async (reader, cut, token) =>
        {
            var context = await Inspect(reader, id, cut, token);
            var prior = await Store.Command(reader.ActorId, key, null, cut, token);
            var target = prior == null ? id : Read<GrAcceptanceResultV1>(prior.Result).ReceiptId;
            if (target != id)
            {
                await Disclose(reader, target, token);
                throw Conflict();
            }
            return (reader.ActorId, Context: context, Prior: prior);
        }, t);
        if (check.Prior != null) return Original(check.Prior);
        if (key == Guid.Empty || input == null || !Digest(input.Heads)) throw Error("GR_REQUEST_INVALID", 400);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, t);
        var lease = await scope.AcquireAsync(t);
        var reader = await Access("acceptance.apply", t);
        if (reader.ActorId != check.ActorId) throw Missing();
        var held = await purchase.HoldReceiptForAdmissionAsync(reader, scope, lease, id, t);
        var cut = await Receipts.Capture(t);
        var receipt = await purchase.LockedScope(held, cut, t);
        if (await Store.Command(reader.ActorId, key, id, cut, t) is { } committed)
        {
            await tx.RollbackAsync(t);
            return Original(committed);
        }
        if (claim != null) await Store.RequireLease(claim, reader.ActorId, t);
        var previous = await Store.Fact(id, null, cut, t);
        var context = check.Context;
        var same = previous != null && previous.ScopeTag == receipt.ScopeTag && previous.Heads == input.Heads;
        if (receipt.ScopeTag != context.Receipt.ScopeTag || input.Heads != context.Heads ||
            tag != GoodsReceiptReductionV1.Tag(receipt, input.Heads, previous?.Id) &&
            !(same && tag == GoodsReceiptReductionV1.Tag(receipt, input.Heads, previous!.PreviousId)))
            throw Error("GR_ACCEPTANCE_STALE", 412);
        if (context.State is not ("READY" or "APPLIED" or "EMPTY_SCOPE")) throw Error("GR_" + context.State, 409);
        var fact = previous;
        if (!same)
        {
            GrVerifiedDecisionV1[] verified = [];
            if (context.Sources.Length == 0) await purchase.RequireEmptyScope(held, receipt, t);
            else verified = await iqc.HoldCommercialAsync(db, reader, held, context.Sources, t);
            fact = GoodsReceiptReductionV1.Reduce(receipt, verified, previous);
            if (fact.Heads != input.Heads) throw Conflict();
            await Store.Append(reader.ActorId, fact, t);
            await Orders.Append(fact, cut, t);
        }
        var result = new GrAcceptanceResultV1(key, id, tag!, input.Heads, fact!.Id, "COMMITTED");
        await Store.Record(reader.ActorId, intent, result, t);
        await owner.ValidateFinalAuthorityAsync(reader, check.ActorId, t);
        await scope.ValidateAsync(lease, t);
        if (claim != null) await Store.RequireLease(claim, reader.ActorId, t);
        var finalCut = await Receipts.Capture(t);
        if ((await purchase.LockedScope(held, finalCut, t)).ScopeTag != receipt.ScopeTag ||
            (await Store.Fact(id, null, finalCut, t))?.Id != previous?.Id ||
            await IngressState(id, context.Originals, finalCut, t) != context.Ingress) throw Conflict();
        await Commit(tx, t);
        return result;

        GrAcceptanceResultV1 Original(GoodsReceiptAcceptanceStoreV1.CommandRow row)
        {
            if (!row.Intent.AsSpan().SequenceEqual(intent)) throw Conflict();
            return Read<GrAcceptanceResultV1>(row.Result);
        }
    }, ct);
}
