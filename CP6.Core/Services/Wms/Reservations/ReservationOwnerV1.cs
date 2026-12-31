using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

public sealed class ReservationOwnerV1
{
    private readonly CP6Context db;
    private readonly OperationsOwnerV1 owner;
    private readonly StockMovementService stock;
    private readonly IReservationAuthorityV1? authority;
    private Func<StockIqcUseV1?>? purchase;

    internal ReservationOwnerV1(CP6Context db,OperationsOwnerV1 owner,StockMovementService stock,IReservationAuthorityV1? authority)
        =>(this.db,this.owner,this.stock,this.authority)=(db,owner,stock,authority);

    public static ReservationOwnerV1 ForRequest(CP6Context context,OperationsOwnerV1 owner,StockMovementService stock,
        IServiceProvider services)=>new(context,owner,stock,ReservationAuthorityV1.ForRequest(services))
        { purchase = () => services.GetService<StockIqcUseV1>() };

    public async Task<JsonElement> ExecuteAsync(string operation,Guid target,Guid command,JsonElement body,CancellationToken ct)
    {
        var write=operation is "register" or "draft" or "plan" or "prepare" or "commit" or
            "use" or "useAbsent" or "useProtect" or "outcome" or "drain" or "expire" or "cancel";
        if(write && command==Guid.Empty)throw Invalid("Idempotency-Key");
        if(!owner.Owns(db) || !stock.Owns(db) || db.CurrentTenantId==Guid.Empty)throw Hidden();
        var input=new RsvCommand(command,operation,target,body.Clone());
        try
        {
            var result=await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",write,async (access,t)=>{
                await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-read",t);
                if(operation is "lookup" or "action" or "actionLookup" or "restore" or "recover")
                    await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-operation-read",t);
                if(authority==null)throw write || operation=="source"?Error("SOURCE_UNKNOWN",422):Hidden();
                return await new ReservationSessionV1(db,access,stock,authority,input,t,purchase).Execute(write);
            },ct,stockQualitySnapshot:operation=="reservation" && purchase!=null);
            // 先让外层提交拒绝原件，再按既有 409 合同返回。提交确认丢失仍走原键查询。
            if(operation=="commit" && result.GetProperty("status").GetString()=="REJECTED_FINAL")
                throw new OrderPriceCorrectionException("POOL_STALE",409){Data={["decision"]=result}};
            return result;
        }
        catch(OrderPriceCorrectionException ex) when(ex.Status is 403 or 404 && ex.Message!="APPROVAL_AUTHORITY_INVALID")
        { throw Hidden(); }
        catch(OrderPriceCorrectionException ex) when(!write && ex.GetBaseException() is
            Npgsql.PostgresException { SqlState:Npgsql.PostgresErrorCodes.InsufficientPrivilege })
        { throw Hidden(); }
    }
}

internal sealed partial class ReservationSessionV1
{
    private readonly CP6Context db;
    private readonly OperationsAccessV1 access;
    private readonly StockMovementService stock;
    private readonly IReservationAuthorityV1 authority;
    private readonly RsvCommand cmd;
    private readonly CancellationToken ct;
    private readonly ReservationStoreV1 store;
    private readonly ReservationPurchaseQualityV1 quality;
    private JsonElement Body=>cmd.Body;

    internal ReservationSessionV1(CP6Context db,OperationsAccessV1 access,StockMovementService stock,
        IReservationAuthorityV1 authority,RsvCommand cmd,CancellationToken ct,Func<StockIqcUseV1?>? purchase=null)
    {
        (this.db,this.access,this.stock,this.authority,this.cmd,this.ct)=(db,access,stock,authority,cmd,ct);
        store=new(db,access);
        quality=new(db,access,authority,purchase,cmd.Step);
    }
    private Task<DateTimeOffset> Now(CancellationToken token)=>db.Database.SqlQueryRaw<DateTimeOffset>(
        """SELECT clock_timestamp() AS "Value" """).SingleAsync(token);

    private async Task<RsvEvidence> Evidence(FulfilmentRefV1 reference,string operation,bool write,
        CancellationToken token,RsvRequest? original=null,FulfilmentRefV1? approval=null)
    {
        var e=await authority.ResolveAsync(db,access,reference,operation,approval,write,token);
        if(e==null || !e.Readable || !Ref(reference) || e.Reference!=reference || !ReferenceEquals(db,e.Db) ||
           !ReferenceEquals(e.Transaction,db.Database.CurrentTransaction) || e.Transaction==null ||
           e.Actor!=access.ActorId || e.Tenant!=db.CurrentTenantId || e.Environment==Guid.Empty ||
           e.Mode is not ("DEMO" or "REAL") || e.Request==null ||
           original!=null && (e.Environment!=original.Environment || e.Mode!=original.Mode || e.Scope!=original.Scope ||
               original.Reference!=reference || Digest(e.Request)!=Digest(original.Source)))
            throw Hidden();
        var environment=await db.Database.SqlQueryRaw<Guid?>(
            """SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton""").SingleOrDefaultAsync(token);
        if(environment!=e.Environment)throw Hidden();
        if(write)
        {
            RequireSource(e,await Now(token));
            if(original!=null && e.Grant!=original.Grant)
                throw Error("SOURCE_BINDING_MISMATCH",409);
        }
        return e;
    }
    private async Task<RsvEvidence> Disclose(RsvRequest r)
    {
        var read=await Evidence(r.Reference,"read",false,ct,r);
        access.AtCommit(async t=>{await Evidence(r.Reference,"read",false,t,r);});
        return read;
    }
    private async Task<RsvEvidence> Authorize(RsvRequest r,string permission,FulfilmentRefV1? approval=null)
    {
        await access.ActionAsync(OperationsOwnerV1.Stock,permission,ct);
        var e=await Evidence(r.Reference,cmd.Step,true,ct,r,approval);
        access.AtCommit(async t=>{
            var final=await Evidence(r.Reference,cmd.Step,true,t,r,approval);
            if(final.Current!=e.Current || final.WriterFence!=e.WriterFence)throw Error("SOURCE_CURRENT_UNKNOWN",409);
        });
        return e;
    }
    private async Task<JsonElement> Replay(ReservationStoreV1.Command hit,bool restoring=false)
    {
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-operation-read",ct);
        if(hit.ActorId!=access.ActorId)throw Hidden();
        var entry=hit.Step is "useAbsent" or "useProtect"
            ? await store.Entries.SingleOrDefaultAsync(e=>e.Id==hit.EntryId &&
                (e.Step=="absent" || e.Step=="use" || e.Step=="unknown"),ct)??throw Hidden()
            : hit.Step=="commit"
            ? await store.Entries.SingleOrDefaultAsync(e=>e.Id==hit.EntryId && (e.Step=="commit" || e.Step=="reject"),ct)??throw Hidden()
            : await store.Get(hit.EntryId,hit.Step,ct);
        var request=await store.Request(entry.RequestId,ct);
        await Disclose(request);
        if(hit.Step is "useAbsent" or "useProtect")
        {
            await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-use-register",ct);
            await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-use-close",ct);
            await CheckMembers(await StockReservationPoolV1.Capture(db,access,request.Source.Dimensions,ct));
            if(hit.Step=="useProtect")await DiscloseBatch(entry);
        }
        else if(entry.Step is "use" or "outcome" or "drain" or "expire" or "cancel" || entry.Kind==Release)
        {
            await access.ActionAsync(OperationsOwnerV1.Stock,entry.Step switch {
                "use"=>"rsv-use-register","outcome"=>"rsv-use-close","cancel" or "expire"=>"rsv-demand-control",
                _=>"rsv-release-plan"},ct);
            await CheckMembers(await StockReservationPoolV1.Capture(db,access,request.Source.Dimensions,ct));
        }
        if(entry.Step=="commit")await RequireStockOriginal(request,entry.Value<RsvEffect>());
        if(entry.Step=="draft" && entry.Kind==Release)
            await ReleaseActionView(request,entry.Value<RsvAction>());
        if(entry.Step=="reject")await ReadRejection(entry);
        if(entry.Step is "prepare" or "plan")
        {
            var plan=entry.Step=="prepare"?entry.Value<RsvPreparation>().Plan:entry.Value<RsvPlan>();
            await CheckMembers(plan.Pool);
        }
        var original=await store.Original(hit,restoring?null:cmd,ct);
        if(entry.Step=="commit")original=WithStockCommand(original,entry.Value<RsvEffect>().Stock);
        if(!restoring && cmd.Key!=hit.CommandId)return await store.Record(cmd,request,hit.EntryId,null,original,ct);
        return original;
    }
    private async Task CheckMembers(StockReservationPoolV1 pool)
    {
        var ids=pool.Members.Select(m=>m.RowId).ToArray();
        await StockQuantityControlV1.RequireReadablePools(access,ids,ct);
        access.AtCommit(t=>StockQuantityControlV1.RequireReadablePools(access,ids,t));
    }

    internal static async Task HoldWrites(CP6Context db,CancellationToken ct)
    {
        StockProfileExecutorV1.TrackReservation(db);
        // OperationsOwnerV1 已取得认证、库存及主数据围栏。原登记行和缺行也必须在同一个锁内重读。
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE cp6_reservation_v1.entries,cp6_reservation_v1.commands,
              cp6_reservation_v1.demand_map,cp6_reservation_v1.outbox IN SHARE ROW EXCLUSIVE MODE
            """,ct);
    }

    internal async Task<JsonElement> Execute(bool write)
    {
        if(!write)return await Read();
        await HoldWrites(db,ct);
        var clientName=cmd.Step switch {"register"=>"clientRegistrationKey","draft"=>"clientActionKey","plan"=>"clientPlanKey",_=>null};
        Guid? client=clientName==null?null:Id(Body,clientName);
        if(await store.Find(cmd.Key,ct,client,cmd.Step) is {} hit)return await Replay(hit);
        return cmd.Step switch
        {
            "register"=>await Register(client!.Value),
            "draft"=>await Draft(client!.Value),
            "plan"=>await Plan(client!.Value),
            "prepare"=>await Prepare(),
            "commit"=>await Commit(),
            "use"=>await RegisterUse(),
            "useAbsent"=>await RegisterUse(closeAbsent:true),
            "useProtect"=>await PrepareUses(protect:true),
            "outcome"=>await CloseUse(),
            "drain"=>await Drain(),
            "cancel" or "expire"=>await Stop(),
            _=>throw Invalid()
        };
    }

    private async Task<JsonElement> Register(Guid client)
    {
        Fields(Body,"sourceRequestRef","clientRegistrationKey");
        var reference=Reference(Body.GetProperty("sourceRequestRef"));
        var e=await Evidence(reference,"read",false,ct);
        var s=e.Request;
        var existing=await store.Entries.SingleOrDefaultAsync(x=>x.Step=="register" && x.Producer==s.Producer &&
            x.SourceId==s.ReservationRequestId,ct);
        if(existing!=null)
        {
            var original=existing.Value<RsvRequest>();
            await Disclose(original);
            if(original.Reference!=reference || Digest(original.Source)!=Digest(s))throw Error("REQUEST_CONTENT_CONFLICT",409);
            var outcome=(await store.Created(original.Id,ct))?.Value<RsvEffect>();
            if(outcome!=null)await RequireStockOriginal(original,outcome);
            return await store.Record(cmd,original,original.Id,client,RequestView(original,outcome),ct);
        }
        var request=new RsvRequest(Guid.NewGuid(),e.Environment,e.Mode,reference,s,e.Scope,e.Grant);
        await Authorize(request,"rsv-register");
        await store.Budget(request,ct);
        await store.Add(request,request.Id,"register",request,ct);
        return await store.Record(cmd,request,request.Id,client,RequestView(request,null),ct);
    }

    private async Task<JsonElement> Draft(Guid client)
    {
        var kind=String(Body,"kind");
        if(kind==Release)return await DraftRelease(client);
        if(kind is not (Create or Back or Allocate))throw Invalid("kind");
        if(kind==Create)Fields(Body,"kind","requestId","clientActionKey","reason");
        else Fields(Body,"kind","reservationId","clientActionKey","quantity","reason");
        Guid? reservation=kind==Create?null:Id(Body,"reservationId");
        var created=reservation==null?null:await ByReservation(reservation.Value);
        var r=await store.Request(created?.RequestId??Id(Body,"requestId"),ct);
        await Disclose(r);
        var reason=String(Body,"reason");
        RsvAction? predecessor=null;
        if(kind==Create && await store.CurrentCreation(r.Id,ct) is {} existing)
        {
            var draft=existing.Value<RsvAction>();
            var prepared=(await store.Action(draft.Id,"prepare",ct))?.Value<RsvPreparation>();
            if(prepared!=null)await CheckMembers(prepared.Plan.Pool);
            if(await store.Action(draft.Id,"reject",ct) is {} rejection)
            {
                // 只有新的 RA01 草案请求能推进已拒绝的叶节点。原键在 Execute 中已先回放。
                await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-operation-read",ct);
                await ReadRejection(rejection);
                if(await store.Created(r.Id,ct)!=null)throw ReservationStockV1.Inconsistent();
                predecessor=draft;
            }
            else
            {
                if(draft.Reason!=reason)throw Error("ACTION_CONTENT_CONFLICT",409);
                var result=(await store.Action(draft.Id,"commit",ct))?.Value<RsvEffect>();
                if(result!=null)await RequireStockOriginal(r,result);
                return await store.Record(cmd,r,draft.Id,client,DraftView(r,draft,prepared,result),ct);
            }
        }
        await Authorize(r,kind==Allocate?"rsv-allocate":"rsv-plan");
        var quantity=kind==Create?Qty(r.Source.RequestedBaseQuantity):Qty(String(Body,"quantity"),true);
        var action=new RsvAction(Guid.NewGuid(),r.Id,reservation,predecessor?.ClaimId??created?.Value<RsvEffect>().Stock.Subject??Guid.NewGuid(),
            kind,Text(quantity),reason,access.ActorId,Body,predecessor?.Id);
        await store.Add(r,action.Id,"draft",action,ct,action);
        return await store.Record(cmd,r,action.Id,client,DraftView(r,action,null,null),ct);
    }

    private async Task<(RsvRequest Request,RsvAction Action)> LoadAction(Guid id)
    {
        var a=(await store.Get(id,"draft",ct)).Value<RsvAction>();
        var r=await store.Request(a.RequestId,ct);
        await Disclose(r);
        if(a.Kind==Release)
        {
            await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-release-plan",ct);
            await CheckMembers(await StockReservationPoolV1.Capture(db,access,r.Source.Dimensions,ct));
        }
        return (r,a);
    }
    private async Task<JsonElement> Plan(Guid client)
    {
        var (r,a)=await LoadAction(cmd.Target);
        var input=Parse<RsvPlanInput>(Body);
        if(input.ManualSelection?.Any(x=>x==null || x.RootId==Guid.Empty || Size(x)<=0)==true ||
            input.PolicyRef!=null && !Ref(input.PolicyRef))throw Invalid("manualSelection");
        if(await store.Action(a.Id,"prepare",ct)!=null)throw Error("ACTION_REVISION_STALE",412);
        var id=Guid.NewGuid();
        RsvPlan plan;
        if(a.Kind==Release)
        {
            plan=await BuildRelease(r,a,input,id,ct);
            access.AtCommit(t=>ValidateRelease(r,a,plan,false,t));
        }
        else
        {
            var e=await Authorize(r,"rsv-plan");
            if(a.Kind==Allocate)await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-allocate",ct);
            plan=await ReservationPlannerV1.Build(db,access,authority,r,a,input,id,e,await Now(ct),ct,quality:quality);
            if(quality.Active)access.AtCommit(async t=>{
                var final=await ReservationPlannerV1.Build(db,access,authority,r,a,input,id,
                    await Evidence(r.Reference,"plan",true,t,r),await Now(t),t,quality:quality);
                if(final.PlanRef!=plan.PlanRef || Digest(final.Candidates)!=Digest(plan.Candidates))
                    throw Error("POOL_STALE",409);
            });
        }
        await store.Add(r,id,"plan",plan,ct,a);
        return await store.Record(cmd,r,id,client,PlanView(a,plan),ct);
    }

    private static bool SamePlan(RsvPlan frozen,RsvPlan actual)=>actual.Block==null && actual.PlanRef==frozen.PlanRef &&
        actual.BusinessDigest==frozen.BusinessDigest && Digest(actual.Candidates)==Digest(frozen.Candidates);

    private async Task ValidatePlan(RsvRequest r,RsvAction a,RsvPlan plan,RsvApproval? approval,
        RsvEvidence e,bool staged,CancellationToken token)
    {
        var now=await Now(token);
        RequireApproval(r,a,plan,approval,e,access.ActorId,now);
        if(plan.Block!=null)throw Error(plan.Block);
        var actual=await ReservationPlannerV1.Build(db,access,authority,r,a,plan.Input,plan.PlanRef.Id,e,now,token,staged?plan.Pool:null,quality);
        if(actual.Block!=null)throw Error(actual.Block);
        if(!SamePlan(plan,actual))throw Error("POOL_STALE",409);
    }

    private async Task<JsonElement> Prepare()
    {
        var (r,a)=await LoadAction(cmd.Target);
        Fields(Body,"planRef","expectedActionRevision","manualSelectionApproval","reason");
        var reference=Parse<ReturnStockPlanRefV1>(Body.GetProperty("planRef"));
        var saved=await store.Get(reference.Id,"plan",ct);
        if(saved.ActionId!=a.Id)throw Hidden();
        var plan=saved.Value<RsvPlan>();
        await CheckMembers(plan.Pool);
        if(await store.Action(a.Id,"reject",ct)!=null)throw Error("ACTION_REVISION_STALE",412);
        if(reference!=plan.PlanRef || String(Body,"expectedActionRevision")!="1")throw Error("ACTION_REVISION_STALE",412);
        var reason=String(Body,"reason");
        var raw=Body.GetProperty("manualSelectionApproval");
        var approval=raw.ValueKind==JsonValueKind.Null?null:Parse<RsvApproval>(raw,"manualSelectionApproval");
        if(await store.Action(a.Id,"prepare",ct) is {} existing)
        {
            var value=existing.Value<RsvPreparation>();
            if(value.Plan.PlanRef!=reference || value.Approval!=approval || value.Reason!=reason)
                throw Error("ACTION_CONTENT_CONFLICT",409);
            return await store.Record(cmd,r,existing.Id,null,PreparedView(r,a,value),ct);
        }
        if(a.Kind==Release)
        {
            if(approval!=null)throw Invalid("manualSelectionApproval");
            await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-prepare",ct);
            await ValidateRelease(r,a,plan,false,ct);
            access.AtCommit(t=>ValidateRelease(r,a,plan,false,t));
        }
        else
        {
            var e=await Authorize(r,"rsv-prepare",approval?.ApprovalRef);
            if(a.Kind==Allocate)await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-allocate",ct);
            await ValidatePlan(r,a,plan,approval,e,false,ct);
            access.AtCommit(async t=>await ValidatePlan(r,a,plan,approval,
                await Evidence(r.Reference,"prepare",true,t,r,approval?.ApprovalRef),false,t));
        }
        var prepared=ReservationStockV1.Prepare(db,access,r,a,plan,approval,reason);
        await store.Add(r,prepared.Intent.Id,"prepare",prepared,ct,a);
        return await store.Record(cmd,r,prepared.Intent.Id,null,PreparedView(r,a,prepared),ct);
    }

    private async Task<JsonElement> Commit()
    {
        var (r,a)=await LoadAction(cmd.Target);
        Fields(Body,"intentRef","reason");
        var intent=Parse<ReturnStockPlanRefV1>(Body.GetProperty("intentRef"));
        var entry=await store.Get(intent.Id,"prepare",ct);
        if(entry.ActionId!=a.Id)throw Hidden();
        var p=entry.Value<RsvPreparation>();
        await CheckMembers(p.Plan.Pool);
        if(intent!=p.Intent || p.Reason!=String(Body,"reason"))throw Error("ACTION_CONTENT_CONFLICT",409);
        if(await store.Action(a.Id,"reject",ct) is {} rejected)
        {
            await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-operation-read",ct);
            var refusal=await ReadRejection(rejected);
            return await store.Record(cmd,r,rejected.Id,null,refusal.Result,ct);
        }
        if(await store.Action(a.Id,"commit",ct) is {} complete)
        {
            await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-operation-read",ct);
            var effect=complete.Value<RsvEffect>();
            await RequireStockOriginal(r,effect);
            return await store.Record(cmd,r,complete.Id,null,WithStockCommand(effect.Result,effect.Stock),ct);
        }
        if(p.ApprovalDigest!=(p.Approval==null?null:Hash("RSV-MANUAL-APPROVAL-1",p.Approval)) ||
           p.Intent.Digest!=Hash("STK-FROZEN-INTENT-1",new {definition=p.Definition,stock=p.StockRequest,p.Plan.Pool}))
            throw Error("ACTION_CONTENT_CONFLICT",409);
        await access.ActionAsync(OperationsOwnerV1.Stock,a.Kind switch {
            Allocate=>"rsv-allocate",Release=>"rsv-release-commit",_=>"rsv-commit"},ct);
        async Task Verify(bool staged,CancellationToken token)
        {
            if(a.Kind==Release)
            {
                await ValidateRelease(r,a,p.Plan,staged,token);
                return;
            }
            var current=await Evidence(r.Reference,"commit",true,token,r,p.Approval?.ApprovalRef);
            await ValidatePlan(r,a,p.Plan,p.Approval,current,staged,token);
        }
        var source=new ReservationStockV1(db,access,r,a,p,Verify);
        var cut=source.Cut();
        if(cut.BusinessDigest!=p.Identity.BusinessDigest)throw Error("ACTION_CONTENT_CONFLICT",409);
        if(a.Kind!=Release && p.Plan.Spans.Length!=0)
            await quality.Hold(r,p.Plan.Pool,ct,p,cut);
        if(quality.Batch==null)await StockPostingSourceLedgerV1.Precollect(db,[cut],ct);
        if(await StockPostingSourceLedgerV1.Command(db,p.Command,ct)!=null)
            throw Error("INTEGRITY_RECONCILIATION_REQUIRED",409);
        var prior=await store.Latest(r.Id,ct);
        if(a.Kind==Create)
        {
            if(prior!=null)throw Error("ACTION_CONTENT_CONFLICT",409);
            await store.Budget(r,ct);
            if(await RejectSupersededPool(r,a,p,cut,source) is {} decision)return decision;
        }
        else
        {
            if(prior==null || prior.Stock.Subject!=a.ClaimId)throw ReservationStockV1.Inconsistent();
            await RequireStockOriginal(r,prior);
            await ReservationRangesV1.Position(db,prior,ct);
            await CheckNewUse(a,prior,p.Plan,ct);
        }
        var receipt=await stock.ApplySourceActionWithinOwnerAsync(access,source,p.Identity.Locator,p.StockRequest,p.Command,ct,
            quality.Participant,quality.Batch);
        var applied=ReservationStockV1.Effect(r,a,p,receipt,prior);
        var id=Guid.Parse(applied.Receipt.Id);
        await store.Add(r,id,"commit",applied,ct,a,applied);
        return await store.Record(cmd,r,id,null,applied.Result,ct);
    }
}
