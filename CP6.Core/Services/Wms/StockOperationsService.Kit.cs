using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.KitCompositionV1;

namespace CP6.Core.Services.Wms;

public sealed partial class StockOperationsService
{
    // 与库存原件同一事务、同一已提交快照。只把本次捕获的完整原页给套件参加者。
    internal async Task<StockSourceCutStoreV1.Capture> KitCut(OperationsAccessV1 access, Guid[] ids,
        StockRequestedUseV1 use, CancellationToken ct)
    {
        RequireNativeSource(access);
        if (storage != null || restrictions is not IStockRestrictionCutSourceV1)
            throw Fail("KIT_STOCK_USE_UNPROVEN");
        var id = Guid.NewGuid();
        var first = await CaptureStockSourceWithinOwnerAsync(access, new(id, ids, use, 200), ct);
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_stock_posting_v1.source_cuts
            WHERE tenant_id={db.CurrentTenantId} AND actor_id={access.ActorId} AND cut_id={id}
              AND writer_xid=pg_current_xact_id_if_assigned()
            """).SingleAsync(ct);
        var capture = JsonSerializer.Deserialize<StockSourceCutStoreV1.Capture>(bytes, StockPlanContractV1.Wire)
            ?? throw Fail("KIT_STOCK_CUT_UNAVAILABLE", 503);
        if (capture.Manifest.RequestedUse != use ||
            !StockSourcePageV1.IsComplete(first.Manifest, new[] { first }.Concat(capture.Cursors.Select(c => capture.Page(c)))))
            throw Fail("KIT_STOCK_COVERAGE_UNKNOWN");
        access.AtCommit(async last =>
        {
            var request = new StockSourceCutRequestV1(id, capture.Manifest.PoolIds, use, 200);
            var (cut, pools) = await StockCommittedCutV1.CapturePools(db, access.InventoryStocks(), request.PoolIds, last, true);
            if (cut == null || pools.Length != request.PoolIds.Length) throw Hidden();
            var latest = await StockSourceFactsV1.Read(db, access, cut, pools, request,
                restrictions as IStockRestrictionCutSourceV1, false, last);
            if (latest.Gap != null || !latest.Frontier.SequenceEqual(capture.Manifest.NativeFrontier) ||
                StockSourcePageV1.Content(capture.Manifest, latest.Facts) != capture.Manifest.ContentDigest)
                throw Fail("KIT_STOCK_CHANGED", 412);
        });
        return capture;
    }

    internal async Task DiscloseKitCut(OperationsAccessV1 access, KitCompositionPlanV1 plan, CancellationToken ct)
    {
        RequireNativeSource(access);
        if (storage != null) throw Hidden();
        var capture = await new StockSourceCutStoreV1(db, plan.CutActor).Read(plan.Cut.CutId, ct) ?? throw Hidden();
        if (Hash(capture.Manifest) != Hash(plan.Cut) || capture.Manifest.ContentDigest != StockSourcePageV1.Content(capture.Manifest, capture.Facts))
            throw Hidden();
        await RequireDisclosure(access, capture, ct);
    }
}
