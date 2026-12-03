using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Core.Services.Wms.Transfer;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Replenish.ReplenishPlanningValuesV1;
using Store=CP6.Core.Services.Wms.Replenish.ReplenishPlanningStoreV1;

namespace CP6.Core.Services.Wms.Replenish;

public sealed partial class ReplenishPlanningOwnerV1
{
    internal StockResourcePlan? LastStockPlan { get; private set; }
    internal StockLockReceipt? LastStockLockReceipt { get; private set; }

    private static OrderPriceCorrectionException Hidden() => Error("STOCK_ORIGINAL_NOT_FOUND",404);
    private static bool Invisible(OrderPriceCorrectionException error) => error.Status is 403 or 404;
    private static bool StockTerminal(Store.Document doc)
    {
        if(doc.Kind is not ("order" or "order-revision"))return false;
        var order=Store.Decode<RepOrderV1>(doc.Body);
        return order.ExecutionLink!=null && order.Lifecycle is "MOVED" or "CANCELLED_NO_EFFECT" or "RECONCILIATION";
    }
    private Task<bool> RegisteredStockOrder(Guid id,CancellationToken ct)=>db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT FROM cp6_transfer_root_v1.requests WHERE tenant_id={db.CurrentTenantId}
            AND environment_id={scope.EnvironmentId} AND order_owner={Owner} AND replace(lower(order_id),'-','')={id.ToString("N")}) AS "Value"
        """).SingleAsync(ct);

    private Task<bool> StockDomain(CancellationToken ct)=>db.Database.SqlQuery<bool>($"""
        SELECT EXISTS (SELECT 1 FROM cp6_stock_move_v1.openings WHERE tenant_id={db.CurrentTenantId}
            AND environment_id={scope.EnvironmentId}) AS "Value"
        """).SingleAsync(ct);
    private static async Task<T> Opaque<T>(Func<Task<T>> read)
    {
        try { return await read(); }
        catch(OrderPriceCorrectionException error) when(Invisible(error)) { throw Hidden(); }
        catch(ScopeAuthorizationExceptionV1 error) when(error.Message is "SCOPE_MAPPING_DISABLED" or "SCOPE_MAPPING_REQUIRED") { throw Hidden(); }
    }

    internal async Task<StockProfileIntent> StockIntent(Guid orderId,string key,Guid actor,CancellationToken ct,StockProfileTerminals? terminals=null)
    {
        var s=Persistence;
        var doc=await s.CurrentOrder(orderId,ct);
        var order=Store.Decode<RepOrderV1>(doc.Body);
        var reg=await Registration(s,orderId,ct);
        var transfer=await Transfer.Find(reg.DispatchKey,ct)??throw Error("TRANSFER_REQUEST_NOT_FOUND",404);
        if(transfer.Request.OrderRef!=ToStock(reg.OrderRef) || transfer.Request.SelectionRef!=ToStock(reg.SelectionRef) ||
            transfer.Request.OperationId!=reg.OperationId || Id(reg.OrderRef)!=orderId)
            throw StockProfileRegistryV1.Unproven();
        var move=TransferRootMoveV1.MoveInput(transfer.Request);
        var locations=new[]{await Stock.Location(move.SourceLocationRef,ct),await Stock.Location(move.TargetLocationRef,ct)};
        var roots=new List<StockRootCurrentV1>();var claims=new List<StockClaimBindingV1>();
        foreach(var root in move.Spans.Select(span=>span.RootRef).Distinct().OrderBy(StockDirectMoveValuesV1.Key,StringComparer.Ordinal))
            roots.Add(await Stock.Root(root,ct));
        foreach(var span in move.Spans)claims.AddRange(await Stock.Claims(span,ct));
        return new(db.CurrentTenantId,scope.EnvironmentId,actor,orderId,key,order.Input.Scope,move,locations,
            roots.ToArray(),claims.Distinct().OrderBy(c=>StockDirectMoveValuesV1.Key(c.BindingRef),StringComparer.Ordinal).ToArray(),
            Hash(new{doc.Id,doc.CreatorId,doc.DepartmentId,doc.ScopeKey,order,reg,transfer}),doc.Id,Id(reg.Ref),transfer.Device,
            transfer.OccurrenceKey,terminals??StockProfileTerminals.Allocate());
    }

    private async Task<RepOrderV1?> ReadOccupiedResult(Store s,OperationsAccessV1 access,Store.Document doc,
        Store.SavedCommand command,CancellationToken ct)
    {
        await Visible(access,s,doc,ct);
        if(doc.Kind is not ("order" or "order-revision"))return null;
        if(!doc.Body.AsSpan().SequenceEqual(command.Body))throw Hidden();
        var order=Store.Decode<RepOrderV1>(command.Body);
        if(access.ProjectReplenishResult(order).Input.Remarks!=order.Input.Remarks)throw Hidden();
        return order;
    }

    private async Task<RepOrderV1> DiscloseStockCommand(Store s,OperationsAccessV1 access,Store.SavedCommand command,CancellationToken ct)
    {
        var doc=await s.Read(command.ResultId,null,ct);
        var order=await ReadOccupiedResult(s,access,doc,command,ct);
        if(order==null || !StockTerminal(doc))throw Hidden();
        return order;
    }

    public Task<RepOperationV1> StockOperationAsync(Guid orderId,string originalKey,CancellationToken ct=default)
    {
        Key(originalKey);
        return Opaque(()=>Authority.ExecuteAsync(OperationsOwnerV1.Replenish,"query",false,async(access,t)=>
        {
            await Lease(access,t);
            var s=Persistence;await s.Fence(false,t);
            var current=await s.CurrentOrder(orderId,t);
            await Visible(access,s,current,t);
            var saved=await s.Command(access.ActorId,originalKey,t)??throw Hidden();
            var order=await DiscloseStockCommand(s,access,saved,t);
            if(Id(order.Ref)!=orderId)throw Hidden();
            return new RepOperationV1(originalKey,"COMMITTED",order);
        },ct));
    }

    public Task<StockMoveReceiptV1> StockReceiptAsync(Guid orderId,Guid operation,CancellationToken ct=default)=>
        Opaque(()=>Authority.ExecuteAsync(OperationsOwnerV1.Replenish,"query",false,async(access,t)=>
        {
            await Lease(access,t);
            var s=Persistence;await s.Fence(false,t);
            var doc=await s.CurrentOrder(orderId,t);await Visible(access,s,doc,t);
            if(!StockTerminal(doc))throw Hidden();
            var registration=await Registration(s,orderId,t);
            var transfer=await Transfer.Find(registration.DispatchKey,t);
            if(transfer?.Receipt==null || transfer.Receipt.OperationId!=operation)throw Hidden();
            return transfer.Receipt;
        },ct));

    private async Task<RepOrderV1> ExecuteStockCommand(Guid orderId,string action,RepCommandV1 meta,object input,
        Func<OperationsAccessV1,Store,CancellationToken,Task<(Guid,RepOrderV1)>> effect,StockProfileTerminals terminals,CancellationToken ct)
    {
        Key(meta.CommandKey);Key(meta.ExpectedRevision);
        if(meta.Reason?.Length>500)throw Error("REP_REASON_TOO_LONG");
        var bytes=Bytes(input);if(bytes.Length>2*1024*1024)throw Error("REP_BODY_TOO_LARGE",413);
        var digest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        Replayed=false;LastStockPlan=null;LastStockLockReceipt=null;
        var actor=await Authority.CurrentSubjectAsync(ct);
        if(await Persistence.Command(actor,meta.CommandKey,ct)!=null)
            return await Replay();
        var result=await Authority.ExecuteStockProfileAsync(action,scope.EnvironmentId,
            (subject,t)=>StockIntent(orderId,meta.CommandKey,subject,t,terminals),async(access,t)=>
        {
            var s=Persistence;
            var prior=await s.Command(access.ActorId,meta.CommandKey,t);
            // 并发提交先于本次获取时，回滚并由原键的 query 路径复核后披露。
            if(prior!=null)throw StockProfileRegistryV1.Changed();
            var (snapshot,order)=await effect(access,s,t);
            await s.SaveCommand(access.ActorId,meta.CommandKey,action,digest,snapshot,order,t);
            var saved=await s.Command(access.ActorId,meta.CommandKey,t)??throw StockProfileRegistryV1.Unproven();
            return await DiscloseStockCommand(s,access,saved,t);
        },ct);
        LastStockPlan=result.Plan;LastStockLockReceipt=result.Receipt;
        var current=await StockOperationAsync(orderId,meta.CommandKey,ct);
        return (RepOrderV1)current.Result!;

        Task<RepOrderV1> Replay()=>Opaque(()=>Authority.ExecuteAsync(OperationsOwnerV1.Replenish,"query",false,async(access,t)=>
        {
            await Lease(access,t);
            var s=Persistence;await s.Fence(false,t);
            await Visible(access,s,await s.CurrentOrder(orderId,t),t);
            var saved=await s.Command(access.ActorId,meta.CommandKey,t)??throw Hidden();
            var original=await s.Read(saved.ResultId,null,t);
            // 先按已占键的原件类型复核读权。dispatch 等非终态原件也可以占用命令键。
            var order=await ReadOccupiedResult(s,access,original,saved,t);
            if(saved.Action!=action || saved.InputDigest!=digest)throw Error("REP_COMMAND_CONFLICT",409);
            if(order==null || !StockTerminal(original) || Id(order.Ref)!=orderId)throw Hidden();
            Replayed=true;return order;
        },ct));
    }
}
