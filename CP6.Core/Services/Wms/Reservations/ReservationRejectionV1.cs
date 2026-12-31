using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

internal sealed partial class ReservationSessionV1
{
    // 只在已验证 Stock 原件之后更正旧包装的定位。绝不改写历史命令、结果或已发消息。
    private static JsonElement WithStockCommand(JsonElement result,StockControlReceiptV1 receipt)
    {
        var nested=result.GetProperty("stockResult");
        if(result.GetProperty("stockOperationId").GetGuid()!=receipt.Operation ||
           nested.GetProperty("operationId").GetGuid()!=receipt.Operation || receipt.Command==Guid.Empty)
            throw ReservationStockV1.Inconsistent();
        if(nested.GetProperty("locator").GetProperty("commandKey").GetGuid()==receipt.Command)return result;
        var projection=JsonNode.Parse(result.GetRawText())!;
        projection["stockResult"]!["locator"]!["commandKey"]=receipt.Command;
        return Element(projection);
    }

    private async Task<RsvRejection> ReadRejection(ReservationStoreV1.Entry entry)
    {
        var refusal=entry.Value<RsvRejection>();
        var prepared=await store.Action(refusal.ActionId,"prepare",ct)??throw Hidden();
        var p=prepared.Value<RsvPreparation>();
        if(entry.Step!="reject" || entry.Kind!=Create || entry.RequestId!=prepared.RequestId ||
           entry.ActionId!=refusal.ActionId || refusal.Intent!=p.Intent || refusal.Identity!=p.Identity ||
           refusal.Expected!=p.Plan.Pool.Version || refusal.Observed.PoolId!=refusal.Expected.PoolId)
            throw Hidden();
        await CheckMembers(p.Plan.Pool);
        return refusal;
    }

    // 按冻结输入重算。依据齐全而候选、原因、数量或批准与冻结时不同，再交也不会成功，答 true。
    // 没权限、来源未核实和技术错误原样上抛。冻结时用过的检验依据暂时读不到，交回原准入路径。两者都可重试。
    private async Task<bool> Superseded(RsvRequest r,RsvAction a,RsvPreparation p,CancellationToken token)
    {
        quality.Recheck(p.Plan);
        try
        {
            var e=await Evidence(r.Reference,cmd.Step,true,token,r,p.Approval?.ApprovalRef);
            var now=await Now(token);
            var actual=await ReservationPlannerV1.Build(db,access,authority,r,a,p.Plan.Input,p.Plan.PlanRef.Id,e,now,token,
                quality:quality,bind:false);
            if(SamePlan(p.Plan,actual))
            {
                RequireApproval(r,a,p.Plan,p.Approval,e,access.ActorId,now);
                return false;
            }
        }
        catch(OrderPriceCorrectionException error) when(IsSettled(error)){}
        return !quality.Incomplete;
    }

    private async Task<JsonElement?> RejectSupersededPool(RsvRequest r,RsvAction a,RsvPreparation p,
        StockPostingSourceCutV1 cut,ReservationStockV1 source)
    {
        // 已持有原请求、Claim 及库存来源锁。质量、限制、路由和批准可独立变化，不一定推进库存版本。
        // 临时拒绝、未观察或网络失败都不能单凭一个 409 转为此终态。
        var expected=p.Plan.Pool.Version;
        var observed=(await StockReservationPoolV1.Capture(db,access,r.Source.Dimensions,ct)).Version;
        if(expected==observed)
        {
            if(!await Superseded(r,a,p,ct))return null;
            // 终检再算一次。变化已经消失就是短暂并发，整笔回滚，原号可以再交。
            access.AtCommit(async t=>{if(!await Superseded(r,a,p,t))throw Error("POOL_STALE",409);});
        }
        else if(expected.PoolId!=observed.PoolId ||
            long.Parse(observed.Revision,CultureInfo.InvariantCulture)<=long.Parse(expected.Revision,CultureInfo.InvariantCulture))
            throw Error("INTEGRITY_RECONCILIATION_REQUIRED",409);
        await access.ActionAsync(OperationsOwnerV1.Stock,"edit",ct);
        // 拒绝不占库存，不要求人工批准仍有效。否则批准到期的旧方案既不能交，也没有后继。
        await Authorize(r,"rsv-commit",p.Approval?.ApprovalRef);
        async Task RequireNoStock(CancellationToken token)
        {
            if(await StockPostingSourceLedgerV1.Command(db,p.Command,token)!=null ||
               await StockPostingSourceLedgerV1.Observe(db,cut,async (o,t)=>
                   await StockQuantityControlV1.Read(db,access,source,o,t)!=null,token)!=null ||
               await StockQuantityControlV1.HasStagedAction(db,a.ClaimId,token) ||
               await StockQuantityControlV1.CurrentRevision(db,a.ClaimId,token)!=0)
                throw Error("INTEGRITY_RECONCILIATION_REQUIRED",409);
        }
        await RequireNoStock(ct);
        access.AtCommit(RequireNoStock);
        var id=Guid.NewGuid();
        var result=Element(new {actionId=a.Id,requestId=r.Id,reservationId=(Guid?)null,p.Identity,
            status="REJECTED_FINAL",resultCode="POOL_STALE",commitKnowledge="NO_NEW_EFFECT",
            stockOperationId=(Guid?)null,stockResult=(object?)null,
            rsvReceipt=new ReturnStockReceiptRefV1(Owner,id.ToString("D"),"1"),requestOutcome=(object?)null,
            actionRevision="4",replayed=false,current=(object?)null,allowedRecoveryActions=new[]{"CREATE_SUCCESSOR"},simulation=false});
        await store.Add(r,id,"reject",new RsvRejection(a.Id,p.Intent,p.Identity,expected,observed,result),ct,a);
        return await store.Record(cmd,r,id,null,result,ct);
    }
}
