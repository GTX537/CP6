using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

internal static class StockPostingDisclosureV1
{
    internal static async Task<OperationsAccessV1> StockReader(OperationsAccessV1 parent,CancellationToken ct)
    {
        try { return await parent.SourceAsync(OperationsOwnerV1.Stock,ct); }
        catch (CP6.Core.Services.Erp.OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        { throw StockBirthDisclosureV1.Hidden(); }
    }

    internal static async Task Require(CP6Context db,OperationsAccessV1 parent,ReturnStockResponseV1 response,CancellationToken ct,
        StockCapacityProofV1? capacityGroup=null)
    {
        if (response.QuantitySourceContract!="STK-QUANTITY-SOURCE/1") return;
        if (response.Result==null || response.Status!="SUCCEEDED") throw StockBirthDisclosureV1.Hidden();
        var stock=await StockReader(parent,ct);
        var result=response.Result;
        var movements=result.RelatedMovementIds;
        if (movements.Length==0 || movements.Distinct().Count()!=movements.Length ||
            !result.LedgerEntries.SequenceEqual(await StockMovementSequenceV1.Entries(db,movements,ct))) throw StockBirthDisclosureV1.Hidden();
        var locations=result.CapacityTransitions?.Select(c=>c.Location).Distinct().ToArray()??[];
        if(capacityGroup!=null)
        {
            var canonical=new StockSourceCanonicalV1(response.Locator.Producer,response.Locator.ExecutionKey);
            var expected=StockCapacityGroupV1.Groups(response.OperationId,canonical,capacityGroup).ToDictionary(g=>g.Domain);
            foreach(var batch in (result.CapacityTransitions??[]).GroupBy(c=>(c.Environment,c.Sandbox,c.OperationKey,c.Digest)))
            {
                var (environment,sandbox,operation,digest)=batch.Key;
                var space=new CapacityOccupancyStoreV1.Space(environment,response.Simulation?"SIMULATION":"PRODUCTION",sandbox);
                var stored=await CapacityOccupancyStoreV1.ReadGroup(db,space,operation,digest,ct);
                if(stored==null || !expected.Remove(stored.Domain,out var group) ||
                    CapacityOccupancyStoreV1.GroupDigest(stored)!=CapacityOccupancyStoreV1.GroupDigest(group) ||
                    !group.Items.Select(i=>(i.Location,i.Basis.Fragment.Root!.Value)).SequenceEqual(batch.Select(c=>(c.Location,c.Root))) ||
                    group.Items.Any(i=>!result.Roots.Any(r=>r.LineKey==i.LineKey && r.RootId==i.Basis.Fragment.Root)))
                    throw StockBirthDisclosureV1.Hidden();
            }
            if(expected.Count!=0) throw StockBirthDisclosureV1.Hidden();
            locations=capacityGroup.Sets.Select(s=>s.Location)
                .Concat(capacityGroup.Sets.SelectMany(s=>s.Metrics).Select(m=>m.Domain.LocationId)).Distinct().ToArray();
        }
        else foreach (var transition in result.CapacityTransitions??[])
        {
            var sandbox=transition.Sandbox??Guid.Empty;
            var present=await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_capacity_v1.operations WHERE tenant_id={db.CurrentTenantId}
                  AND environment_id={transition.Environment} AND sandbox_id={sandbox} AND result_digest={transition.Digest}
                  AND (convert_from(result_bytes,'UTF8')::jsonb->'operation'->>'key')={transition.OperationKey}
                  AND (convert_from(result_bytes,'UTF8')::jsonb->'result'->'domain'->>'locationId')::uuid={transition.Location}) AS "Value"
                """).SingleAsync(ct);
            if (!present || !result.Roots.Any(r=>r.RootId==transition.Root) ||
                !await stock.TransferLocations().AnyAsync(l=>l.Id==transition.Location,ct)) throw StockBirthDisclosureV1.Hidden();
        }
        var pools=result.PoolVersions.Select(p=>p.PoolId).Concat(result.LedgerEntries.Select(l=>l.PoolId)).Distinct().ToArray();
        async Task Check(CancellationToken token)
        {
            var located=from pool in stock.InventoryStocks()
                        join location in stock.TransferLocations() on new { pool.WarehouseCd,pool.LocationCd }
                            equals new { location.WarehouseCd,location.LocationCd }
                        where pools.Contains(pool.Id) select pool.Id;
            if (await stock.TransferLocations().CountAsync(l=>locations.Contains(l.Id),token)!=locations.Length ||
                await stock.InventoryTransactions().CountAsync(x=>movements.Contains(x.Id),token)!=movements.Length ||
                await located.Distinct().CountAsync(token)!=pools.Length)
                throw StockBirthDisclosureV1.Hidden();
        }
        await Check(ct);
        parent.AtCommit(Check);
    }
}
