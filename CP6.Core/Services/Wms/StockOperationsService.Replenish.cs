using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

public sealed partial class StockOperationsService
{
    // 补货和库存共享 Main 原生事务。只允许本次捕获者在事务内拼回自己的新页。
    internal async Task<StockSourceCutStoreV1.Capture> CaptureReplenish(OperationsAccessV1 access,
        Guid[] pools, StockRequestedUseV1 use, CancellationToken ct)
    {
        if (storage != null || restrictions is not IStockRestrictionCutSourceV1 || use.Action != "MOVE")
            throw new OrderPriceCorrectionException("REP_STOCK_SOURCE_UNAVAILABLE", 503);
        var id = Guid.NewGuid();
        var first = await CaptureStockSourceWithinOwnerAsync(access, new(id, pools, use), ct);
        var body = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_stock_posting_v1.source_cuts
            WHERE tenant_id={db.CurrentTenantId} AND actor_id={access.ActorId} AND cut_id={id}
              AND writer_xid=pg_current_xact_id_if_assigned()
            """).SingleAsync(ct);
        var capture = JsonSerializer.Deserialize<StockSourceCutStoreV1.Capture>(body, StockPlanContractV1.Wire)!;
        if (!StockSourcePageV1.IsComplete(first.Manifest, new[] { first }.Concat(capture.Cursors.Select(c => capture.Page(c)))))
            throw new OrderPriceCorrectionException("REP_COMPLETE_CUT_REQUIRED", 409);
        return capture;
    }

    internal async Task<StockSourceCutStoreV1.Capture> ReplenishOriginal(OperationsAccessV1 access,
        Guid capturedBy, Guid id, string digest, CancellationToken ct)
    {
        RequireNativeSource(access);
        if (storage != null) throw StockBirthDisclosureV1.Hidden();
        var original = await new StockSourceCutStoreV1(db, capturedBy).Read(id, ct) ?? throw StockBirthDisclosureV1.Hidden();
        await RequireDisclosure(access, original, ct);
        if (original.Manifest.ContentDigest != digest ||
            !StockSourcePageV1.IsComplete(original.Manifest, new[] { original.Page(null) }.Concat(original.Cursors.Select(c => original.Page(c)))))
            throw StockBirthDisclosureV1.Hidden();
        return original;
    }

    // 项目原表锁覆盖实物写者。技术、质量、盘点、召回、库位等专业头仍需在最终决定点重读。
    internal async Task RequireReplenishCurrent(OperationsAccessV1 access, StockSourceManifestV1 expected,
        CancellationToken ct)
    {
        RequireNativeSource(access);
        if (storage != null || restrictions is not IStockRestrictionCutSourceV1 provider ||
            expected.RequestedUse is not { Action: "MOVE" } use)
            throw new OrderPriceCorrectionException("REP_STOCK_SOURCE_UNAVAILABLE", 503);
        var ids = expected.PoolIds;
        await RequireRequestedUse(access, use, ids, ct);
        var (cut, pools) = await StockCommittedCutV1.CapturePools(db, access.InventoryStocks(), ids, ct, includeHistory:true);
        if (cut == null || pools.Length != ids.Length) throw StockBirthDisclosureV1.Hidden();
        var facts = await StockSourceFactsV1.Read(db, access, cut, pools, new(expected.CutId, ids, use), provider, false, ct);
        if (facts.Gap != null || !expected.NativeFrontier.SequenceEqual(facts.Frontier) ||
            StockSourcePageV1.Content(expected, facts.Facts) != expected.ContentDigest)
            throw new OrderPriceCorrectionException("REP_SOURCE_CHANGED", 412);
    }
}
