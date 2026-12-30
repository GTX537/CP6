using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

internal sealed partial class ReservationSessionV1
{
    private static readonly object Complete=new {state="COMPLETE",reasons=Array.Empty<string>()};
    private static string Target(RsvAction a)=>a.Kind==Create?$"reservation/rsv/{a.RequestId:D}":$"claim/{a.ClaimId:D}";
    private static JsonElement RequestView(RsvRequest r,RsvEffect? effect)
    {
        var outcome=effect?.Result.GetProperty("requestOutcome");
        return Element(new { requestId=r.Id,revision=effect==null?"1":"2",r.Source,sourceRef=r.Reference,
            state=outcome?.GetProperty("state").GetString()??"REGISTERED",reservationId=effect?.ReservationId,
            outcome,current=(object?)null,r.Scope,allowedActions=Array.Empty<object>(),simulation=false });
    }
    private static JsonElement DraftView(RsvRequest r,RsvAction a,RsvPreparation? prepared,RsvEffect? result,
        RsvRejection? refusal=null)=>
        Element(new {actionId=a.Id,revision=result!=null || refusal!=null?"4":prepared!=null?"3":"1",a.Kind,a.RequestId,a.ReservationId,
            a.SuccessorOf,draftInput=a.Input,state=refusal!=null?"REJECTED_FINAL":result!=null?"SUCCEEDED":prepared!=null?"PREPARED":"DRAFT",
            resultCode=refusal==null?null:"POOL_STALE",
            selectedPlanRef=prepared?.Plan.PlanRef,identity=prepared?.Identity,sourceActionRef=prepared?.Definition.ActionRef,
            r.Scope,allowedActions=Array.Empty<object>(),simulation=false});
    private static JsonElement PlanView(RsvAction a,RsvPlan p)=>Element(new {p.PlanRef,actionId=a.Id,actionRevision="1",a.Kind,
        targetKey=Target(a),a.RequestId,a.ReservationId,claimId=a.Kind==Create?(Guid?)null:a.ClaimId,
        requestedQuantity=a.Quantity,plannedGrantedQuantity=p.Granted,selectedBaseQuantity=a.Kind==Release?a.Quantity:Text(p.Spans.Sum(Size)),
        unfilledQuantity=a.Kind==Release?Zero:Text(Qty(a.Quantity)-(a.Kind==Create?Qty(p.Granted):p.Spans.Sum(Size))),
        releaseSelection=p.Disposition?.Selection,noFurtherUseRef=p.Disposition?.NoFurtherUseRef,
        releaseDecisionRef=p.Disposition?.ReleaseDecisionRef,
        selectedSpans=p.Spans,oldSpans=Array.Empty<ReturnStockSpanV1>(),p.Candidates,selectionPolicyRef=p.Route?.Reference,
        routeDecisionRef=p.Decision,p.Input.ExpectedClaimRevision,expectedPools=new[]{p.Pool.Version},p.Dependencies,
        coverage=Complete,blockingReasons=p.Block==null?Array.Empty<string>():[p.Block],canPrepare=p.Block==null,simulation=false});
    private static JsonElement PreparedView(RsvRequest r,RsvAction a,RsvPreparation p)
    {
        var body=new {intentRef=p.Intent,p.Reason};
        var suffix=a.Kind switch {Back=>$"/{a.ClaimId:D}/backings",Allocate=>$"/{a.ClaimId:D}/allocations",
            Release=>$"/{a.ClaimId:D}/releases",_=>""};
        return Element(new {actionId=a.Id,revision="3",a.Kind,a.RequestId,a.ReservationId,p.Identity,
            releaseSelection=p.Plan.Disposition?.Selection,noFurtherUseRef=p.Plan.Disposition?.NoFurtherUseRef,
            releaseDecisionRef=p.Plan.Disposition?.ReleaseDecisionRef,
            sourceActionRef=p.Definition.ActionRef,stockPreparation=new {intentRef=p.Intent,p.Identity,targetKey=Target(a),
                inputKind=p.StockRequest.WriteKind,p.StockRequest.Input,expectedPools=new[]{p.Plan.Pool.Version},
                authorityRef=p.Definition.ActionRef,coverage=Complete,blockingReasons=Array.Empty<string>(),canSubmit=true,
                nextCommand=new {method="POST",path="/internal/wms/stock/v1/claims"+suffix,body,ifMatch=(string?)null},simulation=false},
            selectedPlanRef=p.Plan.PlanRef,nextCommand=new {method="POST",path=$"/api/wms/reservations/v1/actions/{a.Id:D}/commit",body},
            sourceCurrentRef=r.Source.SourceControlRef,currentDependencies=p.Plan.Dependencies,
            blockingReasons=Array.Empty<string>(),simulation=false});
    }

    private static JsonElement ReleaseView(RsvRequest r,RsvAction a,RsvPreparation? prepared,RsvEffect? done)
    {
        var view=System.Text.Json.Nodes.JsonNode.Parse(DraftView(r,a,prepared,done).GetRawText())!;
        view["claimId"]=a.ClaimId;
        if(prepared!=null)
        {
            view["noFurtherUseRef"]=JsonSerializer.SerializeToNode(prepared.Plan.Disposition!.NoFurtherUseRef,RmaFormalStoreV1.Json);
            var original=done==null?PreparedView(r,a,prepared):WithStockCommand(done.Result,done.Stock);
            view[done==null?"originalPreparation":"originalResult"]=System.Text.Json.Nodes.JsonNode.Parse(original.GetRawText());
        }
        return Element(view);
    }

    // 两个操作者可能在不同阶段提交同一决定。RA01 和 RA02 共用原件及当前披露门。
    private async Task<JsonElement> ReleaseActionView(RsvRequest r,RsvAction a)
    {
        var prepared=(await store.Action(a.Id,"prepare",ct))?.Value<RsvPreparation>();
        var done=(await store.Action(a.Id,"commit",ct))?.Value<RsvEffect>();
        if(prepared!=null)
        {
            await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-operation-read",ct);
            await CheckMembers(prepared.Plan.Pool);
            if(prepared.Plan.Disposition?.Proof.ReleaseActionId!=a.Id ||
                prepared.Plan.Disposition.Proof.ClaimId!=a.ClaimId)throw Hidden();
        }
        if(done!=null)
        {
            if(prepared==null || done.ActionId!=a.Id || done.ReservationId!=a.ReservationId)throw Hidden();
            await RequireStockOriginal(r,done);
        }
        return ReleaseView(r,a,prepared,done);
    }

    private async Task<ReservationStoreV1.Entry> ByReservation(Guid id)=>
        await store.Entries.SingleOrDefaultAsync(x=>x.ReservationId==id && x.Step=="commit" && x.Kind==Create,ct)??throw Hidden();
    private async Task RequireStockOriginal(RsvRequest r,RsvEffect effect)
    {
        var a=(await store.Get(effect.ActionId,"draft",ct)).Value<RsvAction>();
        var p=(await store.Action(a.Id,"prepare",ct)??throw Hidden()).Value<RsvPreparation>();
        if(a.RequestId!=r.Id || effect.Stock.Subject!=a.ClaimId)throw Hidden();
        var source=new ReservationStockV1(db,access,r,a,p,null);
        var receipt=await stock.ReadSourceActionWithinOwnerAsync(access,source,p.Command,ct);
        if(Digest(receipt)!=Digest(effect.Stock))throw Hidden();
    }

    private async Task<JsonElement> Read()
    {
        switch(cmd.Step)
        {
            case "useRead":return await ReadUse();
            case "useLookup":return await LookupUse();
            case "usePrepare":return await PrepareUses(protect:false);
            case "proof":return await ReadProof();
            case "releaseContext":return await ReleaseContext();
            case "restore":
            {
                Fields(Body,"commandKey");
                return await Replay(await store.Find(Id(Body,"commandKey"),ct)??throw Hidden(),true);
            }
            case "source":
            {
                Fields(Body,"sourceRequestRef");
                await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-register",ct);
                var reference=Reference(Body.GetProperty("sourceRequestRef"));
                var e=await Evidence(reference,"source",true,ct);
                var r=new RsvRequest(Guid.NewGuid(),e.Environment,e.Mode,reference,e.Request,e.Scope,e.Grant);
                await Disclose(r);
                var pool=await StockReservationPoolV1.Capture(db,access,e.Request.Dimensions,ct);
                var registered=await db.Database.SqlQuery<decimal>($"""
                    SELECT coalesce(sum(demand_to-demand_from),0) AS "Value" FROM cp6_reservation_v1.entries
                    WHERE tenant_id={db.CurrentTenantId} AND step='commit' AND kind='CREATE_CLAIM'
                      AND grant_id={ReservationStoreV1.Grant(e.Request)} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                    """).SingleAsync(ct);
                return Element(new {reference,e.Request,pool.Version.PoolId,poolRevision=pool.Version.Revision,
                    grant=new {e.Grant.Reference,e.Grant.Granted,registeredClaimQuantity=Text(registered),e.Grant.Revision,coverage=Complete},
                    sourceCurrentRef=e.Current,e.Scope,canRegister=true,reasons=Array.Empty<string>()});
            }
            case "request":
            case "requestLookup":
            {
                var id=cmd.Target;
                if(cmd.Step=="requestLookup")
                {
                    Fields(Body,"producer","reservationRequestId");
                    var producer=String(Body,"producer",64);
                    var sourceId=String(Body,"reservationRequestId",160);
                    id=(await store.Entries.SingleOrDefaultAsync(x=>x.Step=="register" && x.Producer==producer &&
                        x.SourceId==sourceId,ct)??throw Hidden()).Id;
                }
                var r=await store.Request(id,ct);
                await Disclose(r);
                var effect=(await store.Created(r.Id,ct))?.Value<RsvEffect>();
                if(effect!=null)await RequireStockOriginal(r,effect);
                return RequestView(r,effect);
            }
            case "action":
            case "actionLookup":
            {
                var id=cmd.Target;
                if(cmd.Step=="actionLookup")
                {
                    Fields(Body,"clientActionKey","targetRequestId");
                    var hit=await store.Find(Guid.Empty,ct,Id(Body,"clientActionKey"),"draft")??throw Hidden();
                    id=hit.EntryId;
                }
                var (r,a)=await LoadAction(id);
                if(cmd.Step=="actionLookup" && r.Id!=Id(Body,"targetRequestId"))throw Hidden();
                if(a.Kind==Release)return await ReleaseActionView(r,a);
                var prepared=(await store.Action(a.Id,"prepare",ct))?.Value<RsvPreparation>();
                if(prepared!=null)await CheckMembers(prepared.Plan.Pool);
                var done=(await store.Action(a.Id,"commit",ct))?.Value<RsvEffect>();
                if(done!=null)await RequireStockOriginal(r,done);
                var rejected=await store.Action(a.Id,"reject",ct);
                return DraftView(r,a,prepared,done,rejected==null?null:await ReadRejection(rejected));
            }
            case "planRead":
            {
                var row=await store.Get(cmd.Target,"plan",ct);
                var (_,a)=await LoadAction(row.ActionId!.Value);
                var plan=row.Value<RsvPlan>();
                await CheckMembers(plan.Pool);
                return PlanView(a,plan);
            }
            case "reservation":return await Reservation();
            case "recover":
            {
                Fields(Body,"expectedActionRevision","step","reason");
                if(String(Body,"step")!="LOOKUP_ORIGINAL" || !Version(String(Body,"expectedActionRevision")))throw Invalid();
                _=String(Body,"reason",1000);
                var hit=await store.Find(cmd.Key,ct)??throw Hidden();
                if(hit.Target!=cmd.Target || hit.Step is not ("plan" or "prepare" or "commit"))throw Hidden();
                return await Replay(hit,true);
            }
            case "lookup":
            {
                Fields(Body,"identity","commandKey");
                var identity=Parse<RsvIdentity>(Body.GetProperty("identity"));
                var locator=identity.Locator;
                if(locator?.Producer!=Owner || locator.ExecutionKey==null || !locator.ExecutionKey.StartsWith("rsv-action/",StringComparison.Ordinal) ||
                    !Guid.TryParseExact(locator.ExecutionKey[11..],"D",out var id))throw Hidden();
                var (r,a)=await LoadAction(id);
                var prep=(await store.Action(a.Id,"prepare",ct)??throw Hidden()).Value<RsvPreparation>();
                await CheckMembers(prep.Plan.Pool);
                if(prep.Identity!=identity)throw Hidden();
                var key=Body.GetProperty("commandKey");
                if(key.ValueKind!=JsonValueKind.Null)
                {
                    var hit=await store.Find(Id(Body,"commandKey"),ct);
                    if(hit!=null && (hit.ActorId!=access.ActorId || hit.Step!="commit" || hit.Target!=id))throw Hidden();
                }
                if(await store.Action(id,"reject",ct) is {} rejected)
                {
                    var refusal=await ReadRejection(rejected);
                    return Element(new {lookupStatus="FOUND",refusal.Result,observedAt=await Now(ct)});
                }
                var effect=(await store.Action(id,"commit",ct))?.Value<RsvEffect>();
                if(effect==null)return Element(new {lookupStatus="NOT_OBSERVED",identity,commitKnowledge="UNKNOWN",
                    canInferNoEffect=false,observedAt=await Now(ct)});
                await RequireStockOriginal(r,effect);
                return Element(new {lookupStatus="FOUND",result=WithStockCommand(effect.Result,effect.Stock),observedAt=await Now(ct)});
            }
            default:throw Invalid();
        }
    }

    // 对象、来源和库存行已按当前主体核过读权。动作只表示入口资格，具体决定、区间及版本仍由写门复核。
    private async Task<object[]> DispositionActions(RsvRequest r,Guid claim,RsvPosition position,RsvStop[] stops,DateTimeOffset now)
    {
        async Task<bool> Can(string permission)
        {
            try { await access.ActionAsync(OperationsOwnerV1.Stock,permission,ct); return true; }
            catch(OrderPriceCorrectionException e) when(e.Status==403 && e.Message=="ACTION_FORBIDDEN"){return false;}
        }
        var actions=new List<object>();
        void Allow(string action)=>actions.Add(new {action,enabled=true,reasons=Array.Empty<string>()});
        var control=await Can("rsv-demand-control");
        if(control && r.Source.Validity is {Kind:"FINITE",ValidTo:{} end} && now>=end &&
            !stops.Any(s=>s.Kind=="EXPIRY_DISPOSITION"))Allow("EXPIRE");
        if(position.Open.Length==0 || authority is not IReservationDispositionAuthorityV1)return actions.ToArray();
        var plan=await Can("rsv-release-plan");
        if(!control && !plan)return actions.ToArray();
        try
        {
            await ReservationUseGateV1.Inspect(db,access,authority,r,cmd.Target,claim,"capabilities",null,[],false,ct);
        }
        catch(OrderPriceCorrectionException e) when(e.Message is "RESERVATION_NOT_FOUND" or "SOURCE_CURRENT_UNKNOWN")
        {
            return actions.ToArray();
        }
        if(control)Allow("CANCEL");
        if(plan)
        {
            Allow("RELEASE_PLAN");
            if(await Can("rsv-prepare"))Allow("RELEASE_PREPARE");
            if(await Can("rsv-release-commit"))
            {
                Allow("RELEASE_COMMIT");
                if(await Can("rsv-use-close"))Allow("DRAIN");
            }
        }
        return actions.ToArray();
    }

    private async Task<JsonElement> Reservation()
    {
        var entry=await ByReservation(cmd.Target);
        var r=await store.Request(entry.RequestId,ct);
        var e=await Disclose(r);
        var created=entry.Value<RsvEffect>();
        var latest=await store.Latest(r.Id,ct)??throw Hidden();
        await RequireStockOriginal(r,created);
        if(latest.ActionId!=created.ActionId)await RequireStockOriginal(r,latest);
        var claim=latest.Stock.Subject;
        var cut=await StockCommittedCutV1.Capture(db,ct);
        var balance=await StockClaimBalanceV1.Read(db,claim,cut,ct)??throw Hidden();
        var position=await ReservationRangesV1.Position(db,latest,ct);
        var pool=await StockReservationPoolV1.Capture(db,access,r.Source.Dimensions,ct);
        await CheckMembers(pool);
        var bindings=new List<object>();
        var reasons=new HashSet<string>();
        var now=await Now(ct);
        var route=ReservationPlannerV1.CurrentRoute(r.Source,e,e.Route,now);
        var dependencies=new List<RsvDependency>
        {
            new("POOL",pool.Version.PoolId.ToString("D"),pool.Version.Revision,Digest(pool))
        };
        if(route.Reason!=null)reasons.Add(route.Reason);
        if(e.Route is {} policy && Ref(policy.Reference) && Version(policy.SelectorRevision))
            dependencies.Add(ReservationPlannerV1.RouteDependency(r.Source,e,policy,route.Order));
        if(!Valid(r.Source.Validity,now))reasons.Add("REQUEST_EXPIRED");
        if(!e.Active || !e.Complete || !e.KernelExclusive || e.SimulationEligibilityChange || e.SimulationStockReceipt ||
            Digest(e.Request)!=Digest(r.Source))reasons.Add("SOURCE_UNKNOWN");
        var use=new StockRequestedUseV1("ALLOCATE",r.Source.Dimensions.OriginPurposeRef,r.Source.DemandRef,
            r.Source.Dimensions.TechnicalIdentity.RevisionRef);
        if(position.Open.Any(x=>x.Span!=null))await quality.Hold(r,pool,ct);
        foreach(var m in position.Open.Where(x=>x.Span!=null))
        {
            var span=m.Span!;
            var positions=await StockControlRangesV1.Located(db,span,ct);
            var row=pool.Members.SingleOrDefault(x=>positions.ContainsKey(x.RowId))??throw Hidden();
            if(m.Allocation==null && route.Reason==null && !route.Order.Contains(row.WarehouseId) &&
                !(e.Route!.Fallback=="AFTER_INSUFFICIENT" && e.Route.FallbackWarehouses.Contains(row.WarehouseId)
                    && r.Source.WarehouseIds.Contains(row.WarehouseId)))reasons.Add("NO_ROUTE");
            var proof=e.Eligibility.SingleOrDefault(x=>x.Root==span.RootId && x.Row==row.RowId);
            if(row.Blocked || proof==null || !proof.LocationReady)reasons.Add("MASTER_BLOCKED");
            if(!quality.Inspected(span.RootId) && proof?.Quality!="ACCEPTED")reasons.Add("QUALITY_BLOCKED");
            if(proof?.TechnicalUseAllowed!=true || proof.Purpose!=use.PurposeRef)reasons.Add("TECH_USE_BLOCKED");
            var question=new StockAvailabilityQuestionV1(row.RowId,use.Action,use.PurposeRef.Id,use);
            var restrictions=await quality.Current(span.RootId,question,cut,ct);
            if(restrictions.Length!=Enum.GetValues<StockRestrictionKindV1>().Length ||
                !restrictions.Select(c=>c.Kind).ToHashSet().SetEquals(Enum.GetValues<StockRestrictionKindV1>()) ||
                restrictions.Any(c=>c.Cut!=cut || c.Question!=question || !Ref(c.CompleteSource)))reasons.Add("SOURCE_UNKNOWN");
            else if(quality.Inspected(span.RootId) && !dependencies.Any(d=>d.Kind=="ELIGIBILITY" && d.Key==row.RowId.ToString("D")))
                dependencies.Add(new("ELIGIBILITY",row.RowId.ToString("D"),row.Revision,
                    Hash("RSV-CURRENT-RESTRICTIONS-1",restrictions.OrderBy(c=>c.Kind)
                        .Select(c=>new {c.Kind,c.CompleteSource,c.Blocked,c.NativeHead}))));
            if(restrictions.Any(c=>c.Blocked.Any(x=>Overlap(x,span))))reasons.Add("STOCK_RANGE_RESTRICTED");
            var holds=await StockControlRangesV1.Read(db,span,ct,cut);
            if(holds.Any(s=>s.Current.Any(x=>x.State=="HOLD")))reasons.Add("STOCK_RANGE_RESTRICTED");
            bindings.Add(new {bindingId=m.Binding,state=position.Picked.Contains(m)?"PICKED":m.Allocation==null?"RESERVED":"ALLOCATED",allocationId=m.Allocation,
                row.WarehouseId,row.LocationId,row.Dimensions.Lot.LotId,spans=new[]{span},
                place=new ReturnStockPlaceV1("LOCATION",row.WarehouseId,row.LocationId)});
        }
        var revision=position.Revision;
        var stops=await store.Stops(r.Id,ct);
        var fences=await store.Fences(r.Id,ct);
        var uses=await store.Uses(r.Id,ct);
        var pending=stops.Any(s=>position.Open.Any(m=>s.Demand.Any(d=>ReservationRangesV1.Intersects(d,m.Demand))));
        var disposition=pending?"PENDING":!Valid(r.Source.Validity,now) && position.Open.Length>0?"EXPIRED":
            stops.Length>0?"SETTLED":fences.Any(x=>position.Open.Any(m=>x.Demand.Any(d=>ReservationRangesV1.Intersects(d,m.Demand))))?"DRAINING":"NONE";
        if(pending || disposition=="DRAINING")reasons.Add("USE_FENCED");
        return Element(new {reservationId=cmd.Target,requestId=r.Id,reservationKey=$"rsv/{r.Id:D}",claimId=claim,claimRevision=revision,
            r.Source,originalOutcome=created.Result.GetProperty("requestOutcome"),
            amounts=new {granted=Text(balance.Granted),unbacked=Text(balance.Unbacked),openBacked=Text(balance.OpenBacked),
                reservedUnallocated=Text(balance.ReservedUnallocated),allocatedUnpicked=Text(balance.AllocatedUnpicked),
                pickedNotIssued=Text(balance.PickedNotIssued),consumedNet=Text(balance.ConsumedNet),releasedNet=Text(balance.ReleasedNet)},
            bindings,poolVersions=new[]{pool.Version},current=new {validity=route.Unknown || reasons.Contains("SOURCE_UNKNOWN")?"UNKNOWN":
                reasons.Count==0?"VALID":"RESTRICTED",reasonCodes=reasons.ToArray(),evaluatedAction="ALLOCATE",evaluatedAt=now,
                dependencies,
                claimRevision=revision,requiresFinalRecheck=true},allocationTraceRefs=latest.Stock.Kind=="CLAIM_ALLOCATE"?
                    new[]{latest.Stock.Authority}:Array.Empty<FulfilmentRefV1>(),
            downstreamUseCoverage=new {state="UNKNOWN",reasons=new[]{"USE_COVERAGE_UNPROVEN"},registered=uses.Length},
            dispositionState=disposition,openDemand=position.Open,consumedDemand=position.Consumed,
            controls=stops.Select(s=>new {s.Id,s.Kind,s.Revision,s.Demand}),
            useFences=fences.Select(x=>new {x.ActionId,x.Revision,x.Demand}),
            latestStockReceipt=latest.Result.GetProperty("stockResult").GetProperty("result").GetProperty("receipt"),
            allowedActions=await DispositionActions(r,claim,position,stops,now),redactedFields=Array.Empty<string>(),simulation=false});
    }
}
