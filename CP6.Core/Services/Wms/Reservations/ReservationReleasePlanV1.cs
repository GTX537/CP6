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
    private async Task<RsvPlan> BuildRelease(RsvRequest r,RsvAction a,RsvPlanInput input,Guid id,
        CancellationToken t,StockReservationPoolV1? beforeOwnWrite=null)
    {
        if(input.ExpectedActionRevision!="1")throw Error("ACTION_REVISION_STALE",412);
        if(input.PolicyRef!=null || input.ManualSelection!=null)throw Invalid("manualSelection");
        var (review,fence,proof)=await Proof(r,a,cmd.Step,true,t);
        if(!proof.Complete)throw Error("USE_OUTCOME_UNKNOWN",409);
        if(review.Position.Revision!=input.ExpectedClaimRevision)throw Error("STOCK_CLAIM_VERSION_CONFLICT",409);
        var pool=beforeOwnWrite??await StockReservationPoolV1.Capture(db,access,r.Source.Dimensions,t);
        var selection=fence.Selection;
        if(Digest(selection)!=Digest(Selected(a)) || fence.ClaimId!=a.ClaimId)throw ReservationStockV1.Inconsistent();
        var spans=selection.Spans??[];
        var rows=new HashSet<Guid>();
        foreach(var span in spans)
        {
            var located=await StockControlRangesV1.Located(db,span,t);
            if(located.Count!=1 || located.Single().Value!=Size(span) ||
                !pool.Members.Any(x=>located.ContainsKey(x.RowId) && x.Roots.Contains(span.RootId)))
                throw Error("STOCK_POOL_VERSION_CONFLICT",409);
            rows.Add(located.Single().Key);
        }
        var facts=review.Facts;
        var decision=Decision(a);
        var reference=new FulfilmentRefV1(Owner,fence.Id.ToString("D"),fence.Revision,Hash(proof.Schema,proof));
        var release=new RsvReleasePlan(selection,review.Selected,rows.Order().ToArray(),proof,reference,decision);
        RsvDependency[] dependencies=[
            new("POOL",pool.Version.PoolId.ToString("D"),pool.Version.Revision,Digest(pool)),
            new("CLAIM_MAP",a.ClaimId.ToString("D"),review.Position.Revision,Digest(review.Position)),
            new("USE_FENCE",reference.Id,reference.Version,Digest(new {fence,reference})),
            new("PARTICIPANTS",facts.Participants.Reference.Id,facts.Participants.Reference.Version,Digest(facts.Participants)),
            new("RELEASE_DECISION",decision.Id,decision.Version,Digest(facts.Permit)),
            new("SOURCE_CONTROL",facts.Control.Id,facts.Control.Version,ReservationUseGateV1.Snapshot(facts))];
        var frozen=new {schema="RSV-FROZEN-PLAN-1",actionId=a.Id,actionRevision="1",a.Kind,a.RequestId,a.ReservationId,
            r.Scope,sourceRequestRef=r.Reference,requestedQuantity=a.Quantity,plannedGrantedQuantity=Zero,
            selectedSpans=spans,oldSpans=Array.Empty<ReturnStockSpanV1>(),selectionPolicyRef=(object?)null,
            routeDecisionRef=(object?)null,input.ExpectedClaimRevision,expectedPools=new[]{pool.Version},dependencies,
            releaseSelection=selection,noFurtherUseRef=reference,a.Reason};
        var business=Hash("RSV-PLAN-1",new {a.Id,a.Kind,r.Reference,r.Scope,decision,selection,a.Reason});
        return new(new(id,"1",Hash("RSV-FROZEN-PLAN-1",frozen)),business,input,pool,Zero,spans,[],null,null,dependencies,null,release);
    }

    private async Task ValidateRelease(RsvRequest r,RsvAction a,RsvPlan plan,bool staged,CancellationToken t)
    {
        var current=await BuildRelease(r,a,plan.Input,plan.PlanRef.Id,t,staged?plan.Pool:null);
        if(current.PlanRef!=plan.PlanRef || current.BusinessDigest!=plan.BusinessDigest ||
            Digest(current.Disposition)!=Digest(plan.Disposition))throw Error("USE_FENCE_CHANGED",409);
    }

    private async Task<JsonElement> Stop()
    {
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-demand-control",ct);
        var (r,effect,position)=await CurrentReservation(cmd.Target);
        var claim=effect.Stock.Subject;
        var expiry=cmd.Step=="expire";
        Fields(Body,expiry?["reason"]:["selection","changeRef","reason"]);
        _=String(Body,"reason");
        var basis=expiry?r.Source.Validity.BasisRef:Reference(Body.GetProperty("changeRef"));
        var existing=await store.Entries.SingleOrDefaultAsync(e=>e.Step==cmd.Step &&
            (expiry?e.RequestId==r.Id:e.Producer==basis.Owner && e.SourceId==basis.Id),ct);
        var selection=expiry?null:ReservationRangesV1.Selection(Body.GetProperty("selection"));
        if(existing!=null)
        {
            var saved=existing.Value<RsvStop>();
            if(existing.RequestId!=r.Id)throw Hidden();
            if(saved.Basis!=basis || !expiry && Digest(selection)!=Digest(ReservationRangesV1.Selection(Element(saved.Decision!.Selection))))
                throw Error("ACTION_CONTENT_CONFLICT",409);
            return await store.Record(cmd,r,existing.Id,null,Element(saved),ct);
        }
        var id=Guid.NewGuid();
        var revision=await store.NextFence(r.Id,ct);
        RsvRange[] ranges;
        RsvUse[] uses;
        RsvPermit? permit=null;
        if(expiry)
        {
            if(r.Source.Validity.Kind!="FINITE" || r.Source.Validity.ValidTo is not {} end || await Now(ct)<end)
                throw Error("RESERVATION_NOT_EXPIRED",409);
            ranges=position.Open.Select(x=>x.Demand).ToArray();
            uses=(await store.Uses(r.Id,ct)).Where(x=>ReservationRangesV1.Hits(x.Demand,ranges)).ToArray();
            access.AtCommit(async t=>{if(await Now(t)<end)throw Error("RESERVATION_NOT_EXPIRED",409);});
        }
        else
        {
            var review=await ReviewSelection(r,cmd.Target,claim,selection!,basis,"cancel",true,ct);
            ranges=review.Selected.Select(m=>m.Demand).ToArray();
            uses=review.Uses;
            permit=review.Facts.Permit;
            access.AtCommit(async t=>{
                if(Fingerprint(await ReviewSelection(r,cmd.Target,claim,selection!,basis,"cancel",true,t))!=Fingerprint(review))
                    throw Error("USE_FENCE_CHANGED",409);
            });
        }
        var stop=new RsvStop(id,cmd.Target,claim,ranges,expiry?"EXPIRY_DISPOSITION":"BLOCK_NEW_USE",
            basis,uses,revision.ToString(CultureInfo.InvariantCulture),permit);
        await store.Append(r,id,cmd.Target,claim,id,cmd.Step,revision,stop,stop.Kind,ct,expiry?null:basis);
        return await store.Record(cmd,r,id,null,Element(stop),ct);
    }

    // 背书按原需求顺序消耗未背书量，分配按真实选段。不可跳过已围栏部分去占另一段。
    private async Task CheckNewUse(RsvAction a,RsvEffect prior,RsvPlan plan,CancellationToken t)
    {
        if(a.Kind is not (Back or Allocate))return;
        var position=await ReservationRangesV1.Position(db,prior,t);
        var ranges=new List<RsvRange>();
        if(a.Kind==Allocate)
            ranges.AddRange(ReservationRangesV1.Select(position,new("BACKED",a.Quantity,plan.Spans,null)).Select(m=>m.Demand));
        else
        {
            var left=Qty(a.Quantity);
            foreach(var m in position.Open.Where(x=>x.Span==null))
            {
                if(left==0)break;
                var size=Math.Min(left,ReservationRangesV1.Length(m.Demand));
                ranges.Add(new(m.Demand.From,Text(Qty(m.Demand.From)+size)));
                left-=size;
            }
            if(left!=0)throw ReservationStockV1.Inconsistent();
        }
        await ReservationUseGateV1.RequireOpen(store,a.RequestId,ranges.ToArray(),t);
    }
}
