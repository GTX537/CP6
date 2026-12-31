using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

internal static class ReservationPlannerV1
{
    internal sealed record RouteCheck(Guid[] Order,string? Reason,bool Unknown=false);

    internal static Guid[] Warehouses(RsvSource s,RsvEvidence e,RsvRoute policy,DateTimeOffset now)
    {
        var check=CurrentRoute(s,e,policy,now);
        if(check.Reason==null)return check.Order;
        var (code,status)=check.Reason switch
        {
            "NO_ROUTE"=>("NO_ROUTE",422),
            "ROUTE_INPUT_UNKNOWN"=>("ROUTE_INPUT_UNKNOWN",409),
            _=>("ROUTE_POLICY_UNAVAILABLE",409)
        };
        throw check.Unknown?Error(code,status):Settled(code,status);
    }

    // 详情和计划使用同一当前选择器、有效区间与首条匹配规则。历史读取保留具体限制原因。
    internal static RouteCheck CurrentRoute(RsvSource s,RsvEvidence e,RsvRoute? policy,DateTimeOffset now)
    {
        if(policy==null || !Ref(policy.Reference) || policy.Domain!=s.PolicyDomainRef || !Version(policy.SelectorRevision) ||
           policy.Method is not ("FEFO" or "FIFO") ||
           policy.WarehouseMode is not ("SINGLE_WAREHOUSE" or "MULTI_WAREHOUSE") ||
           policy.LotMode is not ("SINGLE_LOT" or "MULTI_LOT") || policy.ManualMode is not ("WITH_APPROVAL" or "DISABLED") ||
           policy.Fallback is not ("NEVER" or "NO_MATCH_ONLY" or "AFTER_INSUFFICIENT") ||
           policy.MinimumShelfSeconds is <0 or >3155760000 || !Ref(policy.ShelfPolicy) ||
           policy.Rules==null || policy.Rules.DistinctBy(x=>x.Rank).Count()!=policy.Rules.Length ||
           policy.Rules.Any(x=>x.Rank<1 || x.WarehouseIds is not {Length:>0} || x.WarehouseIds.Contains(Guid.Empty) ||
               x.Customers?.Length==0 || x.Products?.Length==0 || x.Uses?.Length==0) || policy.FallbackWarehouses==null)
            return new([],"ROUTE_POLICY_UNAVAILABLE",true);
        var window=policy.Validity;
        if(window==null || !Ref(window.BasisRef) || window.ValidFrom==default ||
            !(window.Kind=="NO_END" && window.ValidTo==null || window.Kind=="FINITE" && window.ValidTo>window.ValidFrom))
            return new([],"ROUTE_POLICY_UNAVAILABLE",true);
        if(!policy.Active)return new([],"ROUTE_POLICY_INACTIVE");
        if(!Valid(window,now))return new([],window.ValidFrom>now?"ROUTE_POLICY_NOT_STARTED":"ROUTE_POLICY_EXPIRED");
        Guid[]? matched=null;
        foreach(var rule in policy.Rules.OrderBy(x=>x.Rank))
        {
            if(rule.Customers!=null && (s.Customer.Reference==null || !rule.Customers.Contains(s.Customer.Reference.Id)) ||
               rule.Products!=null && !rule.Products.Contains(s.Dimensions.ProductRef.Id) ||
               rule.Uses!=null && !rule.Uses.Contains(s.OutboundUse))continue;
            if(rule.Prefix is {} prefix)
            {
                if(!Named(prefix) || !Ref(rule.CodePolicy) || rule.CodePolicy!=e.CodePolicy || !Named(e.ProductCode))
                    return new([],"ROUTE_INPUT_UNKNOWN",true);
                if(!e.ProductCode!.StartsWith(prefix,StringComparison.Ordinal))continue;
            }
            matched=rule.WarehouseIds;
            break;
        }
        var choices=matched??(policy.Fallback=="NO_MATCH_ONLY"?policy.FallbackWarehouses:[]);
        if(choices.Length==0)return new([],"NO_ROUTE");
        return new(choices.Where(s.WarehouseIds.Contains).Distinct().ToArray(),null);
    }

    internal static RsvDependency RouteDependency(RsvSource s,RsvEvidence e,RsvRoute route,Guid[] order) =>
        new("ROUTE",route.Reference.Id,route.SelectorRevision,
            Hash("RSV-ROUTE-1",new {route,order,e.ProductCode,e.CodePolicy,s.Customer,s.OutboundUse}));

    internal static async Task<RsvPlan> Build(CP6Context db,OperationsAccessV1 access,IReservationAuthorityV1 source,
        RsvRequest r,RsvAction action,RsvPlanInput input,Guid id,RsvEvidence e,DateTimeOffset now,
        CancellationToken ct,StockReservationPoolV1? beforeOwnWrite=null,ReservationPurchaseQualityV1? quality=null,
        bool bind=true)
    {
        var s=r.Source;
        var logical=action.Kind==Create && s.Mode=="LOGICAL_WITH_DEFERRED_BACKING";
        var pool=beforeOwnWrite??await StockReservationPoolV1.Capture(db,access,s.Dimensions,ct);
        var dependencies=new List<RsvDependency>
        {
            new("POOL",pool.Version.PoolId.ToString("D"),pool.Version.Revision,Digest(pool)),
            new("SOURCE",e.Current.Id,e.Current.Version,Digest(new {e.Current,e.Scope,e.WriterFence,e.Grant,e.Conversion}))
        };
        if(input.ExpectedActionRevision!="1")throw Error("ACTION_REVISION_STALE",412);
        if(action.Kind==Create)
        {
            if(input.ExpectedClaimRevision!=null)throw Invalid("expectedClaimRevision");
        }
        else
        {
            var cut=await StockCommittedCutV1.Capture(db,ct);
            var revision=await StockQuantityControlV1.CurrentRevision(db,action.ClaimId,ct,cut);
            var balance=await StockClaimBalanceV1.Read(db,action.ClaimId,cut,ct)??throw Error("SOURCE_MAPPING_INCONSISTENT",409);
            if(input.ExpectedClaimRevision!=revision.ToString(CultureInfo.InvariantCulture))
                throw Error("STOCK_CLAIM_VERSION_CONFLICT",409);
            if(Qty(action.Quantity)>(action.Kind==Back?balance.Unbacked:balance.ReservedUnallocated))throw Error("CLAIM_QUANTITY_EXCEEDED");
        }
        RsvRoute? route=null;
        FulfilmentRefV1? decision=null;
        RsvCandidate[] candidates=[];
        ReturnStockSpanV1[] selected=[];
        string? block=null;
        if(logical)
        {
            if(input.ManualSelection is {Length:>0} || input.PolicyRef!=null)throw Invalid("manualSelection");
        }
        else
        {
            route=e.Route??throw Error("ROUTE_POLICY_UNAVAILABLE",409);
            if(input.PolicyRef!=null && input.PolicyRef!=route.Reference)throw Settled("ROUTE_SELECTOR_STALE",409);
            if(input.ManualSelection!=null && route.ManualMode!="WITH_APPROVAL")throw Settled("MANUAL_SELECTION_DISABLED");
            var order=Warehouses(s,e,route,now);
            if(quality!=null)await quality.Hold(r,pool,ct);
            var gathered=await Collect(db,access,source,action,pool,e,route,now,dependencies,ct,quality);
            (candidates,selected,block)=Choose(gathered,action,s,route,order,input.ManualSelection,quality);
            if((selected.Sum(Size)<Qty(action.Quantity) || block==CrossRoot) &&
               route.Fallback=="AFTER_INSUFFICIENT" && input.ManualSelection==null)
            {
                order=order.Concat(route.FallbackWarehouses.Where(s.WarehouseIds.Contains)).Distinct().ToArray();
                (candidates,selected,block)=Choose(gathered,action,s,route,order,null,quality);
            }
            if(input.ManualSelection==null && selected.Sum(Size)<Qty(action.Quantity) &&
                gathered.Any(x=>x.Reason==Unknown && order.Contains(x.Eligibility.Warehouse)))
                throw Settled(Unknown,409);
            if(bind && block==null && quality?.Batch is {} batch && selected.Length!=0 && quality.Inspected(selected[0].RootId))
                await batch.Select(selected[0].RootId,ct);
            var dependency=RouteDependency(s,e,route,order);
            decision=new(Owner,"route/"+action.Id.ToString("D"),route.SelectorRevision,dependency.Digest);
            dependencies.Add(dependency);
        }
        var granted=action.Kind!=Create?Zero:logical?action.Quantity:Text(selected.Sum(Size));
        var frozen=new {schema="RSV-FROZEN-PLAN-1",actionId=action.Id,actionRevision="1",action.Kind,action.RequestId,
            action.ReservationId,r.Scope,sourceRequestRef=r.Reference,requestedQuantity=action.Quantity,plannedGrantedQuantity=granted,
            selectedSpans=selected,oldSpans=Array.Empty<ReturnStockSpanV1>(),selectionPolicyRef=route?.Reference,routeDecisionRef=decision,
            input.ExpectedClaimRevision,expectedPools=new[]{pool.Version},dependencies,releaseSelection=(object?)null,
            noFurtherUseRef=(object?)null,action.Reason};
        var business=Hash("RSV-PLAN-1",new {action.Id,action.Kind,r.Reference,r.Scope,route=route?.Reference,decision,
            selected,granted,action.Quantity,action.Reason,manual=input.ManualSelection!=null});
        return new(new(id,"1",Hash("RSV-FROZEN-PLAN-1",frozen)),business,input,pool,granted,selected,
            candidates,route,decision,dependencies.ToArray(),block);
    }

    private sealed record Slice(RsvEligibility Eligibility,ReturnStockSpanV1 Span,string? Reason);

    private static async Task<Slice[]> Collect(CP6Context db,OperationsAccessV1 access,IReservationAuthorityV1 source,
        RsvAction action,StockReservationPoolV1 pool,RsvEvidence e,RsvRoute route,DateTimeOffset now,
        List<RsvDependency> dependencies,CancellationToken ct,ReservationPurchaseQualityV1? quality)
    {
        var rows=pool.Members.Select(m=>m.RowId).ToArray();
        var (cut,book)=await StockCommittedCutV1.CapturePools(db,access.InventoryStocks(),rows,ct,includeHistory:true);
        if(book.Length!=rows.Length || book.Any(b=>b.UnexplainedMovements is {Length:>0} || b.PendingVersion && !b.HasStagedWrite))
            throw Error("STOCK_POOL_COVERAGE_UNKNOWN",409);
        var s=e.Request;
        var use=new StockRequestedUseV1(action.Kind==Allocate?"ALLOCATE":"RESERVE",s.Dimensions.OriginPurposeRef,
            s.DemandRef,s.Dimensions.TechnicalIdentity.RevisionRef);
        var result=new List<Slice>();
        foreach(var member in pool.Members)
        {
            var amounts=book.Single(b=>b.Id==member.RowId);
            var question=new StockAvailabilityQuestionV1(member.RowId,use.Action,use.PurposeRef.Id,use);
            var bookAmounts=new StockCommittedCutV1.PoolAmounts(cut!,amounts.Physical,amounts.Allocated);
            var purchase=quality?.PurchaseRow(member.RowId)==true;
            var facts=await StockAvailabilityProjectionV1.Inspect(db,access,question,bookAmounts,purchase?quality:source,ct);
            // Inspect 先核实物、账面及保护段，只有采购限制缺证可按根排除，账实不符仍整池拒绝。
            if(facts.Availability.Status!="COMPLETE" && !(purchase && facts.Availability.Reason==Unknown) ||
                facts.Restrictions.Any(x=>!Ref(x.CompleteSource)))throw Error(Unknown,409);
            var legacy=facts;
            if(quality?.Mixed(member.RowId)==true)
            {
                legacy=await StockAvailabilityProjectionV1.Inspect(db,access,question,bookAmounts,source,ct);
                if(legacy.Availability.Status!="COMPLETE" || legacy.Restrictions.Any(x=>!Ref(x.CompleteSource)))
                    throw Error(Unknown,409);
            }
            var dependenciesForRow=ReferenceEquals(legacy,facts)?facts.Restrictions:[..facts.Restrictions,..legacy.Restrictions];
            if(action.Kind==Create && purchase && ReservationPurchaseQualityV1.Inspection(member,facts.Restrictions) is {} inspection)
                dependencies.Add(inspection);
            dependencies.Add(new("ELIGIBILITY",member.RowId.ToString("D"),member.Revision,
                Hash("RSV-ELIGIBILITY-1",new {facts.Slices,restrictions=dependenciesForRow.OrderBy(x=>x.Kind)
                    .Select(x=>new {x.Kind,x.CompleteSource,x.Blocked,x.NativeHead}),
                    gates=e.Eligibility.Where(x=>x.Row==member.RowId).Distinct().OrderBy(x=>x.Root)})));
            foreach(var slice in facts.Slices)
            {
                var proof=e.Eligibility.Where(x=>x.Row==member.RowId && x.Root==slice.Span.RootId).Distinct().ToArray();
                if(proof.Length!=1 || !member.Roots.Contains(slice.Span.RootId))throw Error("STOCK_POOL_COVERAGE_UNKNOWN",409);
                var p=proof[0];
                if(p.Site!=s.Dimensions.SiteId || p.Location!=member.LocationId || p.Warehouse!=member.WarehouseId ||
                    member.Dimensions.SerialRef!=null && !p.Serial ||
                    p.LotId!=member.Dimensions.Lot.LotId || !p.LocationReady || !Ref(p.LocationRef))
                    throw Settled("MASTER_BLOCKED");
                if(!s.WarehouseIds.Contains(p.Warehouse) || s.LotConstraint.LotIds is {} lots &&
                   (p.LotId==null || !lots.Contains(p.LotId)))continue;
                if(!Ref(p.QualityRef) || !Ref(p.UseRef) || p.Quality is not ("PENDING" or "ACCEPTED" or "HOLD" or "REJECTED") ||
                    p.ReceivedAt==null || p.ExpiryKnowledge is not ("KNOWN" or "NOT_APPLICABLE") ||
                    (p.ExpiryKnowledge=="KNOWN")!=(p.ExpiryAt!=null))throw Error("CANDIDATE_EVIDENCE_UNKNOWN",409);
                var inspected=quality?.Inspected(p.Root)==true;
                var restrictions=inspected?facts.Restrictions:legacy.Restrictions;
                var voided=inspected && quality!.Batch?.Voided.Contains(p.Root)==true;
                var unknown=inspected && !voided && (restrictions.Length==0 || quality!.Unproven(p.Root));
                var active=slice.Controls;
                var usable=action.Kind==Allocate
                    ? active.Length==1 && active[0].SubjectId==action.ClaimId && active[0].State=="RESERVED"
                    : active.Length==0;
                var reasons=voided?"STOCK_RANGE_RESTRICTED":!p.TechnicalUseAllowed || p.Purpose!=use.PurposeRef?"TECH_USE_BLOCKED":
                    member.Blocked?"MASTER_BLOCKED":!inspected && p.Quality!="ACCEPTED"?"QUALITY_BLOCKED":
                    p.ExpiryAt is {} end && (end<=now || (end-s.NeedAt).TotalSeconds<route.MinimumShelfSeconds)?"EXPIRED":
                    !usable?"STOCK_RANGE_UNAVAILABLE":null;
                var spans=restrictions.Where(x=>!unknown || x.Kind!=StockRestrictionKindV1.Quality)
                    .SelectMany(x=>x.Blocked).Where(x=>Overlap(x,slice.Span)).ToArray();
                var start=Qty(slice.Span.From);
                var stop=Qty(slice.Span.To);
                var points=spans.SelectMany(x=>new[]{Qty(x.From),Qty(x.To)}).Where(x=>x>start && x<stop)
                    .Append(start).Append(stop).Distinct().Order().ToArray();
                for(int i=1;i<points.Length;i++)
                {
                    var segment=new ReturnStockSpanV1(p.Root,Text(points[i-1]),Text(points[i]));
                    var reason=reasons??(spans.Any(x=>Overlap(x,segment))?"STOCK_RANGE_RESTRICTED":unknown?Unknown:null);
                    var gate=inspected ? p with { Quality=voided || unknown || restrictions.Single(x=>x.Kind==StockRestrictionKindV1.Quality)
                        .Blocked.Any(x=>Overlap(x,segment))?"PENDING":"ACCEPTED" } : p;
                    result.Add(new(gate,segment,reason));
                }
            }
        }
        if(result.Count>StockSourceFactsV1.Limit)throw Error("ATOMIC_UNIT_TOO_LARGE",413);
        return result.ToArray();
    }

    private const string CrossRoot="CROSS_ROOT_NOT_SUPPORTED";
    private const string Unknown="STOCK_RESTRICTION_COVERAGE_UNKNOWN";

    private static (RsvCandidate[],ReturnStockSpanV1[],string?) Choose(Slice[] stock,RsvAction action,RsvSource s,
        RsvRoute policy,Guid[] order,ReturnStockSpanV1[]? manual,ReservationPurchaseQualityV1? quality)
    {
        var sorted=stock.Where(x=>order.Contains(x.Eligibility.Warehouse)).OrderBy(x=>Array.IndexOf(order,x.Eligibility.Warehouse))
            .ThenBy(x=>policy.Method=="FEFO"?x.Eligibility.ExpiryAt??DateTimeOffset.MaxValue:x.Eligibility.ReceivedAt)
            .ThenBy(x=>policy.Method=="FEFO"?x.Eligibility.ReceivedAt:x.Eligibility.ExpiryAt??DateTimeOffset.MaxValue)
            .ThenBy(x=>x.Eligibility.LotId,StringComparer.Ordinal).ThenBy(x=>x.Eligibility.Location)
            .ThenBy(x=>x.Span.RootId).ThenBy(x=>Qty(x.Span.From)).ToArray();
        var qty=Qty(action.Quantity);
        var minimum=action.Kind==Create && s.PartialPolicy=="ALLOW_FINAL_PARTIAL"?Qty(s.MinAcceptQuantity!):qty;
        var singleWh=policy.WarehouseMode=="SINGLE_WAREHOUSE";
        var singleLot=policy.LotMode=="SINGLE_LOT";
        var groups=sorted.Where(x=>x.Reason==null).GroupBy(x=>(singleWh?x.Eligibility.Warehouse:Guid.Empty,
            singleLot?x.Eligibility.LotId:null)).ToArray();
        List<ReturnStockSpanV1> chosen=[];
        bool NeedsMultipleRoots() => quality!=null && chosen.Any(x=>quality.Inspected(x.RootId)) &&
            chosen.Any(x=>x.RootId!=chosen[0].RootId);

        List<ReturnStockSpanV1> Take(IEnumerable<Slice> group)
        {
            var take=new List<ReturnStockSpanV1>();
            var remaining=qty;
            foreach(var x in group)
            {
                var n=Math.Min(Size(x.Span),remaining);
                if(x.Eligibility.Serial && (Size(x.Span)!=1 || n!=1))continue;
                take.Add(x.Span with {To=Text(Qty(x.Span.From)+n)});
                remaining-=n;
                if(remaining==0)break;
            }
            return take;
        }
        if(manual!=null)
        {
            if(manual.Length is 0 or >2000 || manual.Any(x=>x==null || x.RootId==Guid.Empty || Size(x)<=0))throw Invalid("manualSelection");
            foreach(var x in manual)
            {
                if(chosen.Any(y=>Overlap(x,y)))throw Invalid("manualSelection");
                chosen.Add(new(x.RootId,Text(Qty(x.From)),Text(Qty(x.To))));
            }
            if(sorted.Any(x=>x.Reason==Unknown && chosen.Any(span=>Overlap(x.Span,span))))throw Settled(Unknown,409);
            if(!groups.Any(group=>chosen.All(span=>group.Any(x=>x.Span.RootId==span.RootId &&
                Qty(x.Span.From)<=Qty(span.From) && Qty(x.Span.To)>=Qty(span.To) && (!x.Eligibility.Serial || Size(span)==1)))))
                throw Settled("MANUAL_SELECTION_INVALID");
            if(chosen.Sum(Size)>qty)throw Invalid("manualSelection");
        }
        else
        {
            foreach(var group in groups)
            {
                var take=Take(group);
                var total=take.Sum(Size);
                if(total==qty || chosen.Count==0 && total>=minimum)chosen=take;
                if(total==qty)break;
            }
            // 只在原自动选择需要跨采购根时重选。组内仍按原先后，不能跨仓或批号拼凑。
            if(NeedsMultipleRoots())
            {
                var singles=groups.SelectMany(group=>group.GroupBy(x=>x.Span.RootId)).Select(Take).ToArray();
                // 同组旧库存可独立组合。先找整量，再按相同次序尝试客户允许的最低量。
                var legacy=groups.Select(group=>Take(group.Where(x=>!quality!.Inspected(x.Span.RootId))));
                var alternatives=singles.Concat(legacy).ToArray();
                chosen=alternatives.FirstOrDefault(take=>take.Sum(Size)==qty)??
                    alternatives.FirstOrDefault(take=>take.Sum(Size)>=minimum)??chosen;
            }
        }
        // 已整批作废的在库实物没有可补的依据，不能把它的排除原因当成整单的补救办法。
        bool Voided(Slice x)=>quality?.Batch?.Voided.Contains(x.Span.RootId)==true;
        var blocked=chosen.Sum(Size)<minimum?sorted.FirstOrDefault(x=>x.Reason!=null && !Voided(x))?.Reason??
            (singleLot && !sorted.Any(Voided)?"SINGLE_LOT_UNSATISFIED":"INSUFFICIENT_ELIGIBLE"):NeedsMultipleRoots()?CrossRoot:null;
        var candidates=sorted.Select(x=>{
            var p=x.Eligibility;
            var n=chosen.Where(y=>Overlap(y,x.Span)).Sum(Size);
            var cause=quality?.Batch?.Unknown.GetValueOrDefault(p.Root);
            string[] reasons=x.Reason==null?[]:cause==null || cause==x.Reason?[x.Reason]:[x.Reason,cause];
            return new RsvCandidate($"{p.Root:D}:{x.Span.From}:{x.Span.To}",p.Warehouse,p.Location,p.LotId,x.Span,
                x.Reason==null?Text(Size(x.Span)):Zero,Text(n),Array.IndexOf(order,p.Warehouse)+1,
                $"{p.ExpiryAt:O}/{p.ReceivedAt:O}/{p.LotId}",p.ExpiryKnowledge,p.ExpiryAt,p.ReceivedAt,p.Quality,
                x.Reason!=null?"EXCLUDED":n>0?"SELECTED":"ELIGIBLE_NOT_SELECTED",reasons);
        }).ToArray();
        return (candidates,chosen.ToArray(),blocked);
    }
}
