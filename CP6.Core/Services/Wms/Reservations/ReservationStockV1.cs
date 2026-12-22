using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

// 由已冻结的 RSV 准备原件进入 Stock。原件查询只要求当前披露，新增效果另过当前使用门。
internal sealed class ReservationStockV1(CP6Context db,OperationsAccessV1 actor,RsvRequest r,RsvAction action,
    RsvPreparation preparation,Func<bool,CancellationToken,Task>? verify) : IStockControlSourceV1
{
    internal static RsvPreparation Prepare(CP6Context db,OperationsAccessV1 actor,RsvRequest request,
        RsvAction action,RsvPlan plan,RsvApproval? approval,string reason)
    {
        var s=request.Source;
        var create=action.Kind==Create;
        var write=action.Kind switch {Create=>"CLAIM_CREATE",Back=>"CLAIM_BACKING",Allocate=>"CLAIM_ALLOCATE",
            Release=>"CLAIM_RELEASE",_=>throw Invalid()};
        var locator=new StockSourceCanonicalV1(Owner,$"rsv-action/{action.Id:D}");
        var target=new StockActionTargetV1(create?"RESERVATION_KEY":"CLAIM",
            create?$"rsv/{request.Id:D}":action.ClaimId.ToString("D"));
        var data=new Dictionary<string,object> {["reason"]=action.Reason};
        if(create)
        {
            data["reservationKey"]=target.Key;
            data["source"]=new ReturnStockWireSourceV1(Owner,"RESERVATION",request.Id.ToString("D"),"1",locator.ExecutionKey,s.RequestVersion);
            data["sourceGrantRef"]=s.SourceGrantRef;
            data["requestedUse"]=new ReturnStockUseV1("RESERVE",s.Dimensions.OriginPurposeRef,s.DemandRef,s.Dimensions.TechnicalIdentity.RevisionRef);
            data["poolId"]=plan.Pool.Version.PoolId;
            data["expectedPoolRevision"]=plan.Pool.Version.Revision;
            data["grantedQuantity"]=plan.Granted;
            data["baseUomRef"]=s.Dimensions.BaseUomRef;
            data["backing"]=plan.Spans;
        }
        else
        {
            data["expectedClaimRevision"]=plan.Input.ExpectedClaimRevision!;
            data["expectedPools"]=new[]{plan.Pool.Version};
            data["sourceActionRef"]=null!;
            data["spans"]=plan.Spans;
            data["quantity"]=action.Quantity;
            if(action.Kind==Allocate)data["allocationKey"]=locator.ExecutionKey;
        }
        var stock=new StockActionInputV1(write,create?null:action.ClaimId,Element(data));
        var core=StockQuantityActionV1.Project(stock,true);
        var basis=new FulfilmentRefV1(Owner,action.Id.ToString("D"),"1",
            Hash("RSV-ACTION-1",new {locator,target,write,core,plan.PlanRef,request.Scope}));
        if(!create)
        {
            data["sourceActionRef"]=basis;
            stock=stock with { Input=Element(data) };
        }
        var definition=new StockActionDefinitionV1("STK-SOURCE-ACTION-1",locator,write,basis,target,core,
            StockPostingBusinessV1.Digest(core),request.Scope,"AUTHORIZED");
        var intent=new ReturnStockPlanRefV1(Guid.NewGuid(),"1",Hash("STK-FROZEN-INTENT-1",new {definition,stock,plan.Pool}));
        var result=new RsvPreparation(plan,intent,new(locator,write,"STK-ACTION-EFFECT-1",""),definition,stock,
            Guid.NewGuid(),Guid.NewGuid(),approval,approval==null?null:Hash("RSV-MANUAL-APPROVAL-1",approval),reason);
        var source=new ReservationStockV1(db,actor,request,action,result,null);
        var cut=StockQuantityControlV1.Cut(db,actor,source.Admission(actor),stock,locator);
        return result with { Identity=result.Identity with {BusinessDigest=cut.BusinessDigest} };
    }

    private StockControlAdmissionV1 Admission(OperationsAccessV1 current)
    {
        var plan=preparation.Plan;
        var selected=plan.Candidates.Where(x=>Qty(x.SelectedQuantity)>0).ToArray();
        var members=plan.Pool.Members.Where(m=>plan.Disposition?.Rows.Contains(m.RowId)==true || selected.Any(x=>x.LocationId==m.LocationId &&
            x.WarehouseId==m.WarehouseId && m.Roots.Contains(x.Span.RootId))).ToDictionary(m=>m.RowId,m=>m.Dimensions);
        StockReleaseProtectionV1? protection=null;
        if(action.Kind==Release)
        {
            if(plan.Disposition?.Proof is not {Complete:true,PendingUseKeys.Length:0} proof ||
                proof.ClaimId!=action.ClaimId || proof.ReleaseActionId!=action.Id ||
                plan.Disposition.NoFurtherUseRef.Digest!=Hash(proof.Schema,proof))throw Inconsistent();
            protection=new(action.ClaimId,long.Parse(plan.Input.ExpectedClaimRevision!,CultureInfo.InvariantCulture),
                preparation.Definition.ActionRef,true,[]);
        }
        return new(new(db,db.Database.CurrentTransaction!,db.CurrentTenantId,current.ActorId,preparation.Definition),
            action.ClaimId,preparation.Binding,r.Environment,r.Mode,r.Grant.Reference,r.Grant.Granted,r.Grant.Unit,
            members,ReleaseProtection:protection,OriginalCommand:preparation.Command,ReservationPool:plan.Pool);
    }

    internal StockPostingSourceCutV1 Cut()=>StockQuantityControlV1.Cut(db,actor,Admission(actor),
        preparation.StockRequest,preparation.Identity.Locator);

    public async Task<StockControlAdmissionV1?> ReadAsync(CP6Context context,OperationsAccessV1 current,
        StockSourceCanonicalV1 locator,bool forUpdate,CancellationToken ct)
    {
        if(!ReferenceEquals(context,db) || !current.OwnsContext(db) || db.Database.CurrentTransaction==null ||
           db.CurrentTenantId!=preparation.Plan.Pool.Tenant || actor.ActorId!=current.ActorId ||
           locator!=preparation.Identity.Locator || forUpdate && verify==null)return null;
        if(forUpdate)await verify!(false,ct);
        return Admission(current);
    }
    public Task<bool> CanReadAsync(CP6Context context,OperationsAccessV1 reader,StockControlReceiptV1 original,CancellationToken ct)
        =>Task.FromResult(ReferenceEquals(context,db) && reader.OwnsContext(db) && reader.ActorId==actor.ActorId &&
            db.CurrentTenantId==preparation.Plan.Pool.Tenant && original.Subject==action.ClaimId &&
            original.Command==preparation.Command && original.Authority==preparation.Definition.ActionRef &&
            original.Kind==preparation.Identity.WriteKind && original.EffectDigest==preparation.Identity.BusinessDigest);

    public async Task RequireFinalAsync(CP6Context context,OperationsAccessV1 current,StockControlAdmissionV1 admitted,
        StockControlReceiptV1 result,CancellationToken ct)
    {
        if(verify==null || !ReferenceEquals(admitted.Source.Transaction,db.Database.CurrentTransaction) ||
            !await CanReadAsync(context,current,result,ct))throw Error("SOURCE_BINDING_MISMATCH",409);
        await verify(true,ct);
    }

    internal static RsvMap[] Map(RsvRequest r,RsvAction action,RsvPreparation prep,StockControlReceiptV1 receipt,RsvEffect? prior)
    {
        if(action.Kind==Release)
            return ReservationRangesV1.Remove(prior??throw Inconsistent(),prep.Plan.Disposition??throw Inconsistent(),receipt);
        var next=prior?.Map.ToList()??[];
        var start=Qty(r.Source.DemandShare.Range.From);
        if(action.Kind==Create)
            next.Add(new(new(Text(start),Text(start+Qty(prep.Plan.Granted))),null,receipt.Operation,null,null));
        foreach(var span in prep.Plan.Spans)
        {
            var additions=receipt.Changes.Where(c=>c.Change==1 && Overlap(c.Span,span)).OrderBy(c=>Qty(c.Span.From)).ToArray();
            var pos=Qty(span.From);
            foreach(var c in additions)
            {
                if(pos!=Qty(c.Span.From) || c.Control.Subject!=action.ClaimId || c.Control.Binding!=prep.Binding ||
                    c.Control.State!=(action.Kind==Allocate?"ALLOCATED":"RESERVED"))throw Inconsistent();
                var stop=Qty(c.Span.To);
                while(pos<stop)
                {
                    // 中段已释放时存在多个未背书区间。分割后的余段也要按原需求顺序选择，与使用门核过的范围相同。
                    var old=action.Kind!=Allocate?next.Where(m=>m.Span==null).MinBy(m=>Qty(m.Demand.From)):
                        next.FirstOrDefault(m=>m.Span?.RootId==span.RootId && m.Allocation==null &&
                            Qty(m.Span.From)<=pos && pos<Qty(m.Span.To));
                    if(old==null)throw Inconsistent();
                    var d0=Qty(old.Demand.From);
                    var d1=Qty(old.Demand.To);
                    var left=d0+(old.Span==null?0:pos-Qty(old.Span.From));
                    var amount=Math.Min(stop-pos,d1-left);
                    if(amount<=0)throw Inconsistent();
                    if(action.Kind==Allocate && !receipt.Changes.Any(x=>x.Change==-1 && x.Control.Binding==old.Binding &&
                        x.Control.State=="RESERVED" && x.Span==c.Span))throw Inconsistent();
                    next.Remove(old);
                    if(left>d0)next.Add(old with { Demand=new(Text(d0),Text(left)),Span=old.Span! with { To=Text(pos) } });
                    next.Add(new(new(Text(left),Text(left+amount)),new(span.RootId,Text(pos),Text(pos+amount)),
                        receipt.Operation,prep.Binding,action.Kind==Allocate?prep.Binding:null));
                    if(left+amount<d1)next.Add(old with {Demand=new(Text(left+amount),Text(d1)),
                        Span=old.Span==null?null:old.Span with {From=Text(pos+amount)}});
                    pos+=amount;
                }
            }
            if(pos!=Qty(span.To))throw Inconsistent();
        }
        var ordered=next.OrderBy(m=>Qty(m.Demand.From)).ToArray();
        foreach(var m in ordered)
        {
            if(Qty(m.Demand.From)<start || Qty(m.Demand.To)<=Qty(m.Demand.From) ||
                m.Span!=null && Size(m.Span)!=ReservationRangesV1.Length(m.Demand))throw Inconsistent();
            start=Qty(m.Demand.To);
        }
        if(ordered.Sum(m=>ReservationRangesV1.Length(m.Demand))!=(prior==null?Qty(prep.Plan.Granted):
            prior.Map.Sum(m=>ReservationRangesV1.Length(m.Demand))) ||
            ordered.Where(m=>m.Span==null).Sum(m=>Qty(m.Demand.To)-Qty(m.Demand.From))!=Qty(receipt.Unbacked))
            throw Inconsistent();
        return ordered;
    }
    internal static Exception Inconsistent()=>Error("SOURCE_MAPPING_INCONSISTENT",409);

    internal static RsvEffect Effect(RsvRequest r,RsvAction action,RsvPreparation prep,
        StockControlReceiptV1 stock,RsvEffect? prior)
    {
        var map=Map(r,action,prep,stock,prior);
        var reservationId=action.ReservationId??Guid.NewGuid();
        var receipt=new ReturnStockReceiptRefV1(Owner,Guid.NewGuid().ToString("D"),"1");
        var original=new ReturnStockReceiptRefV1("STOCK",stock.Operation.ToString("D"),"1");
        var locator=prep.Identity.Locator;
        var v=prep.Plan.Pool.Version;
        var version=checked(long.Parse(v.Revision,CultureInfo.InvariantCulture)+1+
            stock.Pools.Sum(p=>long.Parse(p.Revision,CultureInfo.InvariantCulture)-
                long.Parse(prep.Plan.Pool.Members.Single(m=>m.RowId==p.PoolId).Revision,CultureInfo.InvariantCulture)));
        var result=new ReturnStockResultV1(original,null,stock.Subject,null,null,null,[],null,null,[],[],
            [new(v.PoolId,version.ToString(CultureInfo.InvariantCulture))],stock.EffectDigest);
        var stockResult=new ReturnStockResponseV1(stock.Operation,new(locator.Producer,locator.ExecutionKey,stock.Command),
            "SUCCEEDED","COMMITTED",result,"OK",false,[],[],"1",[],true,false);
        var requested=Qty(r.Source.RequestedBaseQuantity);
        var accepted=Qty(prep.Plan.Granted);
        var range=r.Source.DemandShare.Range;
        var split=Text(Qty(range.From)+accepted);
        var outcome=action.Kind!=Create?null:new {receipt,state=accepted==requested?"ACCEPTED_FULL":"ACCEPTED_PARTIAL_FINAL",
            requestedQuantity=Text(requested),acceptedQuantity=Text(accepted),unacceptedFinalQuantity=Text(requested-accepted),
            acceptedDemandRanges=new[]{new RsvRange(range.From,split)},
            unacceptedFinalRanges=accepted==requested?Array.Empty<RsvRange>():[new RsvRange(split,range.To)],
            noFurtherExecutionForUnaccepted=true,claimId=stock.Subject,stockReceipt=original};
        return new(reservationId,action.Id,stock,map,Element(new {actionId=action.Id,requestId=r.Id,reservationId,prep.Identity,
            status="SUCCEEDED",commitKnowledge="COMMITTED",stockOperationId=stock.Operation,stockResult,rsvReceipt=receipt,
            requestOutcome=outcome,releaseOutcome=prep.Plan.Disposition is not {} release?null:new {
                release.ReleaseDecisionRef,release.NoFurtherUseRef,release.Selection,closed=release.Selected,
                stockEvent=stock.Operation,stockReceipt=original,fenceState="RELEASED"},
            actionRevision="4",replayed=false,current=(object?)null,
            allowedRecoveryActions=Array.Empty<string>(),simulation=false}),receipt);
    }
}
