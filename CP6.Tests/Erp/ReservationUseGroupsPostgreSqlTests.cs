using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static object UseLookup(RsvUseInput input) =>
        new {input.Producer,input.ReservationId,input.ClaimId,input.UseRequestKey};

    [CurrentPermissionPostgresFact]
    public async Task WP1056_original_use_key_recovers_lost_commit_only_under_current_disclosure()
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var c=await ReleaseSetup(h,allocate:true);
        var use=await c.Intent();
        var key=Guid.NewGuid();
        var f=c.F;
        var query=UseLookup(use);
        Assert.Equal("UNKNOWN",(await f.Call("useLookup",query)).GetProperty("state").GetString());
        fault.Armed=true;
        await RsvError("OPERATIONS_OUTCOME_UNKNOWN",()=>f.Call("use",use,command:key));
        var original=await f.Call("restore",new {commandKey=key});
        var found=await f.Call("useLookup",query);
        Assert.Equal("FOUND",found.GetProperty("state").GetString());
        Assert.Equal(original.GetRawText(),found.GetProperty("use").GetRawText());
        await RsvError("UNKNOWN_FIELD",()=>f.Call("use",new {request=use,stage=true}));
        c.F.Authority.Readable=false;
        await RsvError("RESERVATION_NOT_FOUND",()=>f.Call("useLookup",query));
        await RsvError("RESERVATION_NOT_FOUND",()=>f.Call("useLookup",UseLookup(use with {UseRequestKey="missing"})));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_forward_preserves_each_original_and_separates_unique_slots()
    {
        var name=await server.CreateIsolatedDatabaseAsync("20261220221500_TechnicalReleaseDeliveryV1");
        await using var h=await SeedForDatabase(name);
        var db=h.Db;
        var c=await ReleaseSetup(h,allocate:true);
        var input=await c.Intent();
        var id=Guid.NewGuid();
        var old=new RsvUse(id,SimulatedDisposition.Reference(Owner,id.ToString("D")),input,[new("0","30")]);
        var fact=c.Source.Close(input);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_reservation_v1.entries
              (tenant_id,id,request_id,action_id,environment_id,actor_id,mode,step,reservation_id,claim_id,
               producer,source_id,revision,body)
            VALUES ({h.Tenant},{id},{c.Request},{id},{ScopeEnvironment},{h.User},'DEMO','use',{c.Reservation},{c.Claim},
                {input.Producer},{input.ExecutionIdentity.Id},1,{RmaFormalStoreV1.Encode(old)}),
               ({h.Tenant},{Guid.NewGuid()},{c.Request},{id},{ScopeEnvironment},{h.User},'DEMO','outcome',
                {c.Reservation},{c.Claim},NULL,NULL,2,{RmaFormalStoreV1.Encode(fact)})
            """);
        Task<string[]> Originals()=>db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(to_jsonb(e)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_reservation_v1.entries e WHERE tenant_id={h.Tenant} AND step<>'useSlot'
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(c)::text,'UTF8')),'hex')
            FROM cp6_reservation_v1.commands c WHERE tenant_id={h.Tenant}
            UNION ALL SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex')
            FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant}
            """).Order().ToArrayAsync();
        Task<string> Acl()=>db.Database.SqlQueryRaw<string>("""
            SELECT coalesce(relacl::text,'') AS "Value" FROM pg_class WHERE oid='cp6_reservation_v1.entries'::regclass
            """).SingleAsync();
        var before=await Originals();
        var acl=await Acl();
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before,await Originals());
        Assert.Equal(acl,await Acl());
        var f=c.F;
        var found=(await f.Call("useLookup",UseLookup(input))).GetProperty("use");
        Assert.Equal(id,found.GetProperty("useId").GetGuid());
        Assert.Equal("CLOSED_NO_EXECUTION",found.GetProperty("state").GetString());
        Assert.Equal(found.GetRawText(),(await f.Call("use",input)).GetRawText());
        Assert.Equal(found.GetRawText(),(await f.Call("useRead",id:id)).GetRawText());
        async Task Insert(string step,Guid claim)=>await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_reservation_v1.entries
              (tenant_id,id,request_id,action_id,environment_id,actor_id,mode,step,kind,reservation_id,
               claim_id,producer,source_id,revision,body)
            VALUES ({h.Tenant},{Guid.NewGuid()},{c.Request},{Guid.NewGuid()},{ScopeEnvironment},{h.User},'DEMO',
              {step},'RELEASE_CLAIM',{c.Reservation},{claim},{input.Producer},{input.ExecutionIdentity.Id},1,{RmaFormalStoreV1.Encode(old)})
            """);
        await Insert("use",Guid.NewGuid());
        foreach(var step in new[]{"use","absent","draft","cancel"})
        {
            if(step is "draft" or "cancel")await Insert(step,Guid.NewGuid());
            var error=await Assert.ThrowsAsync<Npgsql.PostgresException>(()=>Insert(step,c.Claim));
            Assert.Equal("23505",error.SqlState);
        }
    }

    // 仅替代外部专业来源。签发选择、声明当前性及处置，两个 Claim 和 Stock 写入均走原 Owner。
    private sealed class SimulatedMoveSource(ReleaseCase a,ReleaseCase b) : IReservationDispositionAuthorityV1
    {
        internal RsvUseStage? Stage;
        internal Func<CP6Context,string,Guid,Task>? Inspecting;
        internal Guid? RestrictedReader;
        // 单占用移动的两个位置指向同一份原件。不同原件使用同一 Claim 仍须报错。
        internal readonly Dictionary<Guid,SimulatedDisposition> Sources=ReferenceEquals(a,b)
            ? new(){{a.Claim,a.Source}} : new(){{a.Claim,a.Source},{b.Claim,b.Source}};
        internal SimulatedDisposition For(Guid claim)=>Sources[claim];
        public async Task<RsvEvidence?> ResolveAsync(CP6Context db,OperationsAccessV1 actor,FulfilmentRefV1 source,
            string operation,FulfilmentRefV1? approval,bool forUpdate,CancellationToken ct)
        {
            var value=await a.Source.ResolveAsync(db,actor,source,operation,approval,forUpdate,ct);
            return actor.ActorId==RestrictedReader && value?.Request.ReservationRequestId=="R1"
                ?value with {Readable=false}:value;
        }
        public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db,OperationsAccessV1 reader,
            StockAvailabilityQuestionV1 question,StockCommittedCutV1 cut,CancellationToken ct)=>
            a.Source.ReadAsync(db,reader,question,cut,ct);
        public async Task<RsvInspection?> InspectAsync(CP6Context db,OperationsAccessV1 actor,RsvRequest request,
            Guid reservation,Guid claim,string operation,FulfilmentRefV1? decision,RsvUseInput[] uses,bool write,CancellationToken ct)
        {
            if(Inspecting!=null)await Inspecting(db,operation,claim);
            var value=await For(claim).InspectAsync(db,actor,request,reservation,claim,operation,decision,uses,write,ct);
            return value==null?null:value with {Stage=Stage};
        }
    }

    private sealed record MoveCase(ReleaseCase A,ReleaseCase B,SimulatedMoveSource Source,RsvUseInput[] Inputs,
        SimulatedQuantitySource Quantity,ReturnStockPlanRefV1 Plan)
    {
        internal Wp1007Fixture At(CP6Context db)
        {
            var h=A.F.H with {Db=db};
            var owner=FormalRmaAuthority(h);
            return A.F with {H=h,Owner=new(db,owner,new StockMovementService(db,new WmsSequenceService(db),owner:owner),Source)};
        }
        internal Task<ReturnStockResponseV1> Post(CP6Context db)
        {
            var owner=FormalRmaAuthority(A.F.H with {Db=db});
            var stock=new StockMovementService(db,new WmsSequenceService(db),owner:owner);
            return owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,(access,t)=>
                stock.PostSourceWithinOwnerAsync(access,new DownstreamSource(Quantity,Source),Plan,Plan.Id,t),default);
        }
        internal object Batch(params JsonElement[] uses)=>new {Inputs[0].ExecutionIdentity,
            uses=uses.Select(u=>new {useId=u.GetProperty("useId").GetGuid(),expectedUseRevision="1"}).ToArray()};
        internal async Task<JsonElement[]> Register()
        {
            var f=At(A.F.H.Db);
            return [await f.Call("use",Inputs[0]),await f.Call("use",Inputs[1])];
        }
    }

    // free 为第二库位末端未被预留的数量。它随最后一段一起搬运，不属于任何预留。
    private async Task<MoveCase> GroupSetup(Harness h,string kind="MOVE",bool convert=false,bool single=false,decimal free=0,
        bool reverseLines=false,bool registeredTransfer=false,StockPostingPlaceAuthorityV1? target=null)
    {
        var a=await ReleaseSetup(h,allocate:true,first:"4",second:Text(11+free),total:"10");
        var f=a.F;
        f.Authority.RequestNo="R-next";
        f.Authority.Start=10;
        f.Authority.Quantity="5";
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        var created=await f.Run(request);
        var reservation=created.GetProperty("reservationId").GetGuid();
        var claim=created.GetProperty("requestOutcome").GetProperty("claimId").GetGuid();
        await f.Run(reservation,Allocate,"1","5");
        var b=new ReleaseCase(f,new(f.Authority,reservation,claim),request,reservation,claim);
        var source=new SimulatedMoveSource(a,b);
        var quantity=registeredTransfer?new SimulatedQuantitySource {Producer="TRANSFER"}:new SimulatedQuantitySource();
        var producer=quantity.Producer;
        var first=await a.Intent("MOVE",producer);
        var second=b.Source.Sign((await b.Intent("MOVE",producer)) with {ExecutionIdentity=first.ExecutionIdentity});
        Assert.Equal(new[]{4m,6m},first.Legs.Select(l=>Qty(l.Quantity)).Order());
        Assert.Equal(5m,Qty(Assert.Single(second.Legs).Quantity));
        var inputs=single?new[]{first}:new[]{first,second};
        var domain=await FormalRmaAuthority(h).ExecuteAsync(OperationsOwnerV1.Stock,"query",false,(actor,t)=>
            StockReservationPoolV1.Capture(h.Db,actor,f.Authority.Source.Dimensions,t),default);
        var execution=first.ExecutionIdentity.Id;
        FulfilmentRefV1 Ref(string name)=>SimulatedDisposition.Reference(producer,execution+"/"+name);
        var wire=new ReturnStockWireSourceV1(producer,"APPROVED",execution,"1",execution,"1");
        var use=new ReturnStockUseV1("MOVE",domain.Domain.OriginPurposeRef,null,null);
        var parts=new List<ReturnStockPartV1>();
        var lines=new List<object>();
        var facts=new List<StockPostingLineAuthorityV1>();
        var conversions=new Dictionary<FulfilmentRefV1,StockPostingConversionV1>();
        foreach(var input in inputs)
        foreach(var leg in input.Legs)
        {
            var spare=input==second?free:0;
            var moved=spare==0?leg.Spans:[leg.Spans[0] with {To=Text(Qty(leg.Spans[0].To)+spare)}];
            var amount=Text(Qty(leg.Quantity)+spare);
            var from=domain.Members.Single(row=>row.Roots.Contains(leg.Spans[0].RootId));
            var to=domain.Members.Single(row=>row.RowId!=from.RowId && f.Rows.Contains(row.RowId));
            var pool=await h.Db.Stocks.AsNoTracking().SingleAsync(x=>x.Id==from.RowId);
            var d=from.Dimensions;
            var unit=d.BaseUomRef;
            var lineKey="move-"+lines.Count;
            var allowance=Ref("allowance/"+lineKey);
            var inputUnit=convert?new ReturnStockCodeV1("PACK","1"):unit;
            var quantityIn=convert?Text(Qty(amount)/2):amount;
            var conversion=convert?Ref("pack"):null;
            if(conversion!=null)conversions[conversion]=new(inputUnit,unit,2,1);
            var destination=kind=="MOVE"?(object)new ReturnStockPlaceV1("LOCATION",target?.Warehouse??to.WarehouseId,target?.Location??to.LocationId):
                new {kind="TRANSIT",transitAccountRef=Ref("transit")};
            var line=new {clientLineKey=lineKey,inputQuantity=quantityIn,sourceUse=new ReturnStockSourceUseV1(wire,allowance,inputUnit,conversion),
                sourcePlace=new ReturnStockPlaceV1("LOCATION",from.WarehouseId,from.LocationId),destination,spans=moved,
                retainedClaimIds=new[]{input.ClaimId}};
            lines.Add(line);
            parts.Add(new(lineKey,wire,new(producer,execution+"/"+lineKey,"MOVE"),quantityIn,inputUnit,
                amount,unit,allowance,StockPostingBusinessV1.Line(line)));
            var places=new List<StockPostingPlaceAuthorityV1>{new(from.WarehouseId,from.LocationId,d.SiteId,Ref("site"))};
            if(kind=="MOVE")places.Add(target??new(to.WarehouseId,to.LocationId,d.SiteId,Ref("site")));
            facts.Add(new(lineKey,d,pool.ProductCd,pool.LotNo,pool.OwnerCd,allowance,unit,amount,use,Ref("purpose"),Ref("quality"),
                "RELEASED",null,null,[new(input.ClaimId,leg.BindingId,input.ExpectedClaimRevision,leg.Spans,"ALLOCATED")],places.ToArray()));
        }
        if(reverseLines) { lines.Reverse(); parts.Reverse(); facts.Reverse(); }
        var manifest=new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1",wire,kind,use.Action,DateTimeOffset.UnixEpoch,
            parts.ToArray(),first.SourceDecisionRef,f.Authority.Scope);
        var posting=new ReturnStockPlanRequestV1(wire,Ref("manifest") with {Digest=RmaFormalStoreV1.Digest(manifest)},
            manifest.OccurredAt,use,domain.Members.Where(x=>f.Rows.Contains(x.RowId)).Select(x=>new ReturnStockPoolVersionV1(x.RowId,x.Revision)).ToArray(),
            Element(new {kind,lines}),"隔离模拟的多笔预留移库");
        var plan=new ReturnStockPlanRefV1(Guid.NewGuid(),"1",RmaFormalStoreV1.Digest(posting));
        quantity.Plans.Add(plan.Id,new(new(h.Tenant,h.User,ScopeEnvironment,"DEMO",null!,
            registeredTransfer?await BirthSandbox(f):Guid.NewGuid()),plan,
            new(producer,execution),manifest,posting,first.SourceDecisionRef,
            facts.ToArray(),conversions));
        source.Stage=new(kind,StockPostingLegsV1.Plan(manifest,posting,conversions),inputs);
        return new(a,b,source,inputs,quantity,plan);
    }

    private static void SourceUnknown(MoveCase c)
    {
        foreach(var input in c.Inputs)
        {
            var facts=c.Source.For(input.ClaimId).Facts;
            facts[input.UseRequestKey]=facts[input.UseRequestKey] with {State="EXECUTION_UNKNOWN"};
        }
    }

    private static async Task<JsonElement> ReportMove(Wp1007Fixture f,JsonElement view,RsvUseFact fact,string revision="2")=>
        await f.Call("outcome",new {expectedUseRevision=revision,fact.SourceReceipt,fact.StockReceipt,outcome=fact.State},
            view.GetProperty("useId").GetGuid());

    [CurrentPermissionPostgresFact]
    public async Task WP1056_two_claim_move_protects_all_legs_and_recovers_metadata_after_restart()
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var c=await GroupSetup(h,convert:true);
        var f=c.At(h.Db);
        var views=await c.Register();
        Assert.Equal(2,views[0].GetProperty("legs").GetArrayLength());
        Assert.NotEqual(views[0].GetProperty("useId"),views[1].GetProperty("useId"));
        c.Source.Stage=c.Source.Stage! with {Claims=c.Inputs.Reverse().ToArray()};
        foreach(var i in new[]{1,0})
            Assert.Equal(views[i].GetRawText(),(await f.Call("use",c.Inputs[i])).GetRawText());
        await f.AssertStock(15);
        await RsvError("USE_PROTECTION_REQUIRED",()=>c.Post(h.Db));
        var request=c.Batch(views[1],views[0]);
        var ready=await f.Call("usePrepare",request);
        Assert.Equal("READY",ready.GetProperty("state").GetString());
        var key=Guid.NewGuid();
        fault.Armed=true;
        await RsvError("OPERATIONS_OUTCOME_UNKNOWN",()=>f.Call("useProtect",request,command:key));
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var other=c.At(peer);
        var recovered=await other.Call("restore",new {commandKey=key});
        Assert.Equal(ready.GetProperty("groupDigest").GetString(),recovered.GetProperty("groupDigest").GetString());
        foreach(var u in views)
        {
            var current=await other.Call("useRead",id:u.GetProperty("useId").GetGuid());
            Assert.Equal("2",current.GetProperty("useRevision").GetString());
            Assert.Equal("EXECUTION_UNKNOWN",current.GetProperty("state").GetString());
        }
        SourceUnknown(c);
        var receipt=await c.Post(peer);
        Assert.Equal("SUCCEEDED",receipt.Status);
        var stored=await peer.Database.SqlQuery<string>($"""
            SELECT convert_from(original_intent,'UTF8')::jsonb->>'reservationGroupDigest' AS "Value"
            FROM cp6_stock_posting_v1.results WHERE tenant_id={h.Tenant} AND terminal_id={receipt.OperationId}
            """).SingleAsync();
        Assert.Equal(ready.GetProperty("groupDigest").GetString(),stored);
        Assert.Equal(6,receipt.Result!.RelatedMovementIds.Length);
        var amounts=await peer.StockTransactions.AsNoTracking().Where(x=>x.RelatedNo==receipt.OperationId.ToString("D"))
            .Select(x=>x.Qty).ToArrayAsync();
        Assert.Equal(6,amounts.Length);
        Assert.Equal(0m,amounts.Sum());
        Assert.Equal(15m,amounts.Where(x=>x>0).Sum());
        await other.AssertStock(15);
        var a=c.Source.For(c.A.Claim).Close(c.Inputs[0],receipt.OperationId);
        await RsvError("SCHEMA_INVALID",()=>ReportMove(other,views[0],a,"1"));
        var first=await ReportMove(other,views[0],a);
        Assert.Equal("3",first.GetProperty("useRevision").GetString());
        Assert.Equal(first.GetRawText(),(await ReportMove(other,views[0],a)).GetRawText());
        var selected=new RsvSelection("BACKED",Text(4),c.Inputs[0].Legs.Single(l=>Qty(l.Quantity)==4).Spans,null);
        var release=c.A with {F=other};
        var action=await release.Draft(selected);
        await release.Drain(action);
        Assert.False((await other.Call("proof",id:action)).GetProperty("complete").GetBoolean());
        await RsvError("USE_OUTCOME_UNKNOWN",()=>other.Plan(action,"2"));
        var b=c.B.Source.Close(c.Inputs[1],receipt.OperationId,disposition:false);
        await ReportMove(other,views[1],b);
        Assert.False((await other.Call("proof",id:action)).GetProperty("complete").GetBoolean());
        c.B.Source.Close(c.Inputs[1],receipt.OperationId);
        Assert.True((await other.Call("proof",id:action)).GetProperty("complete").GetBoolean());
        Assert.Equal(1,c.Quantity.Decisions);
        Assert.Equal(6,await peer.StockTransactions.CountAsync(x=>x.RelatedNo==receipt.OperationId.ToString("D")));
        Assert.Equal(Text(10),(await release.View()).GetProperty("amounts").GetProperty("openBacked").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_dispatch_keeps_open_backed_while_in_transit()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h,"TRANSIT_DISPATCH");
        var f=c.At(h.Db);
        var views=await c.Register();
        await f.Call("useProtect",c.Batch(views));
        SourceUnknown(c);
        var receipt=await c.Post(h.Db);
        Assert.Equal("SUCCEEDED",receipt.Status);
        var cut=await StockCommittedCutV1.Capture(h.Db,default);
        foreach(var member in new[]{c.A,c.B})
        {
            var balance=await StockClaimBalanceV1.Read(h.Db,member.Claim,cut,default);
            Assert.Equal(member==c.A?10m:5m,balance!.OpenBacked);
            Assert.Equal(balance.Granted,balance.OpenBacked);
        }
        Assert.Equal(0m,await h.Db.Stocks.Where(x=>f.Rows.Contains(x.Id)).SumAsync(x=>x.PhysicalQty));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_missing_or_changed_claim_and_second_failure_roll_back_entire_protection()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var f=c.At(h.Db);
        var input=c.Inputs[0];
        var first=await f.Call("use",input);
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("usePrepare",c.Batch(first)));
        await RsvError("USE_IDENTITY_CONFLICT",()=>f.Call("use",input with {Legs=[input.Legs[0]]}));
        await RsvError("USE_IDENTITY_CONFLICT",()=>f.Call("use",input with {SourceDecisionRef=input.SourceDecisionRef with {Version="2"}}));
        await RsvError("USE_IDENTITY_CONFLICT",()=>f.Call("use",c.Inputs[1] with {UseRequestKey=input.UseRequestKey}));
        await RsvError("USE_IDENTITY_CONFLICT",()=>f.Call("use",input with {ExecutionIdentity=input.ExecutionIdentity with {Id="alias"}}));
        var second=await f.Call("use",c.Inputs[1]);
        var body=c.Batch(first,second);
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("useProtect",c.Batch(first,first)));
        var current=c.Source.Stage!;
        c.Source.Stage=current with {Claims=[input]};
        await RsvError("USE_IDENTITY_CONFLICT",()=>f.Call("useProtect",body));
        c.Source.Stage=current with {Claims=[input,c.Inputs[1] with {Legs=[input.Legs[0]]}]};
        await RsvError("USE_IDENTITY_CONFLICT",()=>f.Call("usePrepare",body));
        c.Source.Stage=current;
        var order=c.Inputs.OrderBy(x=>x.ClaimId).ToArray();
        var last=c.Source.For(order[1].ClaimId);
        last.Authorized=false;
        await RsvError("RESERVATION_NOT_FOUND",()=>f.Call("useProtect",body));
        last.Authorized=true;
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant} AND step='unknown'
            """).SingleAsync());
        var attempts=0;
        c.Source.Inspecting=async (db,op,claim)=>{
            if(op=="useProtect" && claim==order[1].ClaimId && ++attempts==1)
                await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE serialization_failure; END $$");
        };
        await f.Call("useProtect",body);
        Assert.True(attempts>=3);
        await RsvError("USE_REVISION_STALE",()=>f.Call("useProtect",body));
        await RsvError("USE_ADMISSION_UNKNOWN",()=>c.Post(h.Db));
        SourceUnknown(c);
        var original=c.Quantity.Plans[c.Plan.Id];
        var bad=original.Authority with {Version="2"};
        var manifest=original.Manifest with {AuthorityRef=bad};
        var request=original.Request with {ExecutionManifestRef=original.Request.ExecutionManifestRef with {Digest=RmaFormalStoreV1.Digest(manifest)}};
        var plan=c.Plan with {Digest=RmaFormalStoreV1.Digest(request)};
        c.Quantity.Plans[c.Plan.Id]=original with {Intent=plan,Authority=bad,Manifest=manifest,Request=request};
        await RsvError("USE_IDENTITY_CONFLICT",()=>(c with {Plan=plan}).Post(h.Db));
        c.Quantity.Plans[c.Plan.Id]=original with {Lines=original.Lines.Select(x=>x with {
            Claims=x.Claims.Select(y=>y with {Revision="9"}).ToArray()}).ToArray()};
        await RsvError("USE_IDENTITY_CONFLICT",()=>c.Post(h.Db));
        c.Quantity.Plans[c.Plan.Id]=original;
        var calls=0;
        c.Source.Inspecting=(_,op,claim)=>{
            if(op=="usePosting" && claim==order[1].ClaimId && ++calls==2)last.Authorized=false;
            return Task.CompletedTask;
        };
        await RsvError("RESERVATION_NOT_FOUND",()=>c.Post(h.Db));
        Assert.Equal(2,calls);
        await f.AssertStock(15);
        Assert.Equal(0,await h.Db.StockTransactions.CountAsync(x=>x.TxnType==CP6.Entity.DomainModels.Wms.WmsTxnType.MOVE));
        // 另一租户有自己的有效主体和库存读写权限，跨租户时必须在业务门拒绝。
        await using var foreign=await Seed();
        var other=await ReleaseSetup(foreign,allocate:true);
        await RsvError("RESERVATION_NOT_FOUND",()=>other.F.Call("useLookup",UseLookup(input)));
        await RsvError("RESERVATION_NOT_FOUND",()=>other.F.Call("use",input));
        var owner=FormalRmaAuthority(foreign);
        var stock=new StockMovementService(foreign.Db,new WmsSequenceService(foreign.Db),owner:owner);
        await RsvError("SOURCE_BINDING_MISMATCH",()=>owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,(actor,t)=>
            stock.PostSourceWithinOwnerAsync(actor,new DownstreamSource(c.Quantity,c.Source),c.Plan,c.Plan.Id,t),default));
        await other.F.AssertStock(30);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_unknown_needs_committed_seal_and_all_aliases_before_no_execution()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var f=c.At(h.Db);
        var views=await c.Register();
        await f.Call("useProtect",c.Batch(views));
        SourceUnknown(c);
        var input=c.Inputs[0];
        var closure=c.A.Source.Close(input);
        await RsvError("USE_OUTCOME_UNKNOWN",()=>ReportMove(f,views[0],closure));
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        var decision=SimulatedDisposition.Reference(c.Quantity.Producer,"closure/"+c.Plan.Id.ToString("D"));
        await EngineeringAction(h,"wms-stock","operation.seal");
        var closed=await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,(actor,t)=>
            stock.SealSourceWithinOwnerAsync(actor,new DownstreamSource(c.Quantity,c.Source),c.Plan,c.Plan.Id,decision,t),default);
        Assert.Equal("SEALED_NO_EFFECT",closed.Status);
        c.A.Source.Facts[input.UseRequestKey]=closure with {AllAliasesClosed=false};
        await RsvError("USE_OUTCOME_UNKNOWN",()=>ReportMove(f,views[0],closure));
        c.A.Source.Facts[input.UseRequestKey]=closure with {State="NOT_OBSERVED"};
        await RsvError("USE_OUTCOME_UNKNOWN",()=>ReportMove(f,views[0],closure));
        c.A.Source.Facts[input.UseRequestKey]=closure;
        foreach(var i in new[]{1,0})
        {
            var confirmed=c.Source.For(c.Inputs[i].ClaimId).Close(c.Inputs[i]);
            Assert.Equal("CLOSED_NO_EXECUTION",(await ReportMove(f,views[i],confirmed)).GetProperty("state").GetString());
        }
        await RsvError("OPERATION_SEALED_NO_EFFECT",()=>c.Post(h.Db));
        await f.AssertStock(15);
    }

    private async Task WaitForUseBlock(CP6Context holder,Guid tenant,Task waiter)
    {
        await using var observer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=tenant});
        var pid=((Npgsql.NpgsqlConnection)holder.Database.GetDbConnection()).ProcessID;
        var until=DateTime.UtcNow.AddSeconds(8);
        while(!waiter.IsCompleted && DateTime.UtcNow<until)
        {
            if(await observer.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM pg_stat_activity WHERE datname=current_database()
                  AND {pid}=ANY(pg_blocking_pids(pid))) AS "Value"
                """).SingleAsync())return;
            await Task.Delay(25);
        }
        Assert.Fail("第二连接未进入本次登记或围栏锁的等待队列。");
    }

    [CurrentPermissionPostgresFact]
    public Task WP1056_registration_first_no_absence_tombstone()=>RegistrationRace(false);
    [CurrentPermissionPostgresFact]
    public Task WP1056_close_first_permanent_tombstone_rejects_late_alias()=>RegistrationRace(true);

    private async Task RegistrationRace(bool closeFirst)
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var f=c.At(h.Db);
        var input=c.Inputs[0];
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var other=c.At(peer);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        c.Source.Inspecting=async (db,_,_)=>{
            if(db==h.Db && entered.TrySetResult())await resume.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };
        var first=f.Call(closeFirst?"useAbsent":"use",input);
        await Task.WhenAny(first,entered.Task).WaitAsync(TimeSpan.FromSeconds(30));
        if(first.IsCompleted)await first;
        var second=other.Call(closeFirst?"use":"useAbsent",input);
        try {await WaitForUseBlock(h.Db,h.Tenant,second);}
        finally {resume.TrySetResult();}
        var won=await first;
        if(closeFirst)await RsvError("USE_REGISTRATION_CLOSED",()=>second);
        else Assert.Equal(won.GetRawText(),(await second).GetProperty("use").GetRawText());
        await using var fresh=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var after=c.At(fresh);
        var observed=await after.Call("useLookup",UseLookup(input));
        Assert.Equal(closeFirst?"CLOSED_NEVER_REGISTERED":"FOUND",observed.GetProperty("state").GetString());
        Assert.Equal(observed.GetRawText(),(await after.Call("useAbsent",input)).GetRawText());
        await RsvError("USE_IDENTITY_CONFLICT",()=>after.Call("use",input with {UseRequestKey="another-key"}));
        await RsvError("USE_IDENTITY_CONFLICT",()=>after.Call("use",input with {ExecutionIdentity=input.ExecutionIdentity with {Id="other"}}));
        Assert.Equal(1,await fresh.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant}
              AND step IN ('use','absent') AND claim_id={input.ClaimId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_fence_wins_concurrent_send_unknown_blocks_release()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var f=c.At(h.Db);
        var views=await c.Register();
        await f.Call("useProtect",c.Batch(views));
        SourceUnknown(c);
        var selection=new RsvSelection("BACKED",Text(4),c.Inputs[0].Legs.Single(x=>Qty(x.Quantity)==4).Spans,null);
        var release=c.A with {F=f};
        var action=await release.Draft(selection);
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        c.Source.Inspecting=async (_,op,_)=>{
            if(op=="drain" && entered.TrySetResult())await resume.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };
        var drain=release.Drain(action);
        await Task.WhenAny(entered.Task,drain).WaitAsync(TimeSpan.FromSeconds(30));
        if(drain.IsCompleted)await drain;
        var send=c.Post(peer);
        try {await WaitForUseBlock(h.Db,h.Tenant,send);}
        finally {resume.TrySetResult();}
        Assert.Equal("UNKNOWN",(await drain).GetProperty("coverage").GetProperty("state").GetString());
        await RsvError("USE_FENCED",()=>send);
        await RsvError("USE_OUTCOME_UNKNOWN",()=>f.Plan(action,"2"));
        await f.AssertStock(15);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_staged_protection_cannot_admit_posting_even_after_savepoint_release()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var views=await c.Register();
        var body=Element(c.Batch(views));
        var auth=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:auth);
        await using var observer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        Task<int> Outside()=>observer.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant} AND step='unknown'
            """).SingleAsync();
        foreach(var rollback in new[]{true,false})
        {
            var key=Guid.NewGuid();
            async Task Attempt()=>await auth.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,async (actor,t)=>{
                await actor.ActionAsync(OperationsOwnerV1.Stock,"rsv-read",t);
                var tx=h.Db.Database.CurrentTransaction!;
                var store=new ReservationStoreV1(h.Db,actor);
                await tx.CreateSavepointAsync("pending_uses",t);
                var session=new ReservationSessionV1(h.Db,actor,stock,c.Source,new(key,"useProtect",Guid.Empty,body),t);
                await session.Execute(true);
                async Task Unseen()
                {
                    Assert.Null(await store.Find(key,t));
                    foreach(var view in views)Assert.Null(await store.Protection(view.GetProperty("useId").GetGuid(),t));
                    Assert.Equal(0,await Outside());
                    await RsvError("USE_PROTECTION_REQUIRED",()=>stock.PostSourceWithinOwnerAsync(actor,
                        new DownstreamSource(c.Quantity,c.Source),c.Plan,c.Plan.Id,t));
                }
                await Unseen();
                if(rollback)await tx.RollbackToSavepointAsync("pending_uses",t);
                else await tx.ReleaseSavepointAsync("pending_uses",t);
                await Unseen();
                if(!rollback)throw new OrderPriceCorrectionException("EXTERNAL_ROLLBACK",409);
                return true;
            },default);
            await RsvError(rollback?"SOURCE_MAPPING_INCONSISTENT":"EXTERNAL_ROLLBACK",Attempt);
            Assert.Equal(0,await Outside());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_original_key_http_disclosure_shape_and_reference_validation()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var f=c.At(h.Db);
        var input=c.Inputs[0];
        var original=await f.Call("use",input);
        var auth=FormalRmaAuthority(h);
        await using var services=new ServiceCollection().AddSingleton(h.Db).AddSingleton(auth)
            .AddSingleton(new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:auth))
            .AddSingleton<IReservationAuthorityV1>(c.Source).BuildServiceProvider();
        var api=new OutboundRoutingController(new OutboundRoutingService(h.Db))
            {ControllerContext=new(){HttpContext=new DefaultHttpContext{RequestServices=services}}};
        Task<IActionResult> Query(RsvUseInput item)=>api.UseRegistrationControl(Element(new {mode="LOOKUP",request=UseLookup(item)}),default);
        var found=Assert.IsType<JsonElement>(Assert.IsType<OkObjectResult>(await Query(input)).Value);
        Assert.Equal(original.GetRawText(),found.GetProperty("use").GetRawText());
        foreach(var field in new[]{"owner","version","digest","id"})
        foreach(var change in new[]{"missing","empty","null","different"})
        {
            var node=System.Text.Json.Nodes.JsonNode.Parse(Element(input).GetRawText())!;
            var reference=node["sourceDecisionRef"]!.AsObject();
            if(change=="missing")reference.Remove(field);
            else reference[field]=change=="null"?null:change=="empty"?"":field=="digest"?new string('a',64):"other";
            var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Call("use",node));
            Assert.Contains(error.Status,new[]{400,409});
        }
        var upper=System.Text.Json.Nodes.JsonNode.Parse(Element(input).GetRawText())!;
        upper["reservationId"]=input.ReservationId.ToString("D").ToUpperInvariant();
        await RsvError("SCHEMA_INVALID",()=>f.Call("use",upper));
        static byte[] HiddenResult(IActionResult response)
        {
            var result=Assert.IsType<NotFoundObjectResult>(response);
            Assert.Equal(404,result.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(result.Value);
        }
        var absent=HiddenResult(await Query(input with {ReservationId=Guid.NewGuid()}));
        c.A.F.Authority.Readable=false;
        Assert.Equal(absent,HiddenResult(await Query(input)));
        Assert.Equal(absent,HiddenResult(await Query(input with {UseRequestKey="missing"})));
        c.A.F.Authority.Readable=true;
        await RevokePhysicalGrant(h,"wms-stock","rsv-use-register");
        Assert.Equal(absent,HiddenResult(await Query(input)));
        Assert.Equal(absent,HiddenResult(await Query(input with {UseRequestKey="missing"})));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_only_one_unknown_row_never_authorizes_the_group()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var f=c.At(h.Db);
        var views=await c.Register();
        var body=c.Batch(views);
        var ready=await f.Call("usePrepare",body);
        var useId=views[0].GetProperty("useId").GetGuid();
        var useRef=views[0].GetProperty("reference").Deserialize<FulfilmentRefV1>(RmaJson)!;
        var proof=new RsvUseProtection(useRef,"1",ready.GetProperty("groupDigest").GetString()!,"EXECUTION_UNKNOWN");
        // 故障注入一个已提交的孤立保护版本。不得按这一行推断其他成员已受保护。
        await FormalRmaAuthority(h).ExecuteAsync(OperationsOwnerV1.Stock,"query",true,async (actor,t)=>{
            var store=new ReservationStoreV1(h.Db,actor);
            var request=await store.Request(c.A.Request,t);
            await store.Append(request,Guid.NewGuid(),c.A.Reservation,c.A.Claim,useId,"unknown",2,proof,
                "USE_EXECUTION_UNKNOWN",t);
            return true;
        },default);
        SourceUnknown(c);
        await RsvError("USE_PROTECTION_REQUIRED",()=>c.Post(h.Db));
        Assert.Equal(0,c.Quantity.Decisions);
        await f.AssertStock(15);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_existing_single_move_uses_original_slot_with_current_signed_selection()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h,single:true);
        var f=c.At(h.Db);
        var input=Assert.Single(c.Inputs);
        var stage=c.Source.Stage!;
        c.Source.Stage=null;
        var key=Guid.NewGuid();
        var registered=await f.Call("use",input,command:key);
        var body=c.Batch(registered);
        await RsvError("USE_PROTECTION_REQUIRED",()=>c.Post(h.Db));
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("useProtect",body));
        c.Source.Stage=stage;
        var ready=await f.Call("usePrepare",body);
        var protectedGroup=await f.Call("useProtect",body);
        Assert.Equal(ready.GetProperty("groupDigest").GetString(),protectedGroup.GetProperty("groupDigest").GetString());
        SourceUnknown(c);
        var receipt=await c.Post(h.Db);
        Assert.Equal("SUCCEEDED",receipt.Status);
        var outcome=await ReportMove(f,registered,c.A.Source.Close(input,receipt.OperationId));
        Assert.Equal("EXECUTED",outcome.GetProperty("state").GetString());
        Assert.Equal(registered.GetRawText(),(await f.Call("use",input,command:key)).GetRawText());
        Assert.Equal(outcome.GetRawText(),(await f.Call("useLookup",UseLookup(input))).GetProperty("use").GetRawText());
        await f.AssertStock(15);
    }

    // 被拒的登记不得留下任何预留条目、命令、待发消息、操作日志或库存执行。
    private static Task<string> UseFootprint(Harness h)=>h.Db.Database.SqlQuery<string>($"""
        SELECT concat_ws('/',
          (SELECT count(*) FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant}),
          (SELECT count(*) FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant}
             AND step IN ('useGroup','useSlot','use','absent','unknown')),
          (SELECT count(*) FROM cp6_reservation_v1.commands WHERE tenant_id={h.Tenant}),
          (SELECT count(*) FROM cp6_reservation_v1.outbox WHERE tenant_id={h.Tenant}),
          (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}),
          (SELECT count(*) FROM cp6_stock_posting_v1.executions WHERE tenant_id={h.Tenant})) AS "Value"
        """).SingleAsync();

    // 外部来源的请求、签发事实和预留清单一致改动，只有库内已提交的占用保持不变。
    private static RsvUseInput[] SignAll(MoveCase c,params RsvUseInput[] inputs)
    {
        foreach(var input in inputs)c.Source.For(input.ClaimId).Sign(input);
        c.Source.Stage=c.Source.Stage! with {Claims=inputs};
        return inputs;
    }

    // 占用反查阻止登记，逐笔错误还须阻止缺席关闭。
    private static async Task RejectFirst(MoveCase c,Wp1007Fixture f,string code,params RsvUseInput[] inputs)
    {
        SignAll(c,inputs);
        var before=await UseFootprint(f.H);
        string[] operations=code=="USE_GROUP_INCOMPLETE"?["use"]:["use","useAbsent"];
        foreach(var input in inputs)
        foreach(var operation in operations)
        {
            await RsvError(code,()=>f.Call(operation,input));
            Assert.Equal(before,await UseFootprint(f.H));
        }
        foreach(var input in inputs)
            Assert.Equal("UNKNOWN",(await f.Call("useLookup",UseLookup(input))).GetProperty("state").GetString());
        await f.AssertStock(15);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_omitted_leg_is_rejected_before_freeze_and_full_document_reuses_keys()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var f=c.At(h.Db);
        var (first,second)=(c.Inputs[0],c.Inputs[1]);
        var command=Guid.NewGuid();
        // 实际占用 4、6、5。来源一致漏报 6，或一致漏报 4。
        foreach(var kept in first.Legs)
        {
            await RejectFirst(c,f,"USE_GROUP_INCOMPLETE",first with {Legs=[kept]},second);
            await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("use",first with {Legs=[kept]},command:command));
        }
        // 同一段内只报前一半，剩下一半同样属于已占用。
        var six=first.Legs.Single(l=>Qty(l.Quantity)==6);
        var half=six with {Quantity=Text(3),Spans=[six.Spans[0] with {To=Text(Qty(six.Spans[0].From)+3)}]};
        await RejectFirst(c,f,"USE_GROUP_INCOMPLETE",
            first with {Legs=first.Legs.Select(l=>l==six?half:l).ToArray()},second);

        SignAll(c,first,second);
        var a=await f.Call("use",first,command:command);
        var views=new[]{a,await f.Call("use",second)};
        Assert.Equal(2,a.GetProperty("legs").GetArrayLength());
        Assert.Equal("READY",(await f.Call("usePrepare",c.Batch(views))).GetProperty("state").GetString());
        await f.Call("useProtect",c.Batch(views));
        SourceUnknown(c);
        Assert.Equal("SUCCEEDED",(await c.Post(h.Db)).Status);
        await f.AssertStock(15);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_omitted_reservation_is_rejected_before_freeze()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var f=c.At(h.Db);
        var (first,second)=(c.Inputs[0],c.Inputs[1]);
        await RejectFirst(c,f,"USE_GROUP_INCOMPLETE",first);
        await RejectFirst(c,f,"USE_GROUP_INCOMPLETE",second);
        SignAll(c,first,second);
        await c.Register();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_extra_shifted_swapped_and_stale_first_documents_leave_nothing()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h,free:2);
        var f=c.At(h.Db);
        var (first,second)=(c.Inputs[0],c.Inputs[1]);
        var leg=Assert.Single(second.Legs);
        var span=leg.Spans[0];
        RsvUseInput Second(decimal from,decimal to)=>second with {Legs=[leg with {Quantity=Text(to-from),
            Spans=[span with {From=Text(Qty(span.From)+from),To=Text(Qty(span.From)+to)}]}]};
        // 多报未预留的 2，以及数量仍为 5 但整体后移 2。
        await RejectFirst(c,f,"RELEASE_RANGE_CONFLICT",first,Second(0,7));
        await RejectFirst(c,f,"RELEASE_RANGE_CONFLICT",first,Second(2,7));
        // 各段数量和总数不变，只对调两笔预留的绑定。同一笔的两段共用一个绑定。
        var bound=first.Legs[0];
        Assert.NotEqual(bound.BindingId,leg.BindingId);
        await RejectFirst(c,f,"USE_BINDING_MISMATCH",
            first with {Legs=first.Legs.Select(l=>l with {BindingId=leg.BindingId,AllocationId=leg.AllocationId}).ToArray()},
            second with {Legs=[leg with {BindingId=bound.BindingId,AllocationId=bound.AllocationId}]});
        await RejectFirst(c,f,"STOCK_CLAIM_VERSION_CONFLICT",first,second with {ExpectedClaimRevision="1"});
        SignAll(c,first,second);
        await c.Register();
    }

    private static async Task<ReleaseCase> ReserveSpare(MoveCase c)
    {
        var f=c.A.F;
        f.Authority.RequestNo="R-free";
        f.Authority.Start=15;
        f.Authority.Quantity="2";
        var request=(await f.Register()).GetProperty("requestId").GetGuid();
        var created=await f.Run(request);
        var reservation=created.GetProperty("reservationId").GetGuid();
        var claim=created.GetProperty("requestOutcome").GetProperty("claimId").GetGuid();
        var source=new SimulatedDisposition(f.Authority,reservation,claim);
        var owner=FormalRmaAuthority(f.H);
        var db=f.H.Db;
        return new(f with {Owner=new(db,owner,new StockMovementService(db,new WmsSequenceService(db),owner:owner),source)},
            source,request,reservation,claim);
    }

    private static async Task<Guid> ReserveFree(MoveCase c)=>(await ReserveSpare(c)).Claim;

    [CurrentPermissionPostgresFact]
    public async Task WP1056_unreserved_range_stays_legal_through_posting()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h,free:2);
        var f=c.At(h.Db);
        Assert.Equal(17m,c.Source.Stage!.Selection.Sum(l=>l.To.Delta));
        var body=c.Batch(await c.Register());
        Assert.Equal("READY",(await f.Call("usePrepare",body)).GetProperty("state").GetString());
        await f.Call("useProtect",body);
        SourceUnknown(c);
        Assert.Equal("SUCCEEDED",(await c.Post(h.Db)).Status);
        await f.AssertStock(15);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_new_occupancy_blocks_first_freeze()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h,free:2);
        var f=c.At(h.Db);
        var spare=await ReserveSpare(c);
        Assert.NotEqual(Guid.Empty,spare.Claim);
        var before=await UseFootprint(h);
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("use",c.Inputs[0]));
        Assert.Equal(before,await UseFootprint(h));
        await f.AssertStock(17);

        var closed=await f.Call("useAbsent",c.Inputs[0]);
        Assert.Equal("CLOSED_NEVER_REGISTERED",closed.GetProperty("state").GetString());
        Assert.Equal(closed.GetRawText(),(await f.Call("useLookup",UseLookup(c.Inputs[0]))).GetRawText());
        await RsvError("USE_REGISTRATION_CLOSED",()=>f.Call("use",c.Inputs[0]));
        // 另一笔的槽也已绑定，仍可独立关闭。两份永久决定都不产生使用。
        var other=await f.Call("useAbsent",c.Inputs[1]);
        Assert.Equal("CLOSED_NEVER_REGISTERED",other.GetProperty("state").GetString());
        var selection=new RsvSelection("BACKED",Text(2),[f.Spans[1] with {From=Text(11),To=Text(13)}],null);
        var release=await spare.Draft(selection);
        var result=await spare.F.Commit(release,await spare.Freeze(release,"1"));
        Assert.Equal("SUCCEEDED",result.GetProperty("status").GetString());
        await f.AssertStock(15);
        var after=await UseFootprint(h);
        foreach(var input in c.Inputs)await RsvError("USE_REGISTRATION_CLOSED",()=>f.Call("use",input));
        var batch=new {c.Inputs[0].ExecutionIdentity,uses=new[]{closed,other}.Select(x=>new {
            useId=x.GetProperty("closureId").GetGuid(),expectedUseRevision="1"})};
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("usePrepare",batch));
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("useProtect",batch));
        SourceUnknown(c);
        await RsvError("USE_GROUP_INCOMPLETE",()=>c.Post(h.Db));
        Assert.Equal(after,await UseFootprint(h));
        Assert.Equal(0,c.Quantity.Decisions);
        await f.AssertStock(15);
        Assert.False(await h.Db.StockTransactions.AnyAsync(x=>x.TxnType==CP6.Entity.DomainModels.Wms.WmsTxnType.MOVE));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_absent_after_omission_needs_a_signed_group_and_survives_lost_commit()
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var c=await GroupSetup(h);
        var f=c.At(h.Db);
        var stage=c.Source.Stage!;
        var partial=c.Inputs[0] with {Legs=[c.Inputs[0].Legs[0]]};
        c.Source.Stage=null;
        var before=await UseFootprint(h);
        await RsvError("USE_ADMISSION_UNKNOWN",()=>f.Call("useAbsent",c.Inputs[0]));
        Assert.Equal(before,await UseFootprint(h));
        // 签发方漏报一腿和另一笔时仍不能登记，缺席决定只能封闭已签发的原槽。
        c.Source.Stage=stage;
        SignAll(c,partial);
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("use",partial));
        var command=Guid.NewGuid();
        fault.Armed=true;
        await RsvError("OPERATIONS_OUTCOME_UNKNOWN",()=>f.Call("useAbsent",partial,command:command));
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var other=c.At(peer);
        var found=await other.Call("useLookup",UseLookup(partial));
        Assert.Equal("CLOSED_NEVER_REGISTERED",found.GetProperty("state").GetString());
        Assert.Equal(found.GetRawText(),(await other.Call("restore",new {commandKey=command})).GetRawText());
        Assert.Equal("UNKNOWN",(await other.Call("useLookup",UseLookup(c.Inputs[1]))).GetProperty("state").GetString());
        await RsvError("USE_REGISTRATION_CLOSED",()=>other.Call("use",partial));
        await RsvError("USE_IDENTITY_CONFLICT",()=>other.Call("use",c.Inputs[0]));
        await other.AssertStock(15);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_uncommitted_absence_is_not_an_original_or_a_frozen_group()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h,free:2);
        await ReserveFree(c);
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        var input=c.Inputs[0];
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var before=await UseFootprint(h);
        foreach(var rollback in new[]{true,false})
        {
            var key=Guid.NewGuid();
            Task Attempt()=>owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,async (actor,t)=>{
                await actor.ActionAsync(OperationsOwnerV1.Stock,"rsv-read",t);
                var tx=h.Db.Database.CurrentTransaction!;
                var store=new ReservationStoreV1(h.Db,actor);
                var journal=new MainOwnerOperationJournalV1(h.Db);
                await tx.CreateSavepointAsync("first_absence",t);
                var session=new ReservationSessionV1(h.Db,actor,stock,c.Source,
                    new(key,"useAbsent",Guid.Empty,Element(input)),t);
                Assert.Equal("CLOSED_NEVER_REGISTERED",(await session.Execute(true)).GetProperty("state").GetString());
                async Task Unseen(string point)
                {
                    Assert.Null(await store.Find(key,t));
                    // 原键恢复先核预留命令的 writer_xid。另记底层日志的可见性，区分保存点子事务。
                    var direct=await journal.ReadCommitted("Main.Wms.Reservation.v1",key,t);
                    var different=await h.Db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations
                          WHERE tenant_id={h.Tenant} AND owner='Main.Wms.Reservation.v1' AND operation_id={key}
                            AND xmin IS DISTINCT FROM pg_current_xact_id_if_assigned()::xid) AS "Value"
                        """).SingleAsync(t);
                    output.WriteLine($"{point}，日志行版本与外层事务不同={different}，直接读日志可见={direct!=null}");
                    var restore=new ReservationSessionV1(h.Db,actor,stock,c.Source,
                        new(Guid.Empty,"restore",Guid.Empty,Element(new {commandKey=key})),t);
                    await RsvError("RESERVATION_NOT_FOUND",()=>restore.Execute(false));
                    var lookup=new ReservationSessionV1(h.Db,actor,stock,c.Source,
                        new(Guid.Empty,"useLookup",Guid.Empty,Element(UseLookup(input))),t);
                    Assert.Equal("UNKNOWN",(await lookup.Execute(false)).GetProperty("state").GetString());
                    Assert.Null(await store.Group(input.Producer,input.ExecutionIdentity.Id,t));
                    foreach(var member in c.Inputs)Assert.Null(await store.Slot(member.Producer,member.UseRequestKey,t));
                    Assert.Equal(before,await UseFootprint(h with {Db=peer}));
                }
                await Unseen("保存点内");
                if(rollback)await tx.RollbackToSavepointAsync("first_absence",t);
                else await tx.ReleaseSavepointAsync("first_absence",t);
                await Unseen(rollback?"已回滚保存点":"保存点已释放");
                if(!rollback)throw new OrderPriceCorrectionException("EXTERNAL_ROLLBACK",409);
                return true;
            },default);
            await RsvError(rollback?"SOURCE_MAPPING_INCONSISTENT":"EXTERNAL_ROLLBACK",Attempt);
            Assert.Equal(before,await UseFootprint(h));
            Assert.Equal("UNKNOWN",(await c.At(peer).Call("useLookup",UseLookup(input))).GetProperty("state").GetString());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_second_registrar_must_read_the_first_reservation()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var first=c.At(h.Db);
        await first.Call("use",c.Inputs[0]);
        var peer=DecisionActor(h,first.Authority.SecondActor);
        var owner=FormalRmaAuthority(peer);
        var second=first with {H=peer,Owner=new(h.Db,owner,
            new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner),c.Source)};
        Assert.NotEqual(h.User,peer.User);
        c.Source.RestrictedReader=peer.User;
        var key=UseLookup(c.Inputs[1]);
        Assert.Equal("UNKNOWN",(await second.Call("useLookup",key)).GetProperty("state").GetString());
        await RsvError("RESERVATION_NOT_FOUND",()=>second.Call("useLookup",UseLookup(c.Inputs[0])));
        var before=await UseFootprint(h);
        await RsvError("RESERVATION_NOT_FOUND",()=>second.Call("use",c.Inputs[1]));
        await RsvError("RESERVATION_NOT_FOUND",()=>second.Call("useAbsent",c.Inputs[0]));
        Assert.Equal(before,await UseFootprint(h));
        c.Source.RestrictedReader=null;
        var registered=await second.Call("use",c.Inputs[1]);
        Assert.Equal(registered.GetRawText(),(await second.Call("useLookup",key)).GetProperty("use").GetRawText());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_occupancy_after_protection_rolls_back_move_and_keeps_original_unknown()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h,free:2);
        var f=c.At(h.Db);
        var views=await c.Register();
        var batch=c.Batch(views);
        await f.Call("usePrepare",batch);
        var protectedGroup=await f.Call("useProtect",batch);
        SourceUnknown(c);
        await ReserveFree(c);
        var before=await UseFootprint(h);
        await RsvError("STOCK_POOL_VERSION_CONFLICT",()=>c.Post(h.Db));
        Assert.Equal(before,await UseFootprint(h));
        Assert.Equal(0,c.Quantity.Decisions);
        await f.AssertStock(17);
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var other=c.At(peer);
        foreach(var input in c.Inputs)
        {
            var restored=(await other.Call("useLookup",UseLookup(input))).GetProperty("use");
            var original=protectedGroup.GetProperty("uses").EnumerateArray()
                .Single(x=>x.GetProperty("claimId").GetGuid()==input.ClaimId);
            Assert.Equal("EXECUTION_UNKNOWN",restored.GetProperty("state").GetString());
            Assert.Equal(original.GetRawText(),restored.GetRawText());
        }
        Assert.False(await peer.StockTransactions.AnyAsync(x=>x.TxnType==CP6.Entity.DomainModels.Wms.WmsTxnType.MOVE));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_large_group_registers_all_members_before_one_prepare()
    {
        const int count=20;
        await using var h=await Seed();
        var c=await GroupSetup(h,free:count-2);
        var f=c.A.F;
        var inputs=c.Inputs.ToList();
        for(var i=0;i<count-2;i++)
        {
            f.Authority.RequestNo="R-large-"+i;
            f.Authority.Start=15+i;
            f.Authority.Quantity="1";
            var request=(await f.Register()).GetProperty("requestId").GetGuid();
            var created=await f.Run(request);
            var reservation=created.GetProperty("reservationId").GetGuid();
            var claim=created.GetProperty("requestOutcome").GetProperty("claimId").GetGuid();
            await f.Run(reservation,Allocate,"1","1");
            var part=new ReleaseCase(f,new(f.Authority,reservation,claim),request,reservation,claim);
            c.Source.Sources.Add(claim,part.Source);
            inputs.Add((await part.Intent("MOVE",c.Quantity.Producer)) with {ExecutionIdentity=c.Inputs[0].ExecutionIdentity});
        }
        SignAll(c,inputs.ToArray());
        var registrar=c.At(h.Db);
        var views=new List<JsonElement>();
        var timer=System.Diagnostics.Stopwatch.StartNew();
        foreach(var input in inputs)views.Add(await registrar.Call("use",input));
        var registration=timer.ElapsedMilliseconds;
        var ready=await registrar.Call("usePrepare",c.Batch(views.ToArray()));
        output.WriteLine($"登记 {count} 笔 {registration} 毫秒，单次整组核齐 {timer.ElapsedMilliseconds-registration} 毫秒。");
        Assert.Equal("READY",ready.GetProperty("state").GetString());
        Assert.Equal(count,ready.GetProperty("uses").GetArrayLength());
        await f.AssertStock(15+count-2);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_occupancy_changed_after_registration_blocks_next_steps()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h,free:2);
        var f=c.At(h.Db);
        var views=await c.Register();
        var body=c.Batch(views);
        Assert.Equal("READY",(await f.Call("usePrepare",body)).GetProperty("state").GetString());
        await ReserveFree(c);
        var before=await UseFootprint(h);
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("usePrepare",body));
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("useProtect",body));
        Assert.Equal(before,await UseFootprint(h));
        // 已提交的原登记仍按原键读回，不因占用变化被改写。
        foreach(var i in new[]{0,1})
            Assert.Equal(views[i].GetRawText(),(await f.Call("useLookup",UseLookup(c.Inputs[i]))).GetProperty("use").GetRawText());
        await f.AssertStock(17);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_occupancy_changed_between_members_blocks_second_but_allows_close()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h,free:2);
        var f=c.At(h.Db);
        await f.Call("use",c.Inputs[0]);
        await ReserveFree(c);
        var before=await UseFootprint(h);
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("use",c.Inputs[1]));
        Assert.Equal(before,await UseFootprint(h));
        // 未登记的一笔仍可永久关闭，不能因占用变化卡住收尾。
        Assert.Equal("CLOSED_NEVER_REGISTERED",(await f.Call("useAbsent",c.Inputs[1])).GetProperty("state").GetString());
        await f.AssertStock(17);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1056_existing_single_move_checks_occupancy_before_freeze()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h,single:true);
        var f=c.At(h.Db);
        var stage=c.Source.Stage!;
        var four=c.Inputs[0].Legs.Single(l=>Qty(l.Quantity)==4);
        var input=c.A.Source.Sign(c.Inputs[0] with {Legs=[four]});
        // 旧入口只登记一段，未签发完整选择时行为不变。
        c.Source.Stage=null;
        var body=c.Batch(await f.Call("use",input));
        var before=await UseFootprint(h);
        c.Source.Stage=stage with {Claims=[input]};
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("usePrepare",body));
        await RsvError("USE_GROUP_INCOMPLETE",()=>f.Call("useProtect",body));
        Assert.Equal(before,await UseFootprint(h));
        // 完整选择本身只搬 4 时，其余占用不在本次执行内。
        c.Source.Stage=stage with {Claims=[input],Selection=stage.Selection.Where(l=>l.To.Delta==4).ToArray()};
        Assert.Equal("READY",(await f.Call("usePrepare",body)).GetProperty("state").GetString());
        Assert.Equal("EXECUTION_UNKNOWN",(await f.Call("useProtect",body)).GetProperty("state").GetString());
        await f.AssertStock(15);
    }
}
