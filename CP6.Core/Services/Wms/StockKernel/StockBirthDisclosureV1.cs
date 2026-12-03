using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

internal static class StockBirthDisclosureV1
{
    internal static OrderPriceCorrectionException Hidden()=>new("STOCK_ORIGINAL_NOT_FOUND",404);
    internal static Task<bool> Registered(CP6Context db,Guid application,CancellationToken ct)=>db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT 1 FROM cp6_rma_formal_v1.physical_work w JOIN cp6_stock_return_v1.plans p
          ON p.tenant_id=w.tenant_id AND p.work_id=w.work_id JOIN cp6_stock_return_v1.root_receipts r
          ON r.tenant_id=p.tenant_id AND r.plan_id=p.plan_id WHERE w.tenant_id={db.CurrentTenantId}
          AND w.application_id={application} AND convert_from(r.body,'UTF8')::jsonb ? 'receivedIdentity') AS "Value"
        """).SingleAsync(ct);

    internal static async Task<bool> OpaqueAddress(CP6Context db,Guid application,CancellationToken ct)=>
        await Registered(db,application,ct) || !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_rma_formal_v1.heads WHERE tenant_id={db.CurrentTenantId} AND id={application}) AS "Value"
            """).SingleAsync(ct);

    internal static async Task Require(CP6Context db,OperationsAccessV1 receiptAccess,RmaInboundReceiptResultV1 result,CancellationToken ct)
    {
        var movements=result.PhysicalReceipts.Select(r=>Guid.Parse(r.MovementRef.Id)).Distinct().ToArray();
        if(movements.Length==0)return;
        var born=await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT movement_id AS "Value" FROM cp6_stock_return_v1.root_receipts
            WHERE tenant_id={db.CurrentTenantId} AND movement_id=ANY({movements}) AND convert_from(body,'UTF8')::jsonb ? 'receivedIdentity'
            """).ToArrayAsync(ct);
        if(born.Length==0)return;
        var stock=await receiptAccess.SourceAsync(OperationsOwnerV1.Stock,ct);
        if(result.StockResult.Result is not {} saved || !movements.ToHashSet().SetEquals(saved.RelatedMovementIds))
            throw Hidden();
        // 库存根是该收货行的原生份额。普通工作读取、命令重放和查原键共享同一个实收、流水和库位门。
        async Task Check(CancellationToken token)
        {
            var locations=result.PhysicalReceipts.Select(r=>r.LocationId).Distinct().ToArray();
            if(await receiptAccess.InventoryTransactions().CountAsync(x=>movements.Contains(x.Id),token)!=movements.Length ||
               await receiptAccess.TransferLocations().CountAsync(l=>locations.Contains(l.Id),token)!=locations.Length ||
               await stock.InventoryTransactions().CountAsync(x=>movements.Contains(x.Id),token)!=movements.Length ||
               await stock.TransferLocations().CountAsync(l=>locations.Contains(l.Id),token)!=locations.Length)
                throw Hidden();
        }
        await Check(ct);receiptAccess.AtCommit(Check);
    }
}
