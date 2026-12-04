using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

// 由已核来源的库存参加者创建。事务末尾数据库还会核对实际流水与原 Owner 的正式结果。
internal sealed record StockPostingPoolWriterV1(string Owner,Guid OriginalId,ReturnStockDimensionsV1 Dimensions,decimal AllocationDelta=0,Guid? PlaceSite=null)
{
    internal static string DimensionKey(ReturnStockDimensionsV1 value) =>
        StockPlanContractV1.Digest("STK-POOL-DIMENSIONS/1",new
        {
            value.SiteId, value.ProductRef,value.TechnicalIdentity,value.Owner,
            value.OriginPurposeRef,value.BaseUomRef,value.PrecisionPolicyRef,value.Lot
        });

    internal async Task Record(CP6Context db,Stock pool,StockTransaction movement,CancellationToken ct)
    {
        if (pool.RowVersion is not {Length:>0} || db.Database.CurrentTransaction==null || pool.PhysicalQty<0 ||
            pool.AllocatedQty<0 || pool.AvailableQty<0 || pool.PhysicalQty!=pool.AvailableQty+pool.AllocatedQty)
            throw RmaFormalStoreV1.Error("STOCK_QUANTITY_INVARIANT",422);
        var dimension=DimensionKey(Dimensions with { SiteId=PlaceSite??Dimensions.SiteId });
        var delta=movement.TxnType switch { WmsTxnType.RSV or WmsTxnType.UNRSV=>0m,WmsTxnType.OUT=>-movement.Qty,_=>movement.Qty };
        var before=pool.PhysicalQty-delta;
        if (before!=0 && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.pool_writes
                WHERE tenant_id={db.CurrentTenantId} AND pool_id={pool.Id}) AS "Value"
            """).SingleAsync(ct))
        {
            var births=await db.Database.SqlQuery<byte[]>($"""
                SELECT r.body AS "Value" FROM cp6_stock_return_v1.root_receipts r
                JOIN cp6_stock_return_v1.movement_sequences m USING (tenant_id,movement_id)
                WHERE m.tenant_id={db.CurrentTenantId} AND m.pool_id={pool.Id}
                """).ToArrayAsync(ct);
            decimal known=0;
            foreach (var body in births)
            {
                using var row=System.Text.Json.JsonDocument.Parse(body);
                var saved=row.RootElement;
                if (!saved.TryGetProperty("receivedIdentity",out _) ||
                    saved.GetProperty("dimensions").Deserialize<ReturnStockDimensionsV1>(RmaFormalStoreV1.Json) is not {} dims ||
                    DimensionKey(dims)!=dimension) throw RmaFormalStoreV1.Error("STOCK_POOL_DIMENSION_UNPROVEN",422);
                var span=saved.GetProperty("span").Deserialize<ReturnStockSpanV1>(RmaFormalStoreV1.Json)!;
                known+=StockRmaPostingV1.Number(span.To)-StockRmaPostingV1.Number(span.From);
            }
            if (known!=before || await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_stock_return_v1.movement_sequences m
                    WHERE tenant_id={db.CurrentTenantId} AND pool_id={pool.Id} AND movement_id<>{movement.Id}
                    AND NOT EXISTS(SELECT FROM cp6_stock_return_v1.root_receipts r
                        WHERE (r.tenant_id,r.movement_id)=(m.tenant_id,m.movement_id))) AS "Value"
                """).SingleAsync(ct)) throw RmaFormalStoreV1.Error("STOCK_POOL_DIMENSION_UNPROVEN",422);
        }
        var existing=await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.pool_writes WHERE tenant_id={db.CurrentTenantId}
                AND pool_id={pool.Id} AND dimension_digest<>{dimension}) AS "Value"
            """).SingleAsync(ct);
        if (existing) throw RmaFormalStoreV1.Error("STOCK_POOL_DIMENSION_CONFLICT",409);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.pool_writes(tenant_id,pool_id,row_version,warehouse,location,product,lot,
              movement_id,owner,original_id,dimension_digest,allocated_delta)
            VALUES({db.CurrentTenantId},{pool.Id},{pool.RowVersion},{pool.WarehouseCd},{pool.LocationCd},{pool.ProductCd},
              {pool.LotNo},{movement.Id},{Owner},{OriginalId},{dimension},{AllocationDelta})
            """,ct);
    }

    internal static async Task<bool> FromReceipt(CP6Context db,Guid movement,CancellationToken ct)
    {
        // 只读旧合同已有的接收计划，历史原件不依赖新 schema 的读取权限。
        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_stock_return_v1.root_receipts r JOIN cp6_stock_return_v1.plans p
                ON (p.tenant_id,p.plan_id)=(r.tenant_id,r.plan_id) WHERE r.tenant_id={db.CurrentTenantId}
                AND r.movement_id={movement} AND convert_from(p.body,'UTF8')::jsonb->>'sourceContract'='STK-QUANTITY-SOURCE/1') AS "Value"
            """).SingleAsync(ct);
    }
}
