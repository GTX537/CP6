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
    private sealed record Review(RsvInspection Facts,RsvPosition Position,RsvMap[] Selected,RsvUse[] Uses);
    private static RsvSelection Selected(RsvAction a)=>ReservationRangesV1.Selection(a.Input.GetProperty("selection"));
    private static FulfilmentRefV1 Decision(RsvAction a)=>Reference(a.Input.GetProperty("releaseDecisionRef"));

    private async Task<Review> ReviewSelection(RsvRequest r,Guid reservation,Guid claim,RsvSelection selection,
        FulfilmentRefV1 decision,string operation,bool write,CancellationToken t)
    {
        var current=await store.Latest(r.Id,t)??throw Hidden();
        if(current.ReservationId!=reservation || current.Stock.Subject!=claim)throw Hidden();
        var position=await ReservationRangesV1.Position(db,current,t);
        var chosen=ReservationRangesV1.Select(position,selection);
        var demand=chosen.Select(m=>m.Demand).ToArray();
        var uses=(await store.Uses(r.Id,t)).Where(x=>ReservationRangesV1.Hits(x.Demand,demand)).ToArray();
        var f=await ReservationUseGateV1.Inspect(db,access,authority,r,reservation,claim,operation,decision,
            uses.Select(x=>x.Input).ToArray(),write,t);
        var p=f.Permit;
        if(p==null || !Ref(p.Reference) || p.Reference!=decision || p.Reference.Owner!=r.Source.DemandRef.Owner ||
            new[]{r.Source.SourceGrantRef,r.Source.DemandRef,r.Source.ReleaseRef}.Any(x=>x?.Owner==decision.Owner && x.Id==decision.Id) ||
            p.Operation!=(operation=="cancel"?"CANCEL_UNFULFILLED":Release) || p.RequestId!=r.Id ||
            p.ReservationId!=reservation || p.ClaimId!=claim || p.DemandRef!=r.Source.DemandRef ||
            p.Scope!=r.Scope || p.Purpose!=r.Source.Dimensions.OriginPurposeRef || !p.Current ||
            !Valid(p.Validity,await Now(t)) || p.Selection==null ||
            Digest(ReservationRangesV1.Selection(Element(p.Selection)))!=Digest(selection) ||
            !SameRanges(p.Demand,demand))throw Error("RELEASE_DECISION_INVALID",409);
        return new(f,position,chosen,uses);
    }

    // 来源可以把相邻段合写成一个区间。拒绝重叠、缺口和等量换段。
    private static bool SameRanges(RsvRange[]? source,RsvRange[] actual)
    {
        if(source is not {Length:>0} || source.Any(x=>x==null || !Named(x.From) || !Named(x.To)))return false;
        static List<RsvRange> Merge(RsvRange[] ranges)
        {
            var result=new List<RsvRange>();
            foreach(var x in ranges.OrderBy(x=>Qty(x.From)))
            {
                var from=Text(Qty(x.From));
                var to=Text(Qty(x.To));
                if(Qty(from)>=Qty(to) || result.Count>0 && Qty(result[^1].To)>Qty(from))return [];
                if(result.Count>0 && result[^1].To==from)result[^1]=result[^1] with {To=to};
                else result.Add(new(from,to));
            }
            return result;
        }
        var expected=Merge(source);
        return expected.Count!=0 && expected.SequenceEqual(Merge(actual));
    }

    private async Task<Review> ReviewAction(RsvRequest r,RsvAction a,string op,bool write,CancellationToken t)=>
        await ReviewSelection(r,a.ReservationId!.Value,a.ClaimId,Selected(a),Decision(a),op,write,t);

    private static string Fingerprint(Review review)=>Digest(new {
        facts=ReservationUseGateV1.Snapshot(review.Facts),review.Position.Revision,review.Selected,review.Uses});

    private async Task<JsonElement> DraftRelease(Guid client)
    {
        Fields(Body,"kind","reservationId","clientActionKey","selection","releaseDecisionRef","reason");
        var reservation=Id(Body,"reservationId");
        var selection=ReservationRangesV1.Selection(Body.GetProperty("selection"));
        var decision=Reference(Body.GetProperty("releaseDecisionRef"));
        var reason=String(Body,"reason");
        var (r,effect,_)=await CurrentReservation(reservation);
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-release-plan",ct);
        var existing=await store.Entries.SingleOrDefaultAsync(x=>x.Step=="draft" && x.Kind==Release &&
            x.Producer==decision.Owner && x.SourceId==decision.Id,ct);
        if(existing!=null)
        {
            if(existing.RequestId!=r.Id)throw Hidden();
            var original=existing.Value<RsvAction>();
            if(Decision(original)!=decision || Digest(Selected(original))!=Digest(selection) || original.Reason!=reason)
                throw Error("ACTION_CONTENT_CONFLICT",409);
            return await store.Record(cmd,r,original.Id,client,await ReleaseActionView(r,original),ct);
        }
        var action=new RsvAction(Guid.NewGuid(),r.Id,reservation,effect.Stock.Subject,Release,selection.Quantity,reason,access.ActorId,Body);
        var check=await ReviewAction(r,action,"draft",true,ct);
        await store.Add(r,action.Id,"draft",action,ct,action,identity:decision);
        access.AtCommit(async t=>{
            if(Fingerprint(await ReviewAction(r,action,"draft",true,t))!=Fingerprint(check))throw Error("USE_FENCE_CHANGED",409);
        });
        return await store.Record(cmd,r,action.Id,client,ReleaseView(r,action,null,null),ct);
    }

    private async Task<JsonElement> ReleaseContext()
    {
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-release-plan",ct);
        var (r,effect,_)=await CurrentReservation(cmd.Target);
        Fields(Body,"selection","releaseDecisionRef");
        var selection=ReservationRangesV1.Selection(Body.GetProperty("selection"));
        var decision=Reference(Body.GetProperty("releaseDecisionRef"));
        var review=await ReviewSelection(r,cmd.Target,effect.Stock.Subject,selection,decision,"releaseContext",false,ct);
        return Element(new {reservationId=cmd.Target,claimId=effect.Stock.Subject,claimRevision=review.Position.Revision,
            selection,releaseDecisionRef=decision,review.Selected,review.Uses,review.Facts.Participants,
            complete=ReservationUseGateV1.Complete(review.Facts.Participants)});
    }

    private async Task<JsonElement> Drain()
    {
        var (r,a)=await LoadAction(cmd.Target);
        if(a.Kind!=Release)throw Hidden();
        Fields(Body,"expectedActionRevision","reason");
        if(String(Body,"expectedActionRevision")!="1" || await store.Action(a.Id,"prepare",ct)!=null)
            throw Error("ACTION_REVISION_STALE",412);
        _=String(Body,"reason");
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-release-commit",ct);
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-use-close",ct);
        await CheckMembers(await StockReservationPoolV1.Capture(db,access,r.Source.Dimensions,ct));
        var review=await ReviewAction(r,a,"drain",true,ct);
        var f=review.Facts;
        var revision=await store.NextFence(r.Id,ct);
        var fence=new RsvFence(Guid.NewGuid(),a.Id,a.ClaimId,Selected(a),review.Selected.Select(m=>m.Demand).ToArray(),
            revision.ToString(CultureInfo.InvariantCulture),f.Control,f.Participants,f.Source.WriterFence,review.Uses,f.Facts,f.Permit!);
        await store.Append(r,fence.Id,a.ReservationId!.Value,a.ClaimId,a.Id,"drain",revision,fence,"USE_FENCE_INSTALLED",ct);
        var proof=await Assemble(r,a,review,fence,ct);
        access.AtCommit(async t=>{
            if(Fingerprint(await ReviewAction(r,a,"drain",true,t))!=Fingerprint(review))
                throw Error("USE_FENCE_CHANGED",409);
        });
        return await store.Record(cmd,r,fence.Id,null,Element(new {actionId=a.Id,claimId=a.ClaimId,fence.Id,
            gateRevision=fence.Revision,fence.Uses,proof.PendingUseKeys,coverage=Coverage(proof)}),ct);
    }

    private static object Coverage(RsvProof p)=>p.Complete?Complete:new {state="UNKNOWN",reasons=new[]{"USE_OUTCOME_UNKNOWN"}};

    private static bool SameExecution(RsvUseFact saved,RsvUseFact current)
    {
        // RU02 的执行身份、全部腿和两个回执不变。仅允许为已执行的作业补上原先缺少的处置引用。
        if(saved.State=="EXECUTED" && saved.Disposition==null)
            current=current with {Disposition=null};
        return Digest(saved)==Digest(current);
    }

    private static bool DispositionCovers(RsvInspection inspection,RsvUseFact fact,DateTimeOffset now)
    {
        var reference=fact.Disposition;
        if(fact.Request.Action is not ("PICK" or "MOVE") || !Ref(reference) ||
            reference!.Owner!=fact.Request.Producer || reference.Id==fact.SourceReceipt!.Id ||
            reference.Id==fact.Request.ExecutionIdentity.Id)return false;
        var matches=inspection.Dispositions?.Where(x=>x?.Reference?.Owner==reference.Owner &&
            x.Reference.Id==reference.Id).ToArray();
        return matches is [{Current:true} basis] && basis.Reference==reference &&
            basis.Scope==inspection.Source.Scope && basis.SourceReceipt==fact.SourceReceipt &&
            basis.StockReceipt==fact.StockReceipt && basis.Execution!=null && Digest(basis.Execution)==Digest(fact.Request) &&
            Valid(basis.Validity,now) && basis.Validity.BasisRef==reference;
    }

    // 另一笔仍可能发出或未完成处置时，不能单凭本 Claim 的原件解除同组保护。
    private async Task<bool> GroupSettled(RsvUseGroup group,CancellationToken t)
    {
        var claims=group.Stage.Claims;
        var rows=await store.Decisions(claims[0].Producer,claims[0].ExecutionIdentity.Id,t);
        if(rows.Length!=claims.Length)return false;
        foreach(var input in claims)
        {
            var row=rows.SingleOrDefault(x=>x.ClaimId==input.ClaimId);
            if(row==null || Digest(row.Value<RsvUseSlot>().Input)!=Digest(input))return false;
            if(row.Step=="absent")continue;
            var use=row.Value<RsvUse>();
            var saved=(await store.Action(use.UseId,"outcome",t))?.Value<RsvUseFact>();
            if(saved==null)return false;
            var request=await store.Request(row.RequestId,t);
            var current=await ReservationUseGateV1.Inspect(db,access,authority,request,input.ReservationId,input.ClaimId,
                "useRead",null,[input],false,t);
            var fact=ReservationUseGateV1.Fact(current,input);
            if(!ReservationUseGateV1.Complete(current.Participants) || current.Facts.Length!=1 ||
                fact==null || !SameExecution(saved,fact) || !await Terminal(use,fact,t) ||
                fact.State=="EXECUTED" && !DispositionCovers(current,fact,await Now(t)))return false;
        }
        return true;
    }

    private async Task<RsvProof> Assemble(RsvRequest r,RsvAction a,Review review,RsvFence fence,CancellationToken t)
    {
        var f=review.Facts;
        var pending=new List<string>();
        var outcomes=new List<RsvProofOutcome>();
        var complete=ReservationUseGateV1.Complete(f.Participants) && f.Facts.Length==review.Uses.Length &&
            ReservationUseGateV1.Complete(fence.Participants);
        var slots=await store.Entries.Where(x=>x.RequestId==r.Id && x.Step=="useSlot").ToArrayAsync(t);
        foreach(var entry in slots)
        {
            var slot=entry.Value<RsvUseSlot>();
            if(!ReservationRangesV1.Hits(slot.Demand,fence.Demand))continue;
            var header=await store.Group(slot.Input.Producer,slot.Input.ExecutionIdentity.Id,t);
            if(header!=null && !await GroupSettled(header.Value<RsvUseGroup>(),t))pending.Add(slot.Input.UseRequestKey);
        }
        foreach(var use in review.Uses)
        {
            if(pending.Contains(use.Input.UseRequestKey))continue;
            var fact=ReservationUseGateV1.Fact(f,use.Input);
            var saved=(await store.Action(use.UseId,"outcome",t))?.Value<RsvUseFact>();
            if(fact==null || !await Terminal(use,fact,t) || saved!=null && !SameExecution(saved,fact) ||
                fact.State=="EXECUTED" && !DispositionCovers(f,fact,await Now(t)))
            {
                pending.Add(use.Input.UseRequestKey);
                continue;
            }
            outcomes.Add(new(use.Reference,fact.State=="EXECUTED"?"EXECUTED_DISPOSITIONED":fact.State,
                fact.SourceReceipt!,fact.StockReceipt,fact.Disposition));
        }
        // 已拣区间必须能反查到完整、已处置的原拣货。空列表不能解释实际拣货。
        foreach(var picked in review.Position.Picked.Where(p=>fence.Demand.Any(d=>ReservationRangesV1.Intersects(d,p.Demand))))
            if(!review.Uses.Any(u=>u.Input.Action=="PICK" && u.Demand.Any(d=>Qty(d.From)<=Qty(picked.Demand.From) &&
                Qty(d.To)>=Qty(picked.Demand.To)) && outcomes.Any(o=>o.UseRef==u.Reference && o.Outcome=="EXECUTED_DISPOSITIONED")))
                complete=false;
        return new("RSV-NO-FURTHER-USE-1",a.ClaimId,a.Id,fence.Selection,$"claim/{a.ClaimId:D}/{a.Id:D}",
            fence.Revision,f.Participants.Reference,outcomes.ToArray(),pending.ToArray(),r.Scope,Decision(a),complete && pending.Count==0);
    }

    private async Task<(Review Review,RsvFence Fence,RsvProof Proof)> Proof(RsvRequest r,RsvAction a,
        string operation,bool write,CancellationToken t)
    {
        var fences=await store.Fences(r.Id,t);
        var fence=fences.LastOrDefault(x=>x.ActionId==a.Id)??throw Error("USE_OUTCOME_UNKNOWN",409);
        var review=await ReviewAction(r,a,operation,write,t);
        var f=review.Facts;
        var version=long.Parse(fence.Revision,CultureInfo.InvariantCulture);
        if(f.Control!=fence.Control || f.Source.WriterFence!=fence.WriterFence ||
            Digest(f.Permit)!=Digest(fence.Permit) || Digest(review.Uses)!=Digest(fence.Uses) ||
            !SameRanges(fence.Demand,review.Selected.Select(m=>m.Demand).ToArray()) ||
            fences.Any(x=>long.Parse(x.Revision,CultureInfo.InvariantCulture)>version && ReservationRangesV1.Hits(x.Demand,fence.Demand)) ||
            (await store.Stops(r.Id,t)).Any(x=>long.Parse(x.Revision,CultureInfo.InvariantCulture)>version &&
                ReservationRangesV1.Hits(x.Demand,fence.Demand)))throw Error("USE_FENCE_CHANGED",409);
        var proof=await Assemble(r,a,review,fence,t);
        if(proof.Complete && Digest(f.Participants)!=Digest(fence.Participants))throw Error("USE_FENCE_CHANGED",409);
        return (review,fence,proof);
    }

    private async Task<JsonElement> ReadProof()
    {
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-release-plan",ct);
        var (r,a)=await LoadAction(cmd.Target);
        if(a.Kind!=Release)throw Hidden();
        await CheckMembers(await StockReservationPoolV1.Capture(db,access,r.Source.Dimensions,ct));
        if(await store.Action(a.Id,"commit",ct) is {} applied)
        {
            await RequireStockOriginal(r,applied.Value<RsvEffect>());
            return Element((await store.Action(a.Id,"prepare",ct))!.Value<RsvPreparation>().Plan.Disposition!.Proof);
        }
        if(!(await store.Fences(r.Id,ct)).Any(x=>x.ActionId==a.Id))throw Hidden();
        return Element((await Proof(r,a,"proof",false,ct)).Proof);
    }
}
