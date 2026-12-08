using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

// 只在库存 Owner 内发放。PostgreSQL 快照保留当时在途的事务，不以墙钟推断先后。
internal sealed class StockCommittedCutV1
{
    internal sealed record PoolAmounts(StockCommittedCutV1 Cut, decimal Physical, decimal Allocated);
    private sealed record PoolWriteDelta(string Snapshot, decimal Physical, decimal Allocated);

    private readonly CP6Context context;
    private readonly Guid tenant;
    private readonly string snapshot;

    private StockCommittedCutV1(CP6Context context, string snapshot)
        => (this.context, tenant, this.snapshot) = (context, context.CurrentTenantId, snapshot);

    internal static async Task<StockCommittedCutV1> Capture(CP6Context db, CancellationToken ct)
    {
        var snapshot = await db.Database.SqlQueryRaw<string>(
            """SELECT pg_current_snapshot()::text AS "Value" """).SingleAsync(ct);
        return new StockCommittedCutV1(db, snapshot);
    }

    internal static async Task<PoolAmounts?> CapturePool(CP6Context db, IQueryable<Stock> readableStocks, Guid poolId,
        CancellationToken ct)
    {
        // 在同一语句取账面值和快照，仅冲回本事务已经登记的库存写入。实物差额沿用 check_pool_write 的原流水口径。
        var staged = db.Database.SqlQuery<PoolWriteDelta>($"""
            SELECT pg_current_snapshot()::text AS "Snapshot",
                   coalesce(sum(CASE WHEN t."TxnType" IN ('RSV','UNRSV') THEN 0
                                     WHEN t."TxnType"='OUT' THEN -t."Qty" ELSE t."Qty" END),0) AS "Physical",
                   coalesce(sum(w.allocated_delta),0) AS "Allocated"
            FROM cp6_stock_posting_v1.pool_writes w
            JOIN cp6_stock_posting_v1.executions e
              ON (e.tenant_id,e.terminal_owner,e.terminal_id)=(w.tenant_id,w.owner,w.original_id)
            JOIN public."T_StockTransaction" t ON (t."TenantId",t."Id")=(w.tenant_id,w.movement_id)
            WHERE w.tenant_id={db.CurrentTenantId} AND w.pool_id={poolId}
              AND e.writer_xid=pg_current_xact_id_if_assigned()
            """);
        var row = await (from stock in readableStocks
                         where stock.Id == poolId
                         from delta in staged
                         select new { delta.Snapshot, Physical = stock.PhysicalQty - delta.Physical,
                             Allocated = stock.AllocatedQty - delta.Allocated }).SingleOrDefaultAsync(ct);
        return row is null ? null : new(new StockCommittedCutV1(db, row.Snapshot), row.Physical, row.Allocated);
    }

    internal string For(CP6Context db)
    {
        if (!ReferenceEquals(db, context) || db.CurrentTenantId != tenant)
            throw RmaFormalStoreV1.Error("STOCK_CUT_SCOPE_MISMATCH", 409);
        return snapshot;
    }
}
