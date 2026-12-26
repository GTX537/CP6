using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

// 只在库存 Owner 内发放。PostgreSQL 快照保留当时在途的事务，不以墙钟推断先后。
internal sealed class StockCommittedCutV1
{
    internal sealed record PoolAmounts(StockCommittedCutV1 Cut, decimal Physical, decimal Allocated);
    internal sealed record PoolRow(Guid Id, string Snapshot, DateTimeOffset ObservedAt, decimal Physical, decimal Allocated, string Warehouse,
        string Location, string Product, string Lot, string OwnerType, string? OwnerCode, string? Unit, Guid[]? UnexplainedMovements,
        bool PendingVersion, bool HasStagedWrite);
    private sealed record PoolWriteDelta(Guid PoolId, decimal Physical, decimal Allocated);
    private sealed record CutClock(string Snapshot, DateTimeOffset ObservedAt);
    private sealed record LegacyPool(Guid Id, Guid[] Movements, bool PendingVersion);

    private readonly CP6Context context;
    private readonly Guid tenant;
    private readonly string snapshot;

    internal DateTimeOffset ObservedAt { get; }

    private StockCommittedCutV1(CP6Context context, string snapshot, DateTimeOffset observedAt)
        => (this.context, tenant, this.snapshot, ObservedAt) = (context, context.CurrentTenantId, snapshot, observedAt);

    internal static async Task<StockCommittedCutV1> Capture(CP6Context db, CancellationToken ct)
    {
        var clock = await db.Database.SqlQueryRaw<CutClock>(
            """SELECT pg_current_snapshot()::text AS "Snapshot",statement_timestamp() AS "ObservedAt" """).SingleAsync(ct);
        return new StockCommittedCutV1(db, clock.Snapshot, clock.ObservedAt);
    }

    internal static async Task<PoolAmounts?> CapturePool(CP6Context db, IQueryable<Stock> readableStocks, Guid poolId,
        CancellationToken ct)
    {
        var (cut, rows) = await CapturePools(db, readableStocks, [poolId], ct);
        var row = rows.SingleOrDefault();
        return row is null ? null : new(cut!, row.Physical, row.Allocated);
    }

    internal static async Task<(StockCommittedCutV1? Cut, PoolRow[] Rows)> CapturePools(CP6Context db,
        IQueryable<Stock> readableStocks, Guid[] poolIds, CancellationToken ct, bool includeHistory = false)
    {
        // 在同一语句取账面值和快照，仅冲回本事务已经登记的库存写入。实物差额沿用 check_pool_write 的原流水口径。
        var staged = db.Database.SqlQuery<PoolWriteDelta>($"""
            SELECT w.pool_id AS "PoolId",
                   sum(CASE WHEN t."TxnType" IN ('RSV','UNRSV') THEN 0
                            WHEN t."TxnType"='OUT' THEN -t."Qty" ELSE t."Qty" END) AS "Physical",
                   sum(w.allocated_delta) AS "Allocated"
            FROM cp6_stock_posting_v1.pool_writes w
            LEFT JOIN cp6_stock_posting_v1.legs l ON (l.tenant_id,l.movement_id)=(w.tenant_id,w.movement_id)
            JOIN cp6_stock_posting_v1.executions e ON (e.tenant_id,e.terminal_id)=(w.tenant_id,w.original_id)
              AND e.terminal_owner=CASE WHEN w.owner='WMS_DISPOSITION' THEN l.terminal_owner ELSE w.owner END
            JOIN public."T_StockTransaction" t ON (t."TenantId",t."Id")=(w.tenant_id,w.movement_id)
            WHERE w.tenant_id={db.CurrentTenantId} AND w.pool_id=ANY({poolIds})
              AND e.writer_xid=pg_current_xact_id_if_assigned()
            GROUP BY w.pool_id
            """);
        var snapshot = db.Database.SqlQueryRaw<CutClock>("""
            SELECT pg_current_snapshot()::text AS "Snapshot",statement_timestamp() AS "ObservedAt"
            """);
        // 在同一语句识别未解释流水和可能含有自写的行。以顶层 xid8 为基准还原 xmin 的纪元，
        // 能识别已释放保存点的子事务。快照上界之外的候选版本没有提交证明。
        var legacy = includeHistory ? db.Database.SqlQuery<LegacyPool>($"""
            SELECT p."Id" AS "Id", ARRAY(
              SELECT t."Id" FROM public."T_StockTransaction" t
              WHERE (t."TenantId",t."WarehouseCd",t."LocationCd",t."ProductCd",t."LotNo") =
                    (p."TenantId",p."WarehouseCd",p."LocationCd",p."ProductCd",p."LotNo") AND NOT t."IsDeleted"
                AND NOT EXISTS (
                  SELECT FROM cp6_stock_posting_v1.pool_writes w
                  LEFT JOIN cp6_stock_posting_v1.legs l ON (l.tenant_id,l.movement_id)=(w.tenant_id,w.movement_id)
                  JOIN cp6_stock_posting_v1.executions e ON (e.tenant_id,e.terminal_id)=(w.tenant_id,w.original_id)
                    AND e.terminal_owner=CASE WHEN w.owner='WMS_DISPOSITION' THEN l.terminal_owner ELSE w.owner END
                  JOIN cp6_stock_return_v1.movement_sequences s ON (s.tenant_id,s.pool_id,s.movement_id)=(w.tenant_id,w.pool_id,w.movement_id)
                  WHERE (w.tenant_id,w.pool_id,w.movement_id)=(p."TenantId",p."Id",t."Id")
                )
              LIMIT {StockSourceFactsV1.Limit + 1}
            ) AS "Movements",
            CASE
              WHEN writer.id IS NULL OR version_offset.distance >= 2147483648 OR p.xmin::text::numeric < 3 THEN false
              WHEN row_version.id >= pg_snapshot_xmax(pg_current_snapshot()) THEN true
              ELSE pg_xact_status(row_version.id) IS DISTINCT FROM 'committed'
            END AS "PendingVersion"
            FROM public."T_Stock" p
            CROSS JOIN LATERAL (SELECT pg_current_xact_id_if_assigned() AS id) writer
            CROSS JOIN LATERAL (
              SELECT mod(p.xmin::text::numeric - (writer.id::xid)::text::numeric + 4294967296, 4294967296) AS distance
            ) version_offset
            CROSS JOIN LATERAL (SELECT (writer.id::text::numeric + version_offset.distance)::text::xid8 AS id) row_version
            WHERE p."TenantId"={db.CurrentTenantId} AND p."Id"=ANY({poolIds})
            """) : db.Database.SqlQueryRaw<LegacyPool>("""
            SELECT NULL::uuid AS "Id",NULL::uuid[] AS "Movements",false AS "PendingVersion" WHERE false
            """);
        var rows = await (from stock in readableStocks
                          where poolIds.Contains(stock.Id)
                          join delta in staged on stock.Id equals delta.PoolId into changes
                          from delta in changes.DefaultIfEmpty()
                          join unexplained in legacy on stock.Id equals unexplained.Id into history
                          from unexplained in history.DefaultIfEmpty()
                          from cut in snapshot
                          select new PoolRow(stock.Id, cut.Snapshot, cut.ObservedAt, stock.PhysicalQty - ((decimal?)delta.Physical ?? 0m),
                              stock.AllocatedQty - ((decimal?)delta.Allocated ?? 0m), stock.WarehouseCd,
                              stock.LocationCd, stock.ProductCd, stock.LotNo, stock.OwnerType, stock.OwnerCd, stock.UnitCd,
                               unexplained.Movements, (bool?)unexplained.PendingVersion ?? false, (Guid?)delta.PoolId != null))
            .ToArrayAsync(ct);
        return (rows.Length == 0 ? null : new StockCommittedCutV1(db, rows[0].Snapshot, rows[0].ObservedAt), rows);
    }

    internal string For(CP6Context db)
    {
        if (!ReferenceEquals(db, context) || db.CurrentTenantId != tenant)
            throw RmaFormalStoreV1.Error("STOCK_CUT_SCOPE_MISMATCH", 409);
        return snapshot;
    }
}
