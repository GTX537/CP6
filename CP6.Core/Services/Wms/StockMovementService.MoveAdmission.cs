using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms.StockKernel;

namespace CP6.Core.Services.Wms;

public partial class StockMovementService
{
    internal async Task<ReturnStockResponseV1> PostManagedMoveAsync(IStockMoveOwnerV1 source, ReturnStockPlanRefV1 intent,
        Guid command, CancellationToken ct)
    {
        try
        {
            return await (_owner ?? throw StockProfileRegistryV1.NativeRequired()).ExecuteAsync(
                OperationsOwnerV1.Stock, "query", true,
                (root, t) => PostSourceWithinOwnerAsync(root, source, intent, command, t), ct);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw StockMoveAdmissionV1.Hidden(); }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { throw StockMoveAdmissionV1.Hidden(); }
    }

    // 库存原生写围栏下的采购来源预核。这里不调用过账，不生成外层事务之外仍可使用的凭证。
    internal async Task CheckPurchaseMoveAsync(IStockQuantitySourceV1 source, ReturnStockPlanRefV1 intent,
        IqcInspectionOwnerV1 iqc, CancellationToken ct)
    {
        try
        {
            await (_owner ?? throw StockProfileRegistryV1.NativeRequired()).ExecuteAsync(OperationsOwnerV1.Stock, "edit", true,
                async (parent, t) =>
                {
                    await HoldPurchaseMoveWithinOwnerAsync(parent, source, intent, iqc, t);
                    return true;
                }, ct);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw StockMoveAdmissionV1.Hidden(); }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { throw StockMoveAdmissionV1.Hidden(); }
    }

    internal async Task<StockMoveAdmissionV1> HoldPurchaseMoveWithinOwnerAsync(OperationsAccessV1 parent,
        IStockQuantitySourceV1 source, ReturnStockPlanRefV1 intent, IqcInspectionOwnerV1 iqc, CancellationToken ct)
        => await HoldMoveCoreAsync(parent, source, intent, iqc, ct, null) ?? throw StockProfileRegistryV1.Unproven();

    private async Task<StockMoveAdmissionV1?> HoldMoveCoreAsync(OperationsAccessV1 parent,
        IStockQuantitySourceV1 source, ReturnStockPlanRefV1 intent, IqcInspectionOwnerV1 iqc, CancellationToken ct,
        StockMoveBatchV1? move)
    {
        RequireParentTransaction();
        OperationsOwnerV1.RequireStockRoot(_db, parent);
        try
        {
            var access = await parent.ActionAsync(OperationsOwnerV1.Stock, "edit", ct);
            var reader = (await StockPostingDisclosureV1.StockReader(access, ct)).ForStockRead(_db);
            var current = await Read(ct);
            var address = StockPostingProviderV1.Validate(_db, reader, source, intent, current);
            await RequirePlanRead(reader, current, ct);
            var planned = RmaFormalStoreV1.Digest(address);
            move?.RequirePlan(current, address);
            var roots = address.RootIds!.Distinct().Order().ToArray();
            var snapshot = (await StockCommittedCutV1.Capture(_db, ct)).For(_db);
            var births = await StockMoveAdmissionV1.Locate(_db, roots, snapshot, ct);
            var held = await iqc.HoldPurchaseMoveAsync(_db, reader, births, async t =>
            {
                var reread = await Read(t);
                var located = StockPostingProviderV1.Validate(_db, reader, source, intent, reread);
                move?.RequirePlan(reread, located);
                if (RmaFormalStoreV1.Digest(located) != planned) throw StockProfileRegistryV1.Unproven();
                return located;
            }, ct, move);
            if (held == null) return null;
            await held.RegisterAtCommitAsync(_db, parent, intent, planned, ct);
            return held;

            async Task<StockPostingAuthorityV1> Read(CancellationToken t)
            {
                var plan = await source.ReadPlanAsync(_db, reader, intent, t) ?? throw StockMoveAdmissionV1.Hidden();
                if (plan.Scope.Tenant != _db.CurrentTenantId || plan.Scope.Actor != reader.ActorId ||
                    !ReferenceEquals(plan.Scope.Transaction, _db.Database.CurrentTransaction) ||
                    plan.Scope.Mode != "REAL" || plan.Scope.Sandbox != null || plan.Scope.Environment != iqc.StockEnvironment ||
                    plan.Manifest.PostingKind is not ("MOVE" or "TRANSIT_DISPATCH" or "TRANSIT_RECEIVE"))
                    throw StockMoveAdmissionV1.Hidden();
                await RequirePostingEnvironment(plan.Scope.Environment, t);
                return plan;
            }
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw StockMoveAdmissionV1.Hidden(); }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { throw StockMoveAdmissionV1.Hidden(); }
    }
}
