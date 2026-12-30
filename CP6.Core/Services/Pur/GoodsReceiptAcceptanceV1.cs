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
                PostgresException { SqlState: "23505", SchemaName: "cp6_pur_gr_v1", TableName: "quality_inbox" or "acceptance_commands" or "acceptance_claims" })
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
        await Require(ct);
        reader.AtCommit(Require);
        return reader;

        async Task Require(CancellationToken t)
        {
            await purchase.RequireInspection(reader, action, t);
            if (resumeIdentity == null) return;
            // 补链、领取和应用是独立事务。每笔写入前都先核足整条续办路径的动作。
            await resumeIdentity.RequireScope(db, reader.ActorId, scope.EnvironmentId, t);
            if (action != "acceptance.apply") await purchase.RequireInspection(reader, "acceptance.apply", t);
            if (action != "ingest.quality") await purchase.RequireInspection(reader, "ingest.quality", t);
        }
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

    // 应用请求抛出此码时尚未发出 COMMIT，只证明本次请求没有写入。同编号是否已由别的请求登记，须用 ResolveAsync 核对。
    public static bool RejectedBeforeWrite(OrderPriceCorrectionException error) =>
        error is { Status: 503, Message: "OWNER_SCOPE_MAPPING_UNAVAILABLE" };

    /// <summary>按原编号核对登记情况，只读，不登记也不应用。查不到与当前不可读仍是同一个 404。</summary>
    public Task<GrAcceptanceRegistrationV1> ResolveAsync(Guid id, Guid key, string? tag, GrApplyV1 input, CancellationToken ct) =>
        Execute(async t =>
        {
            // 应用事务从头持有同一身份门。先等在途写者结束，再开新快照，才能答复没有登记。
            await using (var writers = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, t))
            {
                _ = await scope.AcquireAsync(t);
                await writers.RollbackAsync(t);
            }
            return await Visit(null, async (reader, cut, token) =>
            {
                await Disclose(reader, id, token);
                var prior = await Prior(reader, id, key, cut, token);
                if (key == Guid.Empty || string.IsNullOrEmpty(tag) || input == null || !Digest(input.Heads))
                    throw Error("GR_REQUEST_INVALID", 400);
                return new GrAcceptanceRegistrationV1(key, id, tag, input.Heads,
                    prior == null ? "NOT_REGISTERED" : "REGISTERED",
                    prior == null ? null : Replay(prior, Intent(id, tag, input)));
            }, t);
        }, ct);

    private static byte[] Intent(Guid id, string? tag, GrApplyV1 input) => Serialize(new { id, tag, input });

    private static GrAcceptanceResultV1 Replay(GoodsReceiptAcceptanceStoreV1.CommandRow row, byte[] intent)
    {
        if (!row.Intent.AsSpan().SequenceEqual(intent)) throw Conflict();
        return Read<GrAcceptanceResultV1>(row.Result);
    }

    // 调用方已披露当前收货单。原编号属于别的收货单时，先披露那张单再报告冲突。
    private async Task<GoodsReceiptAcceptanceStoreV1.CommandRow?> Prior(OperationsAccessV1 reader, Guid id, Guid key,
        string cut, CancellationToken ct)
    {
        var prior = await Store.Command(reader.ActorId, key, null, cut, ct);
        var target = prior == null ? id : Read<GrAcceptanceResultV1>(prior.Result).ReceiptId;
        if (target == id) return prior;
        await Disclose(reader, target, ct);
        throw Conflict();
    }

    public Task<GrAcceptanceResultV1> ApplyAsync(Guid id, Guid key, string? tag, GrApplyV1 input, CancellationToken ct) =>
        Apply(id, key, tag, input, null, ct);

    private Task<GrAcceptanceResultV1> Apply(Guid id, Guid key, string? tag, GrApplyV1 input, GrClaimV1? claim,
        CancellationToken ct) => Execute(async t =>
    {
        var intent = Intent(id, tag, input);
        var check = await Visit(null, async (reader, cut, token) =>
        {
            var context = await Inspect(reader, id, cut, token);
            return (reader.ActorId, Context: context, Prior: await Prior(reader, id, key, cut, token));
        }, t);
        if (check.Prior != null) return Replay(check.Prior, intent);
        if (key == Guid.Empty || input == null || !Digest(input.Heads)) throw Error("GR_REQUEST_INVALID", 400);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, t);
        var lease = await scope.AcquireAsync(t);
        var reader = await Access("acceptance.apply", t);
        if (reader.ActorId != check.ActorId) throw Missing();
        var held = await purchase.HoldReceiptForAdmissionAsync(reader, scope, lease, id, t);
        var cut = await Receipts.Capture(t);
        var receipt = await purchase.LockedScope(held, cut, t);
        if (await Store.Command(reader.ActorId, key, id, cut, t) != null)
        {
            // 等锁期间同编号已登记。放开写锁，回到按原编号查看的读门，不凭写事务的通用权限披露。
            await tx.RollbackAsync(t);
            return await Visit(null, async (access, seen, token) =>
            {
                await Disclose(access, id, token);
                return Replay(await Store.Command(access.ActorId, key, id, seen, token) ?? throw Missing(), intent);
            }, t);
        }
        // 首次读取后任务范围可能已收窄。版本和状态判断之前，先核全部任务当前仍可看。
        await iqc.RequireCommercialTasksAsync(reader, held, t);
        if (claim != null) await Store.RequireLease(claim, reader.ActorId, t);
        var previous = await Store.Fact(id, null, cut, t);
        var context = check.Context;
        var same = previous != null && previous.ScopeTag == receipt.ScopeTag && previous.Heads == input.Heads;
        if (receipt.ScopeTag != context.Receipt.ScopeTag || input.Heads != context.Heads ||
            tag != GoodsReceiptReductionV1.Tag(receipt, input.Heads, previous?.Id) &&
            !(same && tag == GoodsReceiptReductionV1.Tag(receipt, input.Heads, previous!.PreviousId)))
            throw Error("GR_ACCEPTANCE_STALE", 412);
        if (context.State == "UNIT_NOT_EXACT") throw Error("UNIT_NOT_EXACT", 422);
        if (context.State is not ("READY" or "APPLIED" or "EMPTY_SCOPE")) throw Error("GR_" + context.State, 409);
        var fact = previous;
        GrVerifiedDecisionV1[] verified = [];
        if (context.Sources.Length == 0) await purchase.RequireEmptyScope(held, receipt, t);
        else if (same) await iqc.HoldCommercialReadAsync(db, reader, held, receipt, context.Sources, t);
        else verified = await iqc.HoldCommercialAsync(db, reader, held, receipt, context.Sources, t);
        if (!same)
        {
            fact = GoodsReceiptReductionV1.Reduce(receipt, verified, previous);
            if (fact.Heads != input.Heads) throw Conflict();
            await Store.Append(reader.ActorId, fact, t);
            await Orders.Append(fact, cut, t);
        }
        var result = new GrAcceptanceResultV1(key, id, tag!, input.Heads, fact!.Id, "COMMITTED");
        await Store.Record(reader.ActorId, intent, result, t);
        await owner.ValidateFinalAuthorityAsync(reader, check.ActorId, t);
        await scope.ValidateAsync(lease, t);
        var finalCut = await Receipts.Capture(t);
        if ((await purchase.LockedScope(held, finalCut, t)).ScopeTag != receipt.ScopeTag ||
            (await Store.Fact(id, null, finalCut, t))?.Id != previous?.Id ||
            await IngressState(id, context.Originals, finalCut, t) != context.Ingress) throw Conflict();
        if (verified.Any(v => v.Trace != null))
        {
            // 最后一次等待之后，按同一个数据库时点复核。技术政策期限核全部叶。商业窗口已并入重检周期，
            // 只约束本次新采用的重检结论。锁后读到的上一份事实已记入同一来源的叶，采用时已核过期限。
            // 未受影响的叶与未更正收货相同，商业窗口只须覆盖收货发生时点。
            var recorded = previous?.Lines.Where(l => l.Source != null).ToDictionary(l => l.PartId, l => l.Source);
            var now = await db.Database.SqlQueryRaw<DateTimeOffset>(
                "SELECT pg_catalog.clock_timestamp() AS \"Value\"").SingleAsync(t);
            if (verified.Any(v => now < v.Task.Context.Binding.Scope.From || now >= v.Task.Context.Binding.Scope.Until ||
                v.Task.Cycle is { } cycle && recorded?.GetValueOrDefault(v.Task.Part) != v.Source &&
                (now < cycle.From || now >= cycle.Until)))
                throw Error("IQC_CYCLE_EXPIRED", 409);
        }
        if (claim != null) await Store.RequireLease(claim, reader.ActorId, t);
        await Commit(tx, t);
        return result;
    }, ct);
}
