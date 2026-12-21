using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

internal sealed partial class ReservationSessionV1
{
    private async Task<(RsvRequest Request,RsvEffect Effect,RsvPosition Position)> CurrentReservation(Guid id)
    {
        var entry=await ByReservation(id);
        var r=await store.Request(entry.RequestId,ct);
        await Disclose(r);
        var current=await store.Latest(r.Id,ct)??throw Hidden();
        await RequireStockOriginal(r,current);
        await CheckMembers(await StockReservationPoolV1.Capture(db,access,r.Source.Dimensions,ct));
        return (r,current,await ReservationRangesV1.Position(db,current,ct));
    }

    private static JsonElement UseView(RsvUse use,RsvUseFact? fact)
    {
        var input=use.Input;
        var known=fact!=null;
        return Element(new {use.UseId,use.Reference,useRevision=known?"2":"1",input.ClaimId,input.ReservationId,
            input.UseRequestKey,input.Producer,input.Action,input.ExecutionIdentity,input.Legs,
            state=fact?.State??"REGISTERED_NOT_EXECUTED",sourceOutcomeRef=fact?.SourceReceipt,
            stockReceipt=fact?.StockReceipt,coverage=Complete});
    }

    private async Task<JsonElement> RegisterUse()
    {
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-use-register",ct);
        var input=Parse<RsvUseInput>(Body);
        if(!Named(input.UseRequestKey) || !Named(input.Producer,64) || !Ref(input.ExecutionIdentity) ||
            !Ref(input.SourceDecisionRef) || input.ExecutionIdentity.Owner!=input.Producer ||
            input.SourceDecisionRef.Owner!=input.Producer || !Version(input.ExpectedClaimRevision) ||
            input.Action is not ("SHIP" or "CONSUME" or "PICK" or "MOVE") ||
            input.Legs is not {Length:>0 and <=500} || input.Legs.Any(x=>x==null))throw Invalid();
        var (r,effect,position)=await CurrentReservation(input.ReservationId);
        if(input.ClaimId!=effect.Stock.Subject)throw Hidden();
        var existing=await store.Entries.SingleOrDefaultAsync(x=>x.Step=="use" && x.Producer==input.Producer &&
            x.SourceId==input.ExecutionIdentity.Id,ct);
        if(existing!=null)
        {
            if(existing.RequestId!=r.Id)throw Hidden();
            var use=existing.Value<RsvUse>();
            if(Digest(use.Input)!=Digest(input))throw Error("USE_IDENTITY_CONFLICT",409);
            var outcome=await store.Action(use.UseId,"outcome",ct);
            return await store.Record(cmd,r,use.UseId,null,UseView(use,outcome?.Value<RsvUseFact>()),ct);
        }
        if((await store.Entries.Where(x=>x.Step=="use" && x.Producer==input.Producer).ToArrayAsync(ct))
            .Any(x=>x.Value<RsvUse>().Input.UseRequestKey==input.UseRequestKey))throw Error("USE_IDENTITY_CONFLICT",409);
        if(input.ExpectedClaimRevision!=position.Revision)throw Error("STOCK_CLAIM_VERSION_CONFLICT",409);
        var selected=new List<RsvMap>();
        foreach(var leg in input.Legs)
        {
            if(leg.BindingId==Guid.Empty || leg.AllocationId==Guid.Empty || !Ref(leg.DemandSourceLineage) ||
                leg.DemandSourceLineage!=r.Source.DemandRef)throw Invalid("legs");
            ReservationRangesV1.ValidateSpans(leg.Spans,Qty(leg.Quantity,true));
            var pieces=ReservationRangesV1.Select(position,new("BACKED",leg.Quantity,leg.Spans,null));
            if(pieces.Any(x=>x.Binding!=leg.BindingId || x.Allocation!=leg.AllocationId) ||
                input.Action=="PICK" && (leg.AllocationId==null || pieces.Any(x=>position.Picked.Contains(x))))
                throw Error("USE_BINDING_MISMATCH",409);
            selected.AddRange(pieces);
        }
        var spans=input.Legs.SelectMany(x=>x.Spans).ToArray();
        ReservationRangesV1.ValidateSpans(spans,input.Legs.Sum(x=>Qty(x.Quantity,true)));
        var ranges=selected.Select(x=>x.Demand).ToArray();
        await ReservationUseGateV1.Admit(db,access,authority,r,input,ranges,ct);
        var id=Guid.NewGuid();
        var item=new RsvUse(id,new(Owner,id.ToString("D"),"1",Hash("RSV-USE-1",new {r.Reference,input,ranges})),input,ranges);
        await store.Append(r,id,input.ReservationId,input.ClaimId,id,"use",1,item,"USE_REGISTERED",ct,input.ExecutionIdentity);
        return await store.Record(cmd,r,id,null,UseView(item,null),ct);
    }

    private async Task<(RsvRequest Request,RsvUse Use)> LoadUse()
    {
        await access.ActionAsync(OperationsOwnerV1.Stock,cmd.Step=="outcome"?"rsv-use-close":"rsv-use-register",ct);
        var entry=await store.Get(cmd.Target,"use",ct);
        var r=await store.Request(entry.RequestId,ct);
        await Disclose(r);
        await CheckMembers(await StockReservationPoolV1.Capture(db,access,r.Source.Dimensions,ct));
        return (r,entry.Value<RsvUse>());
    }

    private async Task<JsonElement> ReadUse()
    {
        var (r,use)=await LoadUse();
        var original=(await store.Action(use.UseId,"outcome",ct))?.Value<RsvUseFact>();
        if(original!=null)return UseView(use,original);
        var f=await ReservationUseGateV1.Inspect(db,access,authority,r,use.Input.ReservationId,
            use.Input.ClaimId,"useRead",null,[use.Input],false,ct);
        var fact=ReservationUseGateV1.Fact(f,use.Input);
        if(fact!=null && await Terminal(use,fact,ct))return UseView(use,fact);
        return Element(new {use.UseId,use.Reference,useRevision="1",use.Input.ClaimId,use.Input.ReservationId,
            use.Input.Producer,use.Input.UseRequestKey,use.Input.ExecutionIdentity,use.Input.Legs,state="EXECUTION_UNKNOWN",
            sourceOutcomeRef=(object?)null,stockReceipt=(object?)null,coverage=new {state="UNKNOWN",reasons=new[]{"USE_OUTCOME_UNKNOWN"}}});
    }

    private async Task<JsonElement> CloseUse()
    {
        var (r,use)=await LoadUse();
        var body=Parse<RsvOutcomeInput>(Body);
        if(body.ExpectedUseRevision!="1" || !Ref(body.SourceReceipt) || body.SourceReceipt.Owner!=use.Input.Producer)
            throw Invalid("sourceReceipt");
        var original=await store.Action(use.UseId,"outcome",ct);
        var id=original?.Id??Guid.NewGuid();
        async Task<RsvUseFact> Resolve(CancellationToken t)
        {
            var current=await ReservationUseGateV1.Inspect(db,access,authority,r,use.Input.ReservationId,
                use.Input.ClaimId,"outcome",null,[use.Input],true,t);
            var fact=ReservationUseGateV1.Fact(current,use.Input);
            if(fact==null || current.Facts.Length!=1 || fact.SourceReceipt!=body.SourceReceipt ||
                fact.StockReceipt!=body.StockReceipt || fact.State!=body.Outcome || !await Terminal(use,fact,t))
                throw Error("USE_OUTCOME_UNKNOWN",409);
            return fact;
        }
        var value=original?.Value<RsvUseFact>()??await Resolve(ct);
        if(value.SourceReceipt!=body.SourceReceipt || value.StockReceipt!=body.StockReceipt || value.State!=body.Outcome)
            throw Error("USE_IDENTITY_CONFLICT",409);
        if(original==null)
        {
            await store.Append(r,id,use.Input.ReservationId,use.Input.ClaimId,use.UseId,"outcome",2,value,"USE_OUTCOME",ct);
            access.AtCommit(async t=>{if(Digest(await Resolve(t))!=Digest(value))throw Error("USE_FENCE_CHANGED",409);});
        }
        return await store.Record(cmd,r,id,null,UseView(use,value),ct);
    }

    private sealed record Execution(string Owner,Guid Id,string Kind,string? Status);

    // 仅查询原执行键的已提交事实。查无库存结果绝不能单独推出“不再执行”。
    private async Task<bool> Terminal(RsvUse use,RsvUseFact fact,CancellationToken t)
    {
        var input=use.Input;
        if(!fact.AllAliasesClosed || !Ref(fact.SourceReceipt) || fact.SourceReceipt!.Owner!=input.Producer ||
            !fact.ServiceAuthorized || Digest(fact.Request)!=Digest(input))return false;
        var original=await db.Database.SqlQuery<Execution>($"""
            SELECT e.terminal_owner AS "Owner",e.terminal_id AS "Id",e.write_kind AS "Kind",
                convert_from(p.body,'UTF8')::jsonb->>'status' AS "Status"
            FROM cp6_stock_posting_v1.executions e
            LEFT JOIN cp6_stock_posting_v1.results p ON (p.tenant_id,p.owner,p.terminal_id)=(e.tenant_id,e.terminal_owner,e.terminal_id)
            WHERE e.tenant_id={db.CurrentTenantId} AND e.producer={input.Producer} AND e.execution_key={input.ExecutionIdentity.Id}
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(t);
        if(fact.State=="CLOSED_NO_EXECUTION")
            return fact.StockReceipt==null && (original==null || original.Status is "SEALED_NO_EFFECT" or "REJECTED");
        if(fact.State!="EXECUTED" || original==null || original.Status is "REJECTED" or "SEALED_NO_EFFECT" ||
            fact.StockReceipt!=new ReturnStockReceiptRefV1(original.Owner,original.Id.ToString("D"),"1"))return false;
        return input.Action=="PICK"?original.Kind=="CLAIM_PICK":original.Kind=="POSTING" && original.Status=="SUCCEEDED";
    }
}
