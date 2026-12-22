using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptProviderV1
{
    private sealed record ReceiptRoot(Guid Id, Guid ArrivalId);
    private sealed record AliasRow(Guid Root, string Kind, Guid Id, string Digest);

    // 登记和授权可以有多个运输键。计量只取原到货坐标上的实际叶。
    internal async Task<(PoArrivalScope[] Arrivals, PoReceiptPath[] Paths)> PurchaseCut(OperationsAccessV1 reader,
        InboundReceiptProtocolV1 inbound, Guid order, Guid revision, Guid release, bool write, CancellationToken ct)
    {
        if (!reader.OwnsContext(db)) throw Hidden();
        await RequireAction(reader.ActorId,"query",ct);
        var tenant = db.CurrentTenantId;
        var cut = await store.Capture(ct);
        var environment = await store.Environment(ct);
        if (environment==Guid.Empty) throw Hidden();
        var arrivals = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM cp6_pur_gr_v1.arrivals WHERE tenant_id={tenant} AND po_id={order}
              AND environment_id={environment} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot)) ORDER BY id
            """).ToArrayAsync(ct);
        var roots = await db.Database.SqlQuery<ReceiptRoot>($"""
            SELECT id AS "Id",arrival_id AS "ArrivalId" FROM cp6_pur_gr_v1.receipts WHERE tenant_id={tenant} AND po_id={order}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot)) ORDER BY id
            """).ToArrayAsync(ct);
        if (write)
        {
            foreach (var id in arrivals) await store.HoldArrival(id,ct);
            foreach (var root in roots) await store.HoldReceipt(root.Id,ct);
        }
        var ids = arrivals.Concat(roots.Select(r=>r.Id)).ToArray();
        var commands = await db.Database.SqlQuery<AliasRow>($"""
            SELECT root_id AS "Root",kind AS "Kind",id AS "Id",input_digest AS "Digest"
            FROM cp6_pur_gr_v1.commands WHERE tenant_id={tenant} AND root_id=ANY({ids})
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot)) ORDER BY kind,id,actor_id
            """).ToArrayAsync(ct);
        PoWorkAlias[] Aliases(Guid id) => commands.Where(c=>c.Root==id).Select(c=>new PoWorkAlias(c.Kind,c.Id,c.Digest)).ToArray();
        var incoming = new List<PoArrivalScope>();
        foreach (var id in arrivals)
        {
            var row = await store.Arrival(id,cut,ct) ?? throw Hidden();
            var arrival = await RequireArrivalRead(row,reader.ActorId,ct);
            if (arrival.PoId!=order || arrival.Id!=id || Hash(arrival)!=row.Digest) throw Hidden();
            incoming.Add(new(id,row.Digest,Aliases(id)));
        }
        var occupied = await store.OccupiedRanges(order,Guid.Empty,cut,ct);
        var paths = new List<PoReceiptPath>();
        var inlet = new InboundReceiptStoreV1(db);
        foreach (var root in roots)
        {
            var view = await ReadReceiptHistoryWithinOwnerAsync(reader,root.Id,ct);
            if (view.PoRevisionId!=revision || view.PoId!=order || view.ArrivalId!=root.ArrivalId ||
                !arrivals.Contains(view.ArrivalId) || view.Id!=root.Id) throw Hidden();
            var facts = await store.Facts(root.Id,cut,ct);
            var grant = facts.SingleOrDefault(f=>f.Kind=="GRANT");
            var permit = grant==null ? null : Read<StoredGrant>(grant.Body);
            var request = await inlet.ByPurchase(root.Id,ct);
            InboundOriginalResultV1? result = null;
            Guid? closing = null;
            string? closeDigest = null;
            if (request!=null)
            {
                if (permit==null || request.RequestKey!=permit.Permit || request.EnvironmentId!=environment) throw Hidden();
                result = await inbound.QueryWithinOwnerAsync(reader,request.Id,this,ct);
                var history = await inlet.Committed(request.Id,cut,ct);
                (closing,closeDigest) = InboundReceiptProtocolV1.PurchaseCloseKey(request,history);
            }
            var execution = Source(root.Id,null).ExecutionKey;
            var stock = await db.Database.SqlQuery<PoStockAlias>($"""
                SELECT a.producer AS "Producer",a.execution_key AS "Execution",e.terminal_id AS "Operation",
                    e.result_digest AS "Digest",a.proof_digest AS "Proof"
                FROM cp6_stock_posting_v1.aliases a JOIN cp6_stock_posting_v1.executions e
                  ON (e.tenant_id,e.producer,e.execution_key)=(a.tenant_id,a.origin,a.origin_key)
                WHERE a.tenant_id={tenant} AND a.origin={Producer} AND a.origin_key={execution}
                  AND cp6_pur_gr_v1.committed_tuple(a.xmin) AND cp6_pur_gr_v1.committed_tuple(e.xmin)
                ORDER BY a.producer,a.execution_key
                """).ToArrayAsync(ct);
            var aliases = Aliases(root.Id);
            var state = result?.Status ?? (permit==null ? "REGISTERED" : "HELD");
            var posted = result?.StockResult;
            if (aliases.All(x=>x.Kind!="RECEIPT") || permit!=null && (permit.PoRelease!=release ||
                    aliases.All(x=>x.Kind!="GRANT") || view.Grant!=permit.Reference) ||
                (view.Physical=="RECEIVED")!=(state=="POSTED") || view.StockOperation!=null && view.StockOperation!=posted?.OperationId ||
                (posted==null)!=(stock.Length==0) || stock.Any(s=>s.Operation!=posted?.OperationId ||
                    s.Digest!=RmaFormalStoreV1.Digest(posted!) || s.Proof!=permit?.Reference.Digest) ||
                state=="POSTED" && posted?.Status!="SUCCEEDED" ||
                state=="SEALED_NO_EFFECT" && posted!=null && posted.Status!="SEALED_NO_EFFECT" ||
                request!=null && result?.WorkId==null || view.Commercial=="VOID_SUCCESSOR") state="DISPUTED";
            var parts = view.Parts.Select(p=>new PoPathPart(p.Id,p.ArrivalLine,p.ArrivalRange,p.PoLineId,p.ScheduleId,p.PortionId,
                Quantity(p.Quantity).ToString("F6",CultureInfo.InvariantCulture),view.Scope.Single(s=>s.PartId==p.Id),
                view.Amounts.Single(s=>s.PartId==p.Id))).ToArray();
            foreach (var part in parts)
                if (occupied.Count(r=>r.Receipt==root.Id && r.Arrival==root.ArrivalId && r.Line==part.ArrivalLine &&
                    r.Portion==part.PortionId && r.Schedule==part.ScheduleId && r.From==Quantity(part.ArrivalRange.From) &&
                    r.To==Quantity(part.ArrivalRange.To) && r.PoQuantity==Quantity(part.PoQuantity) && !r.Staged)!=1)
                    throw Error("PO_GR_SCOPE_UNPROVEN",409);
            paths.Add(new(root.Id,view.ArrivalId,view.IntentHash,view.ScopeTag,state,permit?.Permit,request?.Id,
                result?.WorkId,posted?.OperationId,closing,closeDigest,aliases,stock,parts));
        }
        if (occupied.Length!=paths.Sum(p=>p.Parts.Length) || paths.SelectMany(p=>p.Parts).DistinctBy(p=>p.Id).Count()!=occupied.Length)
            throw Error("PO_GR_SCOPE_UNPROVEN",409);
        return ([..incoming],[..paths]);
    }

    internal static Guid ClosureKey(Guid work, Guid receipt) => StableId(new { purpose="PO_RECEIPT_STOP",work,receipt });
    internal static FulfilmentRefV1 Closure(Guid work,Guid receipt,string intent) =>
        Original(ClosureKey(work,receipt),"1",new { work,receipt,intent });

    // 封闭需要已生效的停止凭证。收货的当前可用预算只供新实收使用。
    private async Task RequirePurchaseSeal(CP6Context context,OperationsAccessV1 reader,StockPostingAuthorityV1 admitted,
        ReturnStockResponseV1 result,CancellationToken ct)
    {
        var entry = await ReadGrant(context,reader,admitted.Intent.Id,ct) ?? throw Hidden();
        await RequireAction(reader.ActorId,"add",ct);
        await HoldRoots(entry.Receipt,ct);
        var proof = await po.CommittedClosure(entry.Receipt,ct);
        var cut = await store.Capture(ct);
        var inlet = new InboundReceiptStoreV1(db);
        var row = await inlet.ByPurchase(entry.Receipt.Id,ct) ?? throw Hidden();
        var close = InboundReceiptProtocolV1.PurchaseCloseKey(row,await inlet.Committed(row.Id,cut,ct));
        var saved = await StockPostingSourceLedgerV1.Command(db,result.Locator.CommandKey,ct);
        if (proof==null || close.Key!=result.Locator.CommandKey || proof.Id!=result.Locator.CommandKey.ToString("D") ||
            close.Digest!=RfqCommercialWire.Hash(PurchaseOrderCommercialOwner.Canonical(proof)) ||
            result.Locator.Producer!=Producer || result.Locator.ExecutionKey!=entry.Grant.Manifest.Parent.ExecutionKey ||
            result.CommitKnowledge!="NO_NEW_EFFECT" || result.Result!=null || result.Simulation ||
            saved?.Owner!="WMS-STOCK-01" || saved.Id!=result.OperationId || saved.Digest!=RmaFormalStoreV1.Digest(result) ||
            entry.Grant.StockPlan!=admitted.Intent || entry.Grant.Reference!=admitted.Authority ||
            row.RequestKey!=entry.Grant.Permit || (await store.Facts(entry.Receipt.Id,cut,ct)).Any(f=>f.Kind is "RECEIVED" or "VOID"))
            throw Error("GR_STOCK_CLOSURE_UNPROVEN",409);
    }

    async Task<StockSourceClosureV1?> IStockQuantitySourceV1.HoldClosureAsync(CP6Context context, OperationsAccessV1 reader,
        ReturnStockPlanRefV1 intent,FulfilmentRefV1 decision,CancellationToken ct)
    {
        if (await ReadGrant(context,reader,intent.Id,ct) is not { } entry || entry.Grant.StockPlan!=intent) return null;
        await HoldRoots(entry.Receipt,ct);
        var proof = await po.CommittedClosure(entry.Receipt,ct);
        if (proof==null || proof!=decision) return null;
        return new(StockAuthority(entry.Receipt,entry.Grant,reader),proof,true);
    }

    private async Task<FulfilmentRefV1?> BeforeGrantClosure(CP6Context context, OperationsAccessV1 reader,
        InboundRequestRowV1 request,Guid key,CancellationToken ct)
    {
        if (request.GrOperationId is not { } id || await ReadGrant(context,reader,id,ct) is not { } entry ||
            request.RequestKey!=entry.Grant.Permit) return null;
        await HoldRoots(entry.Receipt,ct);
        var proof = await po.CommittedClosure(entry.Receipt,ct);
        return proof?.Id==key.ToString("D") ? proof : null;
    }
}
