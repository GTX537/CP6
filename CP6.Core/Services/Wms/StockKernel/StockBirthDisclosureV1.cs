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
          ON p.tenant_id=w.tenant_id AND p.work_id=w.work_id WHERE w.tenant_id={db.CurrentTenantId}
          AND w.application_id={application} AND (convert_from(p.body,'UTF8')::jsonb->>'sourceContract'='STK-QUANTITY-SOURCE/1'
          OR EXISTS(SELECT FROM cp6_stock_return_v1.root_receipts r WHERE r.tenant_id=p.tenant_id AND r.plan_id=p.plan_id
            AND convert_from(r.body,'UTF8')::jsonb ? 'receivedIdentity'))) AS "Value"
        """).SingleAsync(ct);

    internal static async Task<bool> PostingApplication(CP6Context db,Guid application,CancellationToken ct)
    {
        // 登记标志位于原实收计划。旧业务角色可能只持有自己的原件，权限不足按既有入口处理。
        var tx=db.Database.CurrentTransaction;
        var savepoint="posting_lookup_"+Guid.NewGuid().ToString("N");
        if (tx!=null) await tx.CreateSavepointAsync(savepoint,ct);
        try
        {
            var found=await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_rma_formal_v1.physical_work w JOIN cp6_stock_return_v1.plans p
                    ON (p.tenant_id,p.work_id)=(w.tenant_id,w.work_id) WHERE w.tenant_id={db.CurrentTenantId}
                    AND w.application_id={application} AND convert_from(p.body,'UTF8')::jsonb->>'sourceContract'='STK-QUANTITY-SOURCE/1') AS "Value"
                """).SingleAsync(ct);
            if (tx!=null) await tx.ReleaseSavepointAsync(savepoint,ct);
            return found;
        }
        catch (Npgsql.PostgresException error) when (error.SqlState=="42501")
        {
            if (tx!=null)
            {
                await tx.RollbackToSavepointAsync(savepoint,ct);
                await tx.ReleaseSavepointAsync(savepoint,ct);
            }
            return false;
        }
    }

    internal static async Task<bool> RecoveryEnrolled<T>(CP6Context db,string journal,Guid app,Guid command,
        MainOwnerOperationJournalV1.Original? original,Func<T,bool> enrolled,bool lookupMissing,CancellationToken ct)
    {
        try
        {
            // 事务已由被拒的 Owner 结束。这里只识别旧原件的登记标志，不把正文返回给调用方。
            var bytes=original?.Result ?? await db.Database.SqlQuery<byte[]>($"""
                SELECT result_bytes AS "Value" FROM cp6_main_owner_v1.operations
                WHERE tenant_id={db.CurrentTenantId} AND owner={journal} AND operation_id={command}
                """).SingleOrDefaultAsync(ct);
            if (bytes!=null) return enrolled(System.Text.Json.JsonSerializer.Deserialize<T>(bytes)!);
            return lookupMissing && await PostingApplication(db,app,ct);
        }
        catch (Npgsql.PostgresException error) when (error.SqlState=="42501") { return false; }
    }

    internal static async Task<T> RecoverPosting<T>(Func<Task<T>> read,Func<Task<bool>> enrolled)
    {
        try { return await read(); }
        catch (Exception error) when (error is OrderPriceCorrectionException { Status: 403 or 404 } or
            CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1 { Status: 403 or 404 })
        {
            // 外层 Owner 可能在进入原件正文前拒绝。以原流水的登记标志决定其公开错误合同。
            if (await enrolled()) throw Hidden();
            throw;
        }
    }

    internal static async Task<T> DisclosePosting<T>(bool enrolled,Func<Task<T>> read)
    {
        try { return await read(); }
        catch (OrderPriceCorrectionException error) when (enrolled && error.Status is 403 or 404) { throw Hidden(); }
        catch (CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1 error) when (enrolled && error.Status is 403 or 404) { throw Hidden(); }
    }

    internal static async Task<bool> OpaqueAddress(CP6Context db,Guid application,CancellationToken ct)=>
        await Registered(db,application,ct) || !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_rma_formal_v1.heads WHERE tenant_id={db.CurrentTenantId} AND id={application}) AS "Value"
            """).SingleAsync(ct);

    private sealed record RootQuantity(Guid Root,string Line,decimal Amount);
    internal static async Task<bool> Require(CP6Context db,OperationsAccessV1 receiptAccess,RmaInboundReceiptResultV1 result,CancellationToken ct)
    {
        var movements=result.PhysicalReceipts.Select(r=>Guid.Parse(r.MovementRef.Id)).Distinct().ToArray();
        if(movements.Length==0)return false;
        var born=await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT movement_id AS "Value" FROM cp6_stock_return_v1.root_receipts
            WHERE tenant_id={db.CurrentTenantId} AND movement_id=ANY({movements}) AND convert_from(body,'UTF8')::jsonb ? 'receivedIdentity'
            """).ToArrayAsync(ct);
        if(born.Length==0 && result.QuantitySourceContract!="STK-QUANTITY-SOURCE/1")return false;
        var stock=await receiptAccess.SourceAsync(OperationsOwnerV1.Stock,ct);
        if(result.StockResult.Result is not {} saved || !movements.ToHashSet().SetEquals(saved.RelatedMovementIds))
            throw Hidden();
        var originalRoots=saved.Roots.Select(r=>new RootQuantity(r.RootId,r.LineKey,StockRmaPostingV1.Number(r.Quantity))).ToHashSet();
        var stored=await db.Database.SqlQuery<RootQuantity>($"""
            SELECT root_id AS "Root",line_key AS "Line",sum(range_to-range_from) AS "Amount"
            FROM cp6_stock_return_v1.root_receipts WHERE tenant_id={db.CurrentTenantId} AND movement_id=ANY({movements})
            GROUP BY root_id,line_key
            """).ToArrayAsync(ct);
        if(!originalRoots.SetEquals(stored) || !saved.LedgerEntries.SequenceEqual(await StockMovementSequenceV1.Entries(db,movements,ct)))
            throw Hidden();
        var pools=saved.PoolVersions.Select(p=>p.PoolId).Concat(saved.LedgerEntries.Select(p=>p.PoolId)).Distinct().ToArray();
        // 普通工作读取和原键恢复都按实际池 ID、流水、原份额与当前库位验证。
        async Task Check(CancellationToken token)
        {
            var locations=result.PhysicalReceipts.Select(r=>r.LocationId).Distinct().ToArray();
            if(await receiptAccess.InventoryTransactions().CountAsync(x=>movements.Contains(x.Id),token)!=movements.Length ||
               await receiptAccess.TransferLocations().CountAsync(l=>locations.Contains(l.Id),token)!=locations.Length ||
               await stock.InventoryStocks().CountAsync(x=>pools.Contains(x.Id),token)!=pools.Length ||
               await stock.InventoryTransactions().CountAsync(x=>movements.Contains(x.Id),token)!=movements.Length ||
               await stock.TransferLocations().CountAsync(l=>locations.Contains(l.Id),token)!=locations.Length)
                throw Hidden();
        }
        await Check(ct);receiptAccess.AtCommit(Check);
        return true;
    }
}
