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

    private static JsonElement UseView(RsvUse use,RsvUseFact? fact,bool protection=false)
    {
        var input=use.Input;
        var known=fact!=null;
        return Element(new {use.UseId,use.Reference,useRevision=protection?(known?"3":"2"):known?"2":"1",input.ClaimId,input.ReservationId,
            input.UseRequestKey,input.Producer,input.Action,input.ExecutionIdentity,input.Legs,
            state=fact?.State??(protection?"EXECUTION_UNKNOWN":"REGISTERED_NOT_EXECUTED"),sourceOutcomeRef=fact?.SourceReceipt,
            stockReceipt=fact?.StockReceipt,coverage=protection && !known
                ?(object)new {state="UNKNOWN",reasons=new[]{"USE_OUTCOME_UNKNOWN"}}:Complete});
    }

    private static RsvRange[] UseRanges(RsvRequest r,RsvPosition position,RsvUseInput input)
    {
        if(input.ExpectedClaimRevision!=position.Revision)throw Error("STOCK_CLAIM_VERSION_CONFLICT",409);
        var selected=new List<RsvMap>();
        foreach(var leg in input.Legs)
        {
            if(leg.BindingId==Guid.Empty || leg.AllocationId==Guid.Empty || !Named(leg.Quantity) || !Ref(leg.DemandSourceLineage) ||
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
        return selected.Select(x=>x.Demand).ToArray();
    }

    // 按签发顺序核对每笔的读权、版本、绑定、来源和数量，供首次建槽使用。
    private async Task<(RsvRequest Request,RsvRange[] Demand)[]> CheckStageMembers(RsvUseStage stage)
    {
        var members=new List<(RsvRequest Request,RsvRange[] Demand)>();
        foreach(var claim in stage.Claims)
        {
            var (r,effect,position)=await CurrentReservation(claim.ReservationId);
            var first=members.Count==0?r:members[0].Request;
            if(effect.Stock.Subject!=claim.ClaimId || r.Scope!=first.Scope || r.Environment!=first.Environment ||
                r.Mode!=first.Mode)throw Hidden();
            members.Add((r,UseRanges(r,position,claim)));
        }
        return members.ToArray();
    }

    private async Task<(RsvRequest Request,RsvRange[] Demand)[]> CheckStage(RsvUseStage stage)
    {
        var members=await CheckStageMembers(stage);
        await ReservationUseGateV1.RequireOccupancy(db,stage,ct);
        return members;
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
        var protection=await store.Protection(use.UseId,ct)!=null;
        if(original!=null || protection)return UseView(use,original,protection);
        if(await store.Group(use.Input.Producer,use.Input.ExecutionIdentity.Id,ct)!=null)return UseView(use,null);
        try
        {
            var f=await ReservationUseGateV1.Inspect(db,access,authority,r,use.Input.ReservationId,
                use.Input.ClaimId,"useRead",null,[use.Input],false,ct);
            var fact=ReservationUseGateV1.Fact(f,use.Input);
            if(fact!=null && await Terminal(use,fact,ct))return UseView(use,fact);
        }
        catch(CP6.Core.Services.Erp.OrderPriceCorrectionException ex) when(use.Roster!=null &&
            ex.Message is "SOURCE_CURRENT_UNKNOWN" or "ROSTER_WRITERS_UNPROVEN" or "ROSTER_LEGACY_PICKING_OPEN" or "ROSTER_INCOMPLETE")
        {
            // 读门已通过。名册失效时仍可见原登记，不能推断已执行或已关闭。
        }
        return Element(new {use.UseId,use.Reference,useRevision="1",use.Input.ClaimId,use.Input.ReservationId,
            use.Input.Producer,use.Input.UseRequestKey,use.Input.ExecutionIdentity,use.Input.Legs,state="EXECUTION_UNKNOWN",
            sourceOutcomeRef=(object?)null,stockReceipt=(object?)null,coverage=new {state="UNKNOWN",reasons=new[]{"USE_OUTCOME_UNKNOWN"}}});
    }

    private async Task<JsonElement> CloseUse()
    {
        var (r,use)=await LoadUse();
        var body=Parse<RsvOutcomeInput>(Body);
        var protection=await store.Protection(use.UseId,ct);
        if(body.ExpectedUseRevision!=(protection==null?"1":"2") || !Ref(body.SourceReceipt) || body.SourceReceipt.Owner!=use.Input.Producer)
            throw Invalid("sourceReceipt");
        var original=await store.Action(use.UseId,"outcome",ct);
        var id=original?.Id??Guid.NewGuid();
        FulfilmentRefV1? roster=null;
        async Task<RsvUseFact> Resolve(CancellationToken t)
        {
            var current=await ReservationUseGateV1.Inspect(db,access,authority,r,use.Input.ReservationId,
                use.Input.ClaimId,"outcome",null,[use.Input],true,t);
            roster??=current.Participants.Reference;
            if(roster!=current.Participants.Reference)throw Error("USE_FENCE_CHANGED",409);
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
            await store.Append(r,id,use.Input.ReservationId,use.Input.ClaimId,use.UseId,"outcome",protection==null?2:3,value,"USE_OUTCOME",ct);
            access.AtCommit(async t=>{if(Digest(await Resolve(t))!=Digest(value))throw Error("USE_FENCE_CHANGED",409);});
        }
        return await store.Record(cmd,r,id,null,UseView(use,value,protection!=null),ct);
    }

    private sealed record Execution(string Owner,Guid Id,string Kind,string? Status,string? GroupDigest);

    // 普通查回只认已提交事实。调拨同提交参加者只认本事务新写的成功结果，不接受缺席推断。
    private async Task<bool> Terminal(RsvUse use,RsvUseFact fact,CancellationToken t,bool enlisted=false)
    {
        var input=use.Input;
        if(!fact.AllAliasesClosed || !Ref(fact.SourceReceipt) || fact.SourceReceipt!.Owner!=input.Producer ||
            !fact.ServiceAuthorized || Digest(fact.Request)!=Digest(input))return false;
        var original=await db.Database.SqlQuery<Execution>($"""
            SELECT e.terminal_owner AS "Owner",e.terminal_id AS "Id",e.write_kind AS "Kind",
                convert_from(p.body,'UTF8')::jsonb->>'status' AS "Status",
                convert_from(p.original_intent,'UTF8')::jsonb->>'reservationGroupDigest' AS "GroupDigest"
            FROM cp6_stock_posting_v1.executions e
            LEFT JOIN cp6_stock_posting_v1.results p ON (p.tenant_id,p.owner,p.terminal_id)=(e.tenant_id,e.terminal_owner,e.terminal_id)
            WHERE e.tenant_id={db.CurrentTenantId} AND e.producer={input.Producer} AND e.execution_key={input.ExecutionIdentity.Id}
              AND (e.writer_xid IS NOT DISTINCT FROM pg_current_xact_id_if_assigned())={enlisted}
            """).SingleOrDefaultAsync(t);
        if(enlisted && (original==null || fact.State!="EXECUTED"))return false;
        if(await store.Group(input.Producer,input.ExecutionIdentity.Id,t) is {} header)
        {
            var group=header.Value<RsvUseGroup>();
            var protection=await store.Protection(use.UseId,t);
            if(!group.Stage.Claims.Any(x=>Digest(x)==Digest(input)))return false;
            if(protection==null && original==null)
                return fact.State=="CLOSED_NO_EXECUTION" && fact.StockReceipt==null;
            if(original is not {Owner:"WMS-STOCK-01",Kind:"POSTING"} || original.GroupDigest!=group.Digest ||
                fact.State=="EXECUTED" && protection==null ||
                protection!=null && protection.Value<RsvUseProtection>()!=
                    new RsvUseProtection(use.Reference,"1",group.Digest,"EXECUTION_UNKNOWN"))return false;
        }
        if(fact.State=="CLOSED_NO_EXECUTION")
            return fact.StockReceipt==null && (original==null || original.Status is "SEALED_NO_EFFECT" or "REJECTED");
        if(fact.State!="EXECUTED" || original==null || original.Status is "REJECTED" or "SEALED_NO_EFFECT" ||
            fact.StockReceipt!=new ReturnStockReceiptRefV1(original.Owner,original.Id.ToString("D"),"1"))return false;
        return input.Action=="PICK"?original.Kind=="CLAIM_PICK":original.Kind=="POSTING" && original.Status=="SUCCEEDED";
    }
}
