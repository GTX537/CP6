using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static CP6.Core.Services.Wms.Reservations.RsvRules;
using Cap = CP6.Core.Services.Wms.CapacityOccupancyStoreV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 仅隔离库模拟专业签发。凭原计划取已提交的独立目录，不接收待验的 cuts。
    private sealed class SimulatedCapacity(StockPostingAuthorityV1 issued) : IStockMoveCapacitySourceV1
    {
        public async Task<StockCapacityAuthorityV1?> ReadAtAsync(CP6Context db, OperationsAccessV1 actor,
            ReturnStockPlanRefV1 intent, StockCommittedCutV1 cut, CancellationToken ct)
        {
            if (intent != issued.Intent || actor.ActorId != issued.Scope.Actor || db.CurrentTenantId != issued.Scope.Tenant)
                return null;
            var body = await db.Database.SqlQuery<byte[]>($"""
                SELECT body AS "Value" FROM public.wp1059_simulated_rules
                WHERE tenant={db.CurrentTenantId} AND intent={intent.Id}
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot(writer_xid,{cut.For(db)}::pg_snapshot)
                """).SingleOrDefaultAsync(ct);
            return body == null ? null : new(issued.Scope with { Transaction = db.Database.CurrentTransaction! },
                intent, issued.Canonical, JsonSerializer.Deserialize<StockCapacityProofV1>(body, RmaFormalStoreV1.Json)!);
        }

        internal Func<CP6Context,StockCapacityPhaseV1,Task>? Before;
        internal async Task Publish(CP6Context db,StockCapacityProofV1 proof)
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS public.wp1059_simulated_rules(
                  tenant uuid NOT NULL, intent uuid NOT NULL, body bytea NOT NULL,
                  writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), PRIMARY KEY(tenant,intent))
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.wp1059_simulated_rules(tenant,intent,body)
                VALUES({issued.Scope.Tenant},{issued.Intent.Id},{RmaFormalStoreV1.Encode(proof)})
                ON CONFLICT(tenant,intent) DO UPDATE SET body=excluded.body,writer_xid=pg_current_xact_id()
                """);
        }

        public async Task<StockCapacityAuthorityV1?> ReadAsync(CP6Context db,OperationsAccessV1 access,
            ReturnStockPlanRefV1 intent,StockCapacityPhaseV1 phase,CancellationToken ct)
        {
            if(intent!=issued.Intent || db.CurrentTenantId!=issued.Scope.Tenant || access.ActorId!=issued.Scope.Actor) return null;
            if(Before!=null) await Before(db,phase);
            var command="""
                SELECT body AS "Value" FROM public.wp1059_simulated_rules
                WHERE tenant={0} AND intent={1} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot())
                """;
            if(phase==StockCapacityPhaseV1.Hold) command+=" FOR UPDATE";
            var bytes=(await db.Database.SqlQueryRaw<byte[]>(command,db.CurrentTenantId,intent.Id).ToArrayAsync(ct)).SingleOrDefault();
            return bytes==null ? null : new(issued.Scope with {Transaction=db.Database.CurrentTransaction!},intent,
                issued.Canonical,JsonSerializer.Deserialize<StockCapacityProofV1>(bytes,RmaFormalStoreV1.Json)!);
        }
    }

    private static Cap.Evidence GroupRef(string owner,Guid? id=null)
    {
        var value=id??Guid.NewGuid();
        return new(owner,value,"1",RmaFormalStoreV1.Digest(new {owner,value}));
    }

    private static Cap.Domain Mass(Guid warehouse,Guid location)=>new(warehouse,location,new("MASS","1"),new("KG","1"),new("EXACT8","1"));

    private static StockCapacitySetV1 MetricSet(Guid warehouse,Guid location,Guid? parent,params StockCapacityMetricV1[] metrics)=>
        new(warehouse,location,parent,GroupRef("WMS-MASTER-01"),metrics.Length==0?"NO_REGISTERED_METRICS":"REGISTERED",metrics);

    private static StockCapacityMetricV1 Metric(Cap.Domain domain,Cap.Condition condition,string kind="LIMITED")=>
        new(domain,GroupRef("WMS-MASTER-01"),kind,condition);

    private static StockCapacityLegV1 ApprovedLeg(StockPostingLineEffectV1 effect,string side,Cap.Domain? domain,
        long rate,params Cap.Share[] prior)
    {
        var place=side=="FROM"?effect.From:effect.To;
        var basis=new List<StockCapacityBasisV1>();
        if(domain!=null)
        foreach(var span in effect.Spans)
        {
            var old=prior.SingleOrDefault(s=>s.Original.Id==span.RootId && Qty(s.Range.From)<=Qty(span.From) && Qty(s.Range.To)>=Qty(span.To));
            var from=side=="FROM";
            var range=new Cap.Range(Text(Qty(span.From)),Text(Qty(span.To)));
            var fragment=new StockCapacityFragmentV1(span.RootId,range.From,range.To,from?"RELEASE_PHYSICAL":"KNOWN_NONE",
                old?.Key,from?range:null,Text((Qty(span.To)-Qty(span.From))*rate),old?.Conversion??GroupRef("PRODUCT"),
                GroupRef("SIMULATED-STOCK-SOURCE"),GroupRef("SIMULATED-STOCK-SOURCE"),rate,1);
            basis.Add(new(domain,fragment,old));
        }
        return new(effect.LineKey,side,place.Warehouse!.Value,place.Location!.Value,effect.Unit,effect.Spans,basis.ToArray());
    }

    // 将专业签发的映射复制给调用方。负例单独改动其中一侧，不能反向从调用方生成证明。
    private static StockPostingAuthorityV1 Declare(StockPostingAuthorityV1 plan,StockCapacityProofV1 proof)
    {
        var rules=proof.Sets.SelectMany(x=>x.Metrics).GroupBy(m=>m.Domain).ToDictionary(g=>g.Key,g=>g.First().Condition);
        var lines=plan.Lines.Select(line=>line with
        {
            Capacity=proof.Legs.Where(l=>l.LineKey==line.LineKey).SelectMany(l=>l.Basis.GroupBy(b=>b.Domain)
                .Select(g=>new StockCapacityCutV1(g.Key,l.Side,rules[g.Key],g.Select(b=>b.Fragment).ToArray()))).ToArray()
        }).ToArray();
        return plan with {CapacityGroup=proof.Approval,Lines=lines};
    }

    private static Cap.Share Opening(ReturnStockSpanV1 span,ReturnStockCodeV1 unit,long rate)=>
        new(new("WMS-STOCK-01",span.RootId.ToString("D"),Guid.NewGuid().ToString("D")),"PHYSICAL",
            GroupRef("WMS-STOCK-01",span.RootId),new(unit.Id,unit.Version),new(Text(Qty(span.From)),Text(Qty(span.To))),
            Text((Qty(span.To)-Qty(span.From))*rate),GroupRef("PRODUCT"),GroupRef("SIMULATED-STOCK-SOURCE"));

    private sealed record GroupOpening(Cap.Space Space,Dictionary<Cap.Domain,Cap.Snapshot> Heads,StockCapacityProofV1 Proof,
        SimulatedCapacity Source);

    private static async Task<GroupOpening> ApproveSwap(CP6Context db,MoveCase c,bool shared,int limit)
    {
        var plan=c.Quantity.Plans[c.Plan.Id];
        var effects=c.Source.Stage!.Selection;
        var space=new Cap.Space(ScopeEnvironment,"SIMULATION",plan.Scope.Sandbox);
        var first=effects.Single(x=>x.To.Delta==4).From;
        Cap.Domain Domain(StockPostingLegV1 leg)=>Mass(leg.Warehouse!.Value,shared?first.Location!.Value:leg.Location!.Value);
        long Rate(StockPostingLineEffectV1 e)=>e.From.Location==first.Location?11:4;
        var heads=new Dictionary<Cap.Domain,Cap.Snapshot>();
        var domains=effects.Select(x=>Domain(x.From)).Distinct().ToArray();
        var original=effects.ToDictionary(e=>e.LineKey,e=>Opening(Assert.Single(e.Spans),e.Unit,Rate(e)));
        var rule=GroupRef("WMS-MASTER-01");
        await using(var tx=await db.Database.BeginTransactionAsync())
        {
            var store=await Cap.Open(db,space,domains);
            foreach(var effect in effects)
            {
                var d=Domain(effect.From);
                await store.Register(new("SIMULATED-OPENING",effect.LineKey),d,original[effect.LineKey],
                    new((await store.Read(d)).Revision,Text(limit),rule));
            }
            foreach(var d in domains)
            {
                var head=await store.Read(d);
                Assert.Equal(Text(shared?88:44),head.Physical);
                heads.Add(d,head);
            }
            await tx.CommitAsync();
        }
        var sets=effects.Select(x=>x.From).DistinctBy(l=>l.Location).Select(l=>MetricSet(l.Warehouse!.Value,l.Location!.Value,
            null,Metric(Domain(l),new(heads[Domain(l)].Revision,Text(limit),rule)))).ToArray();
        var legs=effects.SelectMany(e=>new[]{ApprovedLeg(e,"FROM",Domain(e.From),Rate(e),original[e.LineKey]),
            ApprovedLeg(e,"TO",Domain(e.To),Rate(e))}).ToArray();
        var proof=new StockCapacityProofV1(GroupRef(c.Quantity.Producer),sets,legs);
        var source=new SimulatedCapacity(plan);
        await source.Publish(db,proof);
        c.Quantity.CapacityGroups=source;
        c.Quantity.Plans[c.Plan.Id]=Declare(plan,proof);
        return new(space,heads,proof,source);
    }

    [CurrentPermissionPostgresFact]
    public Task WP1010Probe_shared_domain_both_legs()=>CheckStageCapacity(true,88);

    [CurrentPermissionPostgresFact]
    public Task WP1010Probe_two_full_locations_zero_net()=>CheckStageCapacity(false,44);

    [CurrentPermissionPostgresFact]
    public Task WP1010Probe_two_locations_high_limit_control()=>CheckStageCapacity(false,200);

    [CurrentPermissionPostgresFact]
    public Task WP1059_reversed_selection_and_lost_commit_recover_once()=>CheckStageCapacity(false,44,true);

    private async Task CheckStageCapacity(bool shared,int limit,bool reverse=false)
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var c=await GroupSetup(h,reverseLines:reverse);
        var opening=await ApproveSwap(h.Db,c,shared,limit);
        var f=c.At(h.Db);
        var views=await c.Register();
        var batch=c.Batch(views);
        Assert.Equal("READY",(await f.Call("usePrepare",batch)).GetProperty("state").GetString());
        await f.Call("useProtect",batch);
        SourceUnknown(c);
        if(reverse)
        {
            fault.Armed=true;
            await RsvError("OPERATIONS_OUTCOME_UNKNOWN",()=>c.Post(h.Db));
        }
        await using var peer=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        var response=await c.Post(peer);
        var result=response.Result!;
        Assert.Equal(6,result.RelatedMovementIds.Length);
        Assert.Equal(6,result.CapacityTransitions!.Length);
        Assert.Equal(opening.Heads.Count,result.CapacityTransitions.Select(t=>t.OperationKey).Distinct().Count());
        Assert.Equal(FormalJson(response),FormalJson(await c.Post(peer)));
        Assert.Equal(1,c.Quantity.Decisions);
        var effects=c.Source.Stage!.Selection;
        foreach(var side in effects.GroupBy(e=>e.From.Location!.Value))
        {
            var code=await peer.Locations.Where(l=>l.Id==side.Key).Select(l=>l.LocationCd).SingleAsync();
            var pool=await peer.Stocks.AsNoTracking().SingleAsync(s=>c.A.F.Rows.Contains(s.Id) && s.LocationCd==code);
            var incoming=effects.Where(e=>e.To.Location==side.Key).Sum(e=>e.To.Delta);
            Assert.Equal((incoming,incoming),(pool.PhysicalQty,pool.AllocatedQty));
            Assert.Equal(3,result.CapacityTransitions.Count(t=>t.Location==side.Key));
        }
        await using(var tx=await peer.Database.BeginTransactionAsync())
        {
            var store=await Cap.Open(peer,opening.Space,opening.Heads.Keys);
            foreach(var (d,before) in opening.Heads)
            {
                var after=await store.Read(d);
                var count=await peer.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM cp6_capacity_v1.operations WHERE tenant_id={h.Tenant}
                    AND sandbox_id={opening.Space.SandboxScopeId} AND convert_from(result_bytes,'UTF8')::jsonb->>'action'='STOCK_GROUP'
                    AND (convert_from(result_bytes,'UTF8')::jsonb->'result'->'domain'->>'locationId')::uuid={d.LocationId}
                    """).SingleAsync();
                output.WriteLine($"limit={limit}, shared={shared}, physical={before.Physical}->{after.Physical}, revision={before.Revision}->{after.Revision}, operations={count}");
                Assert.Equal(1,count);
                Assert.Equal(before with {Revision=(int.Parse(before.Revision)+1).ToString(CultureInfo.InvariantCulture)},after);
            }
            await tx.CommitAsync();
        }
        foreach(var i in new[]{0,1})
        {
            var closed=c.Source.For(c.Inputs[i].ClaimId).Close(c.Inputs[i],response.OperationId);
            Assert.Equal("3",(await ReportMove(c.At(peer),views[i],closed)).GetProperty("useRevision").GetString());
        }
        await c.At(peer).AssertStock(15);
    }

    private sealed record FreeGroup(Harness H,SimulatedQuantitySource Source,ReturnStockDimensionsV1 Dimensions,
        string Product,ReturnStockPlaceV1 A,ReturnStockPlaceV1 B,Guid Parent,Guid Sandbox)
    {
        internal Cap.Space Space=>new(ScopeEnvironment,"SIMULATION",Sandbox);
        internal Cap.Domain Domain=>Mass(A.WarehouseId,Parent);
        private FulfilmentRefV1 Ref(string id)=>new(Source.Producer,id,"1",RmaFormalStoreV1.Digest(id));

        internal async Task<StockPostingAuthorityV1> Plan(string kind,params (ReturnStockPlaceV1? From,
            ReturnStockPlaceV1? To,ReturnStockSpanV1[] Spans,decimal Quantity)[] rows)
        {
            var id=Guid.NewGuid();
            var execution=id.ToString("D");
            var wire=new ReturnStockWireSourceV1(Source.Producer,"APPROVED",execution,"1",execution,"1");
            var use=new ReturnStockUseV1(StockPostingManifestV1.Action(kind),Dimensions.OriginPurposeRef,null,null);
            var transit=new {kind="TRANSIT",transitAccountRef=Ref("TRANSIT")};
            var lines=new List<object>();
            var parts=new List<ReturnStockPartV1>();
            var facts=new List<StockPostingLineAuthorityV1>();
            var unit=Dimensions.BaseUomRef;
            foreach(var (fromPlace,toPlace,spans,amount) in rows)
            {
                var key=execution+"-"+lines.Count;
                var allowance=Ref(key+"/allowance");
                var sourceUse=new ReturnStockSourceUseV1(wire,allowance,unit,null);
                var inputQuantity=Text(amount);
                object line=kind=="RECEIPT" ? new {clientLineKey=key,dimensions=Dimensions,destination=toPlace,inputQuantity,
                    sourceUse,qualityBasis=new ReturnStockQualityV1("EXPLICIT_SKIP",Ref("QA"))}
                    : new {clientLineKey=key,spans,sourcePlace=(object?)fromPlace??transit,destination=(object?)toPlace??transit,
                        inputQuantity,sourceUse,retainedClaimIds=Array.Empty<Guid>()};
                lines.Add(line);
                parts.Add(new(key,wire,new(Source.Producer,key,kind),inputQuantity,unit,inputQuantity,unit,allowance,StockPostingBusinessV1.Line(line)));
                var places=new[]{fromPlace,toPlace}.OfType<ReturnStockPlaceV1>().Select(l=>
                    new StockPostingPlaceAuthorityV1(l.WarehouseId,l.LocationId,Dimensions.SiteId,Ref(l.LocationId.ToString("D")))).ToArray();
                facts.Add(new(key,Dimensions,Product,Dimensions.Lot.LotCode!,null,allowance,unit,inputQuantity,use,Ref("PURPOSE"),
                    Ref("QA"),"RELEASED",null,null,[],places));
            }
            var ids=facts.SelectMany(l=>l.Places).Select(l=>l.Location).Distinct().ToArray();
            var pools=await (from s in H.Db.Stocks join l in H.Db.Locations on new {s.WarehouseCd,s.LocationCd} equals new {l.WarehouseCd,l.LocationCd}
                where ids.Contains(l.Id) && s.ProductCd==Product && s.LotNo==Dimensions.Lot.LotCode select s.Id).ToArrayAsync();
            var versions=new List<ReturnStockPoolVersionV1>();
            foreach(var pool in pools)
            {
                var revision=await H.Db.Database.SqlQuery<long>($"""
                    SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences
                    WHERE tenant_id={H.Tenant} AND pool_id={pool}
                    """).SingleAsync();
                versions.Add(new(pool,revision.ToString(CultureInfo.InvariantCulture)));
            }
            var manifest=new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1",wire,kind,use.Action,DateTimeOffset.UnixEpoch,
                parts.ToArray(),Ref(execution),new("SIMULATED-SITE",Ref("SITE"),Ref("SITE").Digest));
            var request=new ReturnStockPlanRequestV1(wire,Ref(execution+"/manifest") with {Digest=RmaFormalStoreV1.Digest(manifest)},
                manifest.OccurredAt,use,versions.ToArray(),Element(new {kind,lines}),"隔离模拟无预留整组移动");
            var intent=new ReturnStockPlanRefV1(id,"1",RmaFormalStoreV1.Digest(request));
            return Source.Plans[id]=new(new(H.Tenant,H.User,ScopeEnvironment,"DEMO",null!,Sandbox),intent,
                new(Source.Producer,execution),manifest,request,manifest.AuthorityRef,facts.ToArray(),
                new Dictionary<FulfilmentRefV1,StockPostingConversionV1>());
        }

        internal Task<ReturnStockResponseV1> Post(StockPostingAuthorityV1 plan,CP6Context? context=null)
        {
            var db=context??H.Db;
            var owner=FormalRmaAuthority(H with {Db=db});
            var stock=new StockMovementService(db,new WmsSequenceService(db),owner:owner);
            return owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,
                (access,t)=>stock.PostSourceWithinOwnerAsync(access,Source,plan.Intent,plan.Intent.Id,t),default);
        }

        internal async Task<Cap.Share> Receive(ReturnStockPlaceV1 place,decimal qty,long rate)
        {
            var plan=await Plan("RECEIPT",(null,place,[],qty));
            var root=Assert.Single((await Post(plan)).Result!.Roots).RootId;
            return Opening(new(root,Text(0),Text(qty)),Dimensions.BaseUomRef,rate);
        }

        internal async Task<Cap.Snapshot> Head(params Cap.Share[] opening)
        {
            await using var tx=await H.Db.Database.BeginTransactionAsync();
            var store=await Cap.Open(H.Db,Space,[Domain]);
            foreach(var share in opening)
                await store.Register(new("SIMULATED-OPENING",share.Key.Share),Domain,share,
                    new((await store.Read(Domain)).Revision,null,GroupRef("WMS-MASTER-01")));
            var head=await store.Read(Domain);
            await tx.CommitAsync();
            return head;
        }

        internal StockCapacityProofV1 Approve(StockPostingAuthorityV1 plan,Cap.Snapshot? before,decimal? limit,params Cap.Share[] prior)
        {
            var effects=StockPostingLegsV1.Plan(plan.Manifest,plan.Request,plan.Conversions);
            var legs=new List<StockCapacityLegV1>();
            foreach(var e in effects)
            {
                var original=prior.FirstOrDefault(s=>s.Original.Id==e.Spans[0].RootId);
                var rate=original==null?1:(long)(Qty(original.CapacityQuantity)/(Qty(original.Range.To)-Qty(original.Range.From)));
                if(e.From.Kind=="LOCATION") legs.Add(ApprovedLeg(e,"FROM",before?.Domain,rate,prior));
                if(e.To.Kind=="LOCATION") legs.Add(ApprovedLeg(e,"TO",before?.Domain,rate));
            }
            var sets=legs.Select(l=>l.Location).Distinct().Select(id=>MetricSet(A.WarehouseId,id,Parent)).ToList();
            sets.Add(MetricSet(A.WarehouseId,Parent,null,before==null ? [] :
                [Metric(Domain,new(before.Revision,limit==null?null:Text(limit.Value),GroupRef("WMS-MASTER-01")),
                    limit==null?"UNLIMITED":"LIMITED")]));
            return new(GroupRef(Source.Producer),sets.ToArray(),legs.ToArray());
        }

        internal async Task<SimulatedCapacity> Issue(StockPostingAuthorityV1 plan,StockCapacityProofV1 proof)
        {
            var source=new SimulatedCapacity(plan);
            await source.Publish(H.Db,proof);
            Source.CapacityGroups=source;
            Source.Plans[plan.Intent.Id]=Declare(plan,proof);
            return source;
        }
    }

    private async Task<FreeGroup> FreeSetup(Harness h)
    {
        var receipt=await PhysicalReturnSetup(h,false);
        await EngineeringAction(h,"wms-stock","query");
        await EngineeringAction(h,"wms-stock","edit");
        if(!await h.Db.Database.SqlQueryRaw<Guid>("""SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton""").AnyAsync())
            await RegisterScope(h);
        var warehouse=await h.Db.Warehouses.Where(w=>w.WarehouseCd=="W01").Select(w=>w.Id).SingleAsync();
        CP6.Entity.DomainModels.Wms.Location New(string code,string? parent=null)=>new()
            {WarehouseCd="W01",LocationCd=code,AreaCd="A",LocationName="整组容量隔离验收",ParentLocationCd=parent};
        var parent=New("CAP-P");
        var a=New("CAP-A","CAP-P");
        var b=New("CAP-B","CAP-P");
        h.Db.Locations.AddRange(parent,a,b);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var product=await h.Db.OutboundOrderDetails.Where(d=>d.Id==Guid.Parse(receipt.Case.ShipmentLineId)).Select(d=>d.ProductCd).SingleAsync();
        return new(h,new(),receipt.Case.Dimensions with {Lot=new("TRACKED","CAP-LOT","CAP-LOT",null)},product,
            new("LOCATION",warehouse,a.Id),new("LOCATION",warehouse,b.Id),parent.Id,Guid.NewGuid());
    }

    private static ReturnStockSpanV1 Segment(Cap.Share share,decimal start,decimal end)=>new(share.Original.Id,Text(start),Text(end));

    private static async Task<string> CapacityFootprint(Harness h)
    {
        var counts=await h.Db.Database.SqlQuery<string>($"""
            SELECT concat_ws('/',
              (SELECT count(*) FROM cp6_capacity_v1.operations WHERE tenant_id={h.Tenant}),
              (SELECT count(*) FROM cp6_capacity_v1.shares WHERE tenant_id={h.Tenant}),
              (SELECT count(*) FROM cp6_capacity_v1.used_ranges WHERE tenant_id={h.Tenant}),
              (SELECT sum(revision) FROM cp6_capacity_v1.domains WHERE tenant_id={h.Tenant}),
              (SELECT count(*) FROM cp6_stock_posting_v1.results WHERE tenant_id={h.Tenant}),
              (SELECT count(*) FROM cp6_stock_posting_v1.legs WHERE tenant_id={h.Tenant}),
              (SELECT count(*) FROM cp6_stock_posting_v1.pool_writes WHERE tenant_id={h.Tenant}),
              (SELECT count(*) FROM cp6_stock_posting_v1.outbox WHERE tenant_id={h.Tenant})) AS "Value"
            """).SingleAsync();
        return counts+"/"+await UseFootprint(h);
    }

    private async Task RejectConversion(FreeGroup g,StockPostingAuthorityV1 plan,StockCapacityProofV1 proof)
    {
        await g.Issue(plan,proof);
        var h=g.H;
        var before=await CapacityFootprint(h);
        var head=await g.Head();
        var pools=h.Db.Stocks.AsNoTracking().Where(s=>s.ProductCd==g.Product).OrderBy(s=>s.Id)
            .Select(s=>new {s.Id,s.WarehouseCd,s.LocationCd,s.PhysicalQty,s.AllocatedQty});
        var stock=await pools.ToArrayAsync();
        var failure=await Record.ExceptionAsync(()=>g.Post(plan));
        var after=await g.Head();
        output.WriteLine($"{plan.Manifest.PostingKind}，实物 {head.Physical} → {after.Physical}，修订 {head.Revision} → {after.Revision}，结果 {failure?.Message??"成功"}");
        var error=Assert.IsType<OrderPriceCorrectionException>(failure);
        Assert.Equal((422,"STOCK_CAPACITY_SOURCE_REQUIRED"),(error.Status,error.Message));
        Assert.Equal(stock,await pools.ToArrayAsync());
        Assert.Equal(head,after);
        Assert.Equal(before,await CapacityFootprint(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_conflicting_rate_same_root_domain_and_conversion()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,5,2);
        var head=await g.Head(a);
        Assert.Equal(Text(10),head.Physical);
        var plan=await g.Plan("MOVE",(g.A,g.B,[Segment(a,0,5)],5));
        var proof=g.Approve(plan,head,5,a);
        var source=proof.Legs.Single(l=>l.Side=="FROM");
        var target=proof.Legs.Single(l=>l.Side=="TO");
        var basis=Assert.Single(target.Basis);
        Assert.Equal(a.Conversion,Assert.Single(source.Basis).Fragment.Conversion);
        var wrong=basis with {Fragment=basis.Fragment with {Conversion=a.Conversion,Numerator=1,MetricQuantity=Text(5)}};
        await RejectConversion(g,plan,proof with {Legs=[source,target with {Basis=[wrong]}]});

        // 改正来源及上限后仍用原执行键，等值分数不能误拒。
        var corrected=g.Approve(plan,head,10,a);
        var equal=basis with {Fragment=basis.Fragment with {Conversion=a.Conversion,Numerator=4,Denominator=2}};
        await g.Issue(plan,corrected with {Legs=[source,target with {Basis=[equal]}]});
        var response=await g.Post(plan);
        Assert.Equal("SUCCEEDED",response.Status);
        Assert.Equal(head with {Revision="2"},await g.Head());
        Assert.Equal(5m,await h.Db.Stocks.Where(s=>s.LocationCd=="CAP-B").SumAsync(s=>s.PhysicalQty));
        Assert.Equal(FormalJson(response),FormalJson(await g.Post(plan)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_move_checks_digest_and_each_disjoint_segment_even_with_another_conversion()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,5,2);
        var head=await g.Head(a);
        var plan=await g.Plan("MOVE",(g.A,g.B,[Segment(a,0,2),Segment(a,3,5)],4));
        var proof=g.Approve(plan,head,10,a);
        var source=proof.Legs.Single(l=>l.Side=="FROM");
        var target=proof.Legs.Single(l=>l.Side=="TO");
        var first=target.Basis[0];
        var last=target.Basis[1];
        StockCapacityProofV1 WithLast(Cap.Evidence conversion,long rate)
        {
            var fragment=last.Fragment with {Conversion=conversion,Numerator=rate,MetricQuantity=Text(2*rate)};
            return proof with {Legs=[source,target with {Basis=[first,last with {Fragment=fragment}]}]};
        }
        await RejectConversion(g,plan,WithLast(a.Conversion with {Digest=GroupRef("PRODUCT").Digest},2));
        await RejectConversion(g,plan,WithLast(GroupRef("PRODUCT"),1));
        await RejectConversion(g,plan,WithLast(a.Conversion,1));
        await g.Issue(plan,WithLast(a.Conversion with {Version="2",Digest=GroupRef("PRODUCT").Digest},2));
        Assert.Equal("SUCCEEDED",(await g.Post(plan)).Status);
        Assert.Equal(head with {Revision="2"},await g.Head());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_transit_checks_registered_release_and_realized_obligation_against_receipt()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,6,2);
        var obligation=new Cap.Share(new("SIMULATED-IN","arrival","two"),"UNRECEIVED",GroupRef("SIMULATED-IN"),
            a.Uom,new(Text(100),Text(106)),Text(12),GroupRef("PRODUCT"),GroupRef("SIMULATED-IN"));
        var head=await g.Head(a,obligation);
        var dispatch=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,6)],6));
        var release=g.Approve(dispatch,head,24,a);
        var source=Assert.Single(release.Legs);
        var old=Assert.Single(source.Basis);
        var changed=old.Fragment with {Conversion=a.Conversion with {Digest=GroupRef("PRODUCT").Digest}};
        await RejectConversion(g,dispatch,release with {Legs=[source with {Basis=[old with {Fragment=changed}]}]});
        var forged=old with {Original=a with {CapacityQuantity=Text(6)},
            Fragment=old.Fragment with {Numerator=1,MetricQuantity=Text(6)}};
        await RejectConversion(g,dispatch,release with {Legs=[source with {Basis=[forged]}]});
        await g.Issue(dispatch,release);
        Assert.Equal("SUCCEEDED",(await g.Post(dispatch)).Status);
        var inTransit=await g.Head();
        Assert.Equal((Text(0),Text(12)),(inTransit.Physical,inTransit.Unreceived));

        // 分收只核发出区间的相交部分。未收采用原义务坐标，不把它当作 Root 坐标。
        var receive=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,1,5)],4));
        var proof=g.Approve(receive,inTransit,24,a);
        var target=Assert.Single(proof.Legs);
        var actual=Assert.Single(target.Basis);
        StockCapacityProofV1 Arrival(StockCapacityBasisV1 item)=>proof with {Legs=[target with {Basis=[item]}]};
        await RejectConversion(g,receive,Arrival(actual with
            {Fragment=actual.Fragment with {Numerator=1,MetricQuantity=Text(4)}}));
        var matched=actual with {Original=obligation,Fragment=actual.Fragment with
            {Kind="REALIZE_UNRECEIVED",Prior=obligation.Key,PriorRange=new(Text(101),Text(105))}};
        await RejectConversion(g,receive,Arrival(matched with
            {Fragment=matched.Fragment with {PriorRange=new(Text(101),Text(103))}}));
        await RejectConversion(g,receive,Arrival(matched with
            {Fragment=matched.Fragment with {Conversion=obligation.Conversion with {Digest=GroupRef("PRODUCT").Digest}}}));
        await g.Issue(receive,Arrival(matched));
        Assert.Equal("SUCCEEDED",(await g.Post(receive)).Status);
        var after=await g.Head();
        Assert.Equal((Text(8),Text(4),Text(12)),(after.Physical,after.Unreceived,after.Total));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_transit_new_domain_compares_all_segments_of_one_conversion_exactly()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,5,2);
        var dispatch=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,5)],5));
        await g.Issue(dispatch,g.Approve(dispatch,null,null));
        await g.Post(dispatch);
        // 发出时没有登记指标。实收侧不能靠彼此矛盾的两个 KNOWN_NONE 片段制造两种比例。
        var head=await g.Head();
        var receive=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,2),Segment(a,3,5)],4));
        var proof=g.Approve(receive,head,10,a);
        var leg=Assert.Single(proof.Legs);
        var first=leg.Basis[0];
        var last=leg.Basis[1];
        StockCapacityProofV1 Rates(long n,long d,decimal amount)
        {
            var left=first with {Fragment=first.Fragment with
                {Numerator=8_000_000_000_000_000_000,Denominator=4_000_000_000_000_000_000}};
            var right=last with {Fragment=last.Fragment with
                {Conversion=left.Fragment.Conversion,Numerator=n,Denominator=d,MetricQuantity=Text(amount)}};
            return proof with {Legs=[leg with {Basis=[left,right]}]};
        }
        await RejectConversion(g,receive,Rates(1,1,2));
        await g.Issue(receive,Rates(4,2,4));
        Assert.Equal("SUCCEEDED",(await g.Post(receive)).Status);
        Assert.Equal(Text(8),(await g.Head()).Physical);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_parent_two_rates_full_native_limits_zero_and_retry()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,4,2);
        var b=await g.Receive(g.B,6,1);
        var before=await g.Head(a,b);
        Assert.Equal(Text(14),before.Total);
        var plan=await g.Plan("MOVE",(g.A,g.B,[Segment(a,0,4)],4),(g.B,g.A,[Segment(b,0,6)],6));
        await h.Db.Locations.Where(l=>l.Id==g.Parent).ExecuteUpdateAsync(s=>s.SetProperty(l=>l.CapacityQty,10m));
        await h.Db.Locations.Where(l=>l.Id==g.A.LocationId || l.Id==g.B.LocationId)
            .ExecuteUpdateAsync(s=>s.SetProperty(l=>l.CapacityQty,6m));
        var footprint=await CapacityFootprint(h);
        await g.Issue(plan,g.Approve(plan,before,0,a,b));
        await RsvError("CAPACITY_LIMIT_EXCEEDED",()=>g.Post(plan));
        var proof=g.Approve(plan,before,200,a,b);
        await g.Issue(plan,proof);
        await h.Db.Locations.Where(l=>l.Id==g.Parent).ExecuteUpdateAsync(s=>s.SetProperty(l=>l.ReservedCapacityQty,1m));
        await RsvError("STOCK_LOCATION_CAPACITY_EXCEEDED",()=>g.Post(plan));
        await h.Db.Locations.Where(l=>l.Id==g.Parent).ExecuteUpdateAsync(s=>s.SetProperty(l=>l.ReservedCapacityQty,0m));
        g.Source.AbortOnce="FINAL";
        await Assert.ThrowsAsync<InvalidOperationException>(()=>g.Post(plan));
        Assert.Equal(footprint,await CapacityFootprint(h));
        g.Source.AbortOnce="40001";
        var response=await g.Post(plan);
        Assert.Equal(3,g.Source.Decisions-2);
        Assert.Equal(4,response.Result!.CapacityTransitions!.Length);
        Assert.Equal(before with {Revision="3"},await g.Head());
        Assert.Equal(FormalJson(response),FormalJson(await g.Post(plan)));
        Assert.Equal(6m,await h.Db.Stocks.Where(s=>s.LocationCd=="CAP-A").SumAsync(s=>s.PhysicalQty));
        Assert.Equal(4m,await h.Db.Stocks.Where(s=>s.LocationCd=="CAP-B").SumAsync(s=>s.PhysicalQty));
        g.Source.Plans[plan.Intent.Id]=Declare(plan,proof with {Approval=GroupRef(g.Source.Producer)});
        await RsvError("SAME_KEY_DIFFERENT_PAYLOAD",()=>g.Post(plan));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_gaps_release_exact_group_shares_and_dispatch_receive()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,10,1);
        // 历史谱系可以保留大写 UUID。持久键用原文，核对根身份按值比较。
        a=a with {Key=a.Key with {Lineage=a.Key.Lineage.ToUpperInvariant()}};
        var head=await g.Head(a);
        var first=await g.Plan("MOVE",(g.A,g.B,[Segment(a,0,2),Segment(a,4,6)],4));
        await g.Issue(first,g.Approve(first,head,null,a));
        g.Source.AbortOnce="40P01";
        var response=await g.Post(first);
        Assert.Equal(3,g.Source.Decisions);
        var refs=response.Result!.CapacityTransitions!;
        Assert.Equal(4,refs.Length);
        var op=Assert.Single(refs.Select(x=>x.OperationKey).Distinct());
        var rows=await h.Db.Database.SqlQuery<decimal>($"""
            SELECT range_from AS "Value" FROM cp6_capacity_v1.used_ranges WHERE tenant_id={h.Tenant}
              AND sandbox_id={g.Sandbox} ORDER BY range_from
            """).ToArrayAsync();
        Assert.Equal(new[]{0m,4m},rows);
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        var locator=refs.First(r=>r.Location==g.B.LocationId);
        Task<Cap.Share> Find(ReturnStockCapacityRefV1 entry,decimal from,decimal to)=>owner.ExecuteAsync(
            OperationsOwnerV1.Stock,"query",false,(access,t)=>stock.ReadSourceGroupShareWithinOwnerAsync(access,g.Source,
                first.Intent.Id,entry,first.Lines.Single().LineKey,new(Text(from),Text(to)),t),default);
        var target=new[]{await Find(locator,0,1),await Find(locator,4,6)};
        await RsvError("STOCK_ORIGINAL_NOT_FOUND",()=>Find(locator,1,5));
        await RsvError("STOCK_ORIGINAL_NOT_FOUND",()=>Find(locator with {Location=g.A.LocationId},0,1));
        g.Source.Visible=false;
        await RsvError("STOCK_ORIGINAL_NOT_FOUND",()=>Find(locator,0,1));
        g.Source.Visible=true;
        Assert.Equal(2,target.Select(s=>s.Key).Distinct().Count());
        Assert.All(target,s=>Assert.NotEqual(op,s.Key.Share));
        var dispatch=await g.Plan("TRANSIT_DISPATCH",(g.B,null,[Segment(a,0,1),Segment(a,4,6)],3));
        await g.Issue(dispatch,g.Approve(dispatch,await g.Head(),0,target));
        await RsvError("CAPACITY_LIMIT_EXCEEDED",()=>g.Post(dispatch));
        await g.Issue(dispatch,g.Approve(dispatch,await g.Head(),10,target));
        await g.Post(dispatch);
        Assert.Equal(Text(7),(await g.Head()).Physical);
        var receive=await g.Plan("TRANSIT_RECEIVE",(null,g.A,[Segment(a,0,1),Segment(a,4,6)],3));
        await g.Issue(receive,g.Approve(receive,await g.Head(),10));
        await g.Post(receive);
        Assert.Equal((Text(10),Text(0)),((await g.Head()).Physical,(await g.Head()).Unreceived));
        var rest=await g.Plan("MOVE",(g.A,g.B,[Segment(a,2,4)],2));
        var legacy=g.Approve(rest,await g.Head(),null,a);
        legacy=legacy with {Sets=legacy.Sets.Select(s=>s with {Metrics=s.Metrics.Select(m=>
            m with {Kind="LEGACY_UNLIMITED",LegacyZero=GroupRef("WMS-MASTER-01",s.Location)}).ToArray()}).ToArray()};
        await g.Issue(rest,legacy);
        await g.Post(rest);
        Assert.Equal(Text(10),(await g.Head()).Physical);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_missing_source_wrong_endpoint_metric_rule_or_measure_never_downgrades()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,10,1);
        var head=await g.Head(a);
        var plan=await g.Plan("MOVE",(g.A,g.B,[Segment(a,0,10)],10));
        var proof=g.Approve(plan,head,10,a);
        var authority=await g.Issue(plan,proof);
        var posted=g.Source.Plans[plan.Intent.Id];
        var line=posted.Lines.Single();
        var sourceCut=line.Capacity!.Single(x=>x.Side=="FROM");
        var to=line.Capacity!.Single(x=>x.Side=="TO");
        var f=sourceCut.Fragments.Single();
        var before=await CapacityFootprint(h);
        async Task Reject(StockPostingAuthorityV1 bad)
        {
            g.Source.Plans[plan.Intent.Id]=bad;
            var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>g.Post(plan));
            Assert.True(error.Message=="STOCK_CAPACITY_SOURCE_REQUIRED",
                $"应拒绝残缺依据，实际 {error.Message}，内层类型 {error.InnerException?.GetType().Name}");
        }
        await Reject(posted with {CapacityGroup=null});
        g.Source.CapacityGroups=null;
        await Reject(posted);
        g.Source.CapacityGroups=authority;
        await Reject(posted with {Scope=posted.Scope with {Sandbox=Guid.NewGuid()}});
        foreach(var cuts in new StockCapacityCutV1[][] {
            [],[sourceCut],[sourceCut,sourceCut],[sourceCut,to with {Domain=g.Domain with {LocationId=g.B.LocationId}}],
            [sourceCut,to with {Condition=to.Condition with {Limit=Text(100)}}],
            [sourceCut with {Fragments=[f with {Root=Guid.NewGuid()}]},to],
            [sourceCut with {Fragments=[f with {Numerator=2}]},to],
            [sourceCut with {Fragments=[f with {Relation=f.Relation with {Owner="OTHER"}}]},to],
            [sourceCut with {Fragments=[f with {Conversion=f.Conversion with {Version="2"}}]},to],
            [sourceCut with {Fragments=[f with {Conversion=f.Conversion with {Digest=""}}]},to],
            [sourceCut with {Fragments=[f with {Conversion=null!}]},to]})
            await Reject(posted with {Lines=[line with {Capacity=cuts}]});
        var parent=proof.Sets.Single(x=>x.Location==g.Parent);
        var rule=parent.Metrics.Single();
        var leg=proof.Legs[0];
        var basis=leg.Basis.Single();
        foreach(var bad in new[]{
            proof with {Sets=proof.Sets.Where(s=>s.Location!=g.B.LocationId).ToArray()},
            proof with {Sets=proof.Sets.Where(s=>s.Location!=g.Parent).ToArray()},
            proof with {Legs=[leg]},
            proof with {Legs=[leg with {Location=g.B.LocationId},proof.Legs[1]]},
            proof with {Sets=proof.Sets.Select(s=>s==parent?s with {MetricSet=null!}:s).ToArray()},
            proof with {Legs=[leg with {Basis=[basis with {Original=a with {Original=a.Original with {Id=Guid.NewGuid()}}}]},proof.Legs[1]]}})
        {
            await authority.Publish(h.Db,bad);
            await Reject(posted);
        }
        foreach(var bad in new[]{rule with {Kind="UNKNOWN"},rule with {Kind="LEGACY_UNLIMITED",Condition=rule.Condition with {Limit=null}},
            rule with {Kind="UNLIMITED"},rule with {Mapping=rule.Mapping with {Owner="OTHER"}}})
        {
            var proposal=proof with {Sets=proof.Sets.Select(s=>s==parent?s with {Metrics=[bad]}:s).ToArray()};
            await authority.Publish(h.Db,proposal);
            await Reject(Declare(plan,proposal));
        }
        var empty=g.Approve(plan,null,null);
        await authority.Publish(h.Db,empty);
        await Reject(Declare(plan,empty));
        Assert.Equal(before,await CapacityFootprint(h));
        await g.Issue(plan,proof);
        var receipt=await g.Post(plan);
        Assert.Equal("SUCCEEDED",receipt.Status);
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        Task<ReturnStockResponseV1> Read(Guid id)=>owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (access,t)=>stock.ReadSourceCommandWithinOwnerAsync(access,g.Source,id,t),default);
        Assert.Equal(FormalJson(receipt),FormalJson(await Read(plan.Intent.Id)));
        g.Source.Visible=false;
        foreach(var id in new[]{plan.Intent.Id,Guid.NewGuid()})
        {
            var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Read(id));
            Assert.Equal((404,"STOCK_ORIGINAL_NOT_FOUND"),(error.Status,error.Message));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_empty_set_rule_race_final_fence_and_committed_only_lookup()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,10,1);
        var plan=await g.Plan("MOVE",(g.A,g.B,[Segment(a,0,10)],10));
        var proof=g.Approve(plan,null,null);
        var source=await g.Issue(plan,proof);
        var before=await CapacityFootprint(h);
        await using var peer=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        var changed=proof with {Sets=proof.Sets.Select(s=>s with {MetricSet=GroupRef("WMS-MASTER-01")}).ToArray()};
        source.Before=async (_,phase)=>{if(phase==StockCapacityPhaseV1.Hold)await source.Publish(peer,changed);};
        await RsvError("CAPACITY_RULE_CHANGED",()=>g.Post(plan));
        await source.Publish(h.Db,proof);
        source.Before=async (db,phase)=>{if(phase==StockCapacityPhaseV1.Final)await source.Publish(db,proof);};
        await RsvError("STOCK_CAPACITY_SOURCE_REQUIRED",()=>g.Post(plan));
        source.Before=null;
        Assert.Equal(before,await CapacityFootprint(h));
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        var rollback=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.ExecuteAsync<int>(OperationsOwnerV1.Stock,"query",true,async (access,t)=>
        {
            var tx=h.Db.Database.CurrentTransaction!;
            await tx.CreateSavepointAsync("group",t);
            var result=await stock.PostSourceWithinOwnerAsync(access,g.Source,plan.Intent,plan.Intent.Id,t);
            Assert.Null(result.Result!.CapacityTransitions);
            Task Read()=>stock.ReadSourceCommandWithinOwnerAsync(access,g.Source,plan.Intent.Id,t);
            await RsvError("STOCK_ORIGINAL_NOT_FOUND",Read);
            await tx.ReleaseSavepointAsync("group",t);
            await RsvError("STOCK_ORIGINAL_NOT_FOUND",Read);
            throw new RollbackCapacityProbe();
        },default));
        Assert.Equal("AUTHORITY_FENCE_UNAVAILABLE",rollback.Message);
        Assert.IsType<RollbackCapacityProbe>(rollback.InnerException);
        Assert.Equal(before,await CapacityFootprint(h));
        h.Db.ChangeTracker.Clear();
        var ok=await g.Post(plan,peer);
        Assert.Null(ok.Result!.CapacityTransitions);
        Assert.Equal(FormalJson(ok),FormalJson(await g.Post(plan,peer)));
    }

    private sealed class RollbackCapacityProbe : Exception;

    [CurrentPermissionPostgresFact]
    public async Task WP1059_limited_zero_all_leave_and_competing_products_share_one_head()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var second=g with {Source=new(),Product=g.Product+"2",Dimensions=g.Dimensions with
        {
            ProductRef=g.Dimensions.ProductRef with {Id="OTHER-PRODUCT"},
            Lot=new("TRACKED","CAP-LOT2","CAP-LOT2",null)
        }};
        var a=await g.Receive(g.A,8,1);
        var b=await second.Receive(g.B,8,1);
        var head=await g.Head(a,b);
        var dispatch=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,8)],8));
        await g.Issue(dispatch,g.Approve(dispatch,head,8,a));
        await g.Post(dispatch);
        var other=await second.Plan("TRANSIT_DISPATCH",(g.B,null,[Segment(b,0,8)],8));
        await second.Issue(other,second.Approve(other,await g.Head(),0,b));
        await second.Post(other);
        var zero=await g.Head();
        Assert.Equal(Text(0),zero.Total);
        var first=await g.Plan("TRANSIT_RECEIVE",(null,g.A,[Segment(a,0,8)],8));
        var next=await second.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(b,0,8)],8));
        await g.Issue(first,g.Approve(first,zero,8));
        await second.Issue(next,second.Approve(next,zero,8));
        await using var peer=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        var attempts=await Task.WhenAll(Record.ExceptionAsync(()=>g.Post(first)),Record.ExceptionAsync(()=>second.Post(next,peer)));
        Assert.Single(attempts,x=>x==null);
        var failure=Assert.IsType<OrderPriceCorrectionException>(Assert.Single(attempts,x=>x!=null));
        Assert.Equal("CAPACITY_REVISION_CONFLICT",failure.Message);
        var last=await g.Head();
        Assert.Equal((Text(8),"5"),(last.Total,last.Revision));
    }

    private sealed class GroupLockCount : DbCommandInterceptor
    {
        internal int Total { get; private set; }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData eventData,
            InterceptionResult<int> result,CancellationToken cancellationToken=default)
        {
            if(command.CommandText.Contains("SELECT pg_advisory_xact_lock(",StringComparison.Ordinal)) Total++;
            return base.NonQueryExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    private sealed class SecondPoolFailure : DbCommandInterceptor
    {
        internal int Remaining;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData eventData,
            InterceptionResult<int> result,CancellationToken cancellationToken=default)
        {
            if(Remaining>0 && command.CommandText.Contains("INSERT INTO cp6_stock_posting_v1.pool_writes",StringComparison.Ordinal)
                && --Remaining==0) throw new InvalidOperationException("模拟目标库存写入失败");
            return base.NonQueryExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_target_write_failure_rolls_back_and_matched_arrival_uses_one_obligation()
    {
        var fail=new SecondPoolFailure();
        await using var h=await Seed(fail);
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,10,1);
        var obligation=new Cap.Share(new("SIMULATED-IN","arrival","one"),"UNRECEIVED",GroupRef("SIMULATED-IN"),
            a.Uom,new(Text(100),Text(104)),Text(4),GroupRef("PRODUCT"),GroupRef("SIMULATED-IN"));
        var head=await g.Head(a,obligation);
        var move=await g.Plan("MOVE",(g.A,g.B,[Segment(a,0,4)],4));
        await g.Issue(move,g.Approve(move,head,14,a));
        var before=await CapacityFootprint(h);
        var approved=g.Source.Plans[move.Intent.Id];
        g.Source.Plans[move.Intent.Id]=approved with {Scope=approved.Scope with {Tenant=Guid.NewGuid()}};
        await RsvError("SOURCE_BINDING_MISMATCH",()=>g.Post(move));
        g.Source.Plans[move.Intent.Id]=approved with {Scope=approved.Scope with {Environment=Guid.NewGuid()}};
        await RsvError("STOCK_ORIGINAL_NOT_FOUND",()=>g.Post(move));
        g.Source.Plans[move.Intent.Id]=approved;
        fail.Remaining=2;
        var failure=await Assert.ThrowsAsync<InvalidOperationException>(()=>g.Post(move));
        Assert.Equal("模拟目标库存写入失败",failure.Message);
        Assert.Equal(0,fail.Remaining);
        Assert.Equal(before,await CapacityFootprint(h));
        Assert.Equal(head,await g.Head());
        Assert.Equal(10m,await h.Db.Stocks.Where(s=>s.LocationCd=="CAP-A").SumAsync(s=>s.PhysicalQty));
        Assert.False(await h.Db.Stocks.AnyAsync(s=>s.LocationCd=="CAP-B"));
        var moved=await g.Post(move);
        Assert.Equal(2,moved.Result!.RelatedMovementIds.Length);
        var audit=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_stock_posting_v1.outbox WHERE tenant_id={h.Tenant}
              AND owner='WMS-STOCK-01' AND terminal_id={moved.OperationId} AND event_type='STOCK_QUANTITY_POSTED'
            """).SingleAsync();
        using var payload=JsonDocument.Parse(audit);
        Assert.Equal(move.Intent.Id,payload.RootElement.GetProperty("command").GetGuid());
        Assert.Equal(moved.Result.SemanticDigest,payload.RootElement.GetProperty("semanticDigest").GetString());
        Assert.Equal(moved.Result.RelatedMovementIds,payload.RootElement.GetProperty("movements").Deserialize<Guid[]>());
        var after=await g.Head();
        Assert.Equal((Text(10),Text(4)),(after.Physical,after.Unreceived));
        var dispatch=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,4,8)],4));
        await g.Issue(dispatch,g.Approve(dispatch,after,14,a));
        var sent=await g.Post(dispatch);
        var receive=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,4,8)],4));
        var proof=g.Approve(receive,await g.Head(),10);
        var leg=Assert.Single(proof.Legs);
        var basis=Assert.Single(leg.Basis);
        var pair=new StockTransitPairV1(sent.OperationId,dispatch.Lines.Single().LineKey,new(Text(4),Text(8)),obligation.Range);
        var matched=Paired(basis,a,obligation,pair,100,104);
        await g.Issue(receive,proof with {Legs=[leg with {Basis=[matched]}]});
        var receipt=await g.Post(receive);
        Assert.Equal(FormalJson(receipt),FormalJson(await g.Post(receive)));
        var final=await g.Head();
        Assert.Equal((Text(10),Text(0),"5"),(final.Physical,final.Unreceived,final.Revision));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_both_orders_reuse_root_and_reacquire_after_savepoint()
    {
        var count=new GroupLockCount();
        await using var h=await Seed(count);
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,10,1);
        var head=await g.Head(a);
        var plan=await g.Plan("MOVE",(g.A,g.B,[Segment(a,0,10)],10));
        var proof=g.Approve(plan,head,10,a);
        await g.Issue(plan,proof);
        var owner=FormalRmaAuthority(h);
        await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,async (access,t)=>
        {
            var tx=h.Db.Database.CurrentTransaction!;
            var held=await g.Source.HoldCurrentAsync(h.Db,access,plan.Intent,t);
            var cut=StockPostingProviderV1.Validate(h.Db,access,g.Source,plan.Intent,held!);
            var other=cut with {Canonical=new(cut.Canonical.Producer,"second"),Transport=new(cut.Canonical.Producer,"second")};
            var effects=StockPostingLegsV1.Plan(plan.Manifest,plan.Request,plan.Conversions);
            int? first=null;
            foreach(var reverse in new[]{false,true})
            {
                await tx.CreateSavepointAsync("locks",t);
                var start=count.Total;
                StockPostingSourceCutV1[] order=reverse?[other,cut]:[cut,other];
                await StockPostingSourceLedgerV1.Precollect(h.Db,order,t);
                var acquired=count.Total-start;
                // 两个执行、一个 Root、一片叶、一个额度。重复经过两个参加者时不再加锁。
                Assert.Equal(5,acquired);
                first??=acquired;
                Assert.Equal(first.Value,acquired);
                foreach(var part in order) await StockPostingSourceLedgerV1.Hold(h.Db,[part],(_,_)=>Task.FromResult(true),t);
                Assert.Equal(start+acquired,count.Total);
                var group=await StockCapacityGroupV1.Collect(h.Db,access,g.Source,held!,t);
                var refs=await group!.Apply(effects,Guid.NewGuid(),await StockCommittedCutV1.Capture(h.Db,t),t);
                Assert.Equal(2,refs.Length);
                Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM cp6_capacity_v1.operations
                    WHERE tenant_id={h.Tenant} AND result_digest={refs[0].Digest}
                    """).SingleAsync(t));
                await tx.RollbackToSavepointAsync("locks",t);
                await tx.ReleaseSavepointAsync("locks",t);
            }
            return 0;
        },default);
        Assert.Equal(head,await g.Head());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_second_domain_denial_rolls_back_first_and_preserves_claims()
    {
        await using var h=await Seed();
        var c=await GroupSetup(h);
        var opening=await ApproveSwap(h.Db,c,false,44);
        var f=c.At(h.Db);
        var batch=c.Batch(await c.Register());
        await f.Call("usePrepare",batch);
        await f.Call("useProtect",batch);
        SourceUnknown(c);
        var initial=c.Quantity.Plans[c.Plan.Id];
        var proof=opening.Proof;
        var last=opening.Heads.Keys.OrderBy(d=>Cap.GroupDigest(new {d.WarehouseId,d.LocationId,Metric=d.Metric.Id}),
            StringComparer.Ordinal).Last();
        var limited=proof with {Sets=proof.Sets.Select(s=>s with {Metrics=s.Metrics.Select(m=>m.Domain==last?
            m with {Condition=m.Condition with {Limit=Text(43)}}:m).ToArray()}).ToArray()};
        await opening.Source.Publish(h.Db,limited);
        c.Quantity.Plans[c.Plan.Id]=Declare(initial,limited);
        var before=await CapacityFootprint(h);
        await RsvError("CAPACITY_LIMIT_EXCEEDED",()=>c.Post(h.Db));
        Assert.Equal(before,await CapacityFootprint(h));
        await f.AssertStock(15);
        await opening.Source.Publish(h.Db,proof);
        c.Quantity.Plans[c.Plan.Id]=initial;
        Assert.Equal(6,(await c.Post(h.Db)).Result!.RelatedMovementIds.Length);
    }

    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WP1059_transfer_reverse_two_claims_requires_roster_and_capacity(bool replaceRoster)
    {
        await using var h=await Seed();
        var move=await GroupSetup(h,reverseLines:true,registeredTransfer:true);
        var roster=await RosterSetup(move.A,move);
        var signed=await roster.Sign();
        var opening=await ApproveSwap(h.Db,move,true,88);
        var plan=move.Quantity.Plans[move.Plan.Id];
        Assert.Equal("TRANSFER",plan.Canonical.Producer);
        Assert.Equal(move.B.Claim,Assert.Single(plan.Lines[0].Claims).ClaimId);
        Assert.Equal(new[]{4m,5m,6m},move.Source.Stage!.Selection.Select(e=>e.To.Delta).Order());
        var f=roster.Live.F;
        var first=await f.Call("use",move.Inputs[0]);
        var second=await f.Call("use",move.Inputs[1]);
        var batch=move.Batch(second,first);
        var ready=await f.Call("usePrepare",batch);
        var groupDigest=ready.GetProperty("groupDigest").GetString();
        Assert.False(string.IsNullOrEmpty(groupDigest));
        Assert.Equal(groupDigest,(await f.Call("useProtect",batch)).GetProperty("groupDigest").GetString());
        SourceUnknown(move);

        Task<ReturnStockResponseV1> Post(CP6Context db)
        {
            var owner=FormalRmaAuthority(h with {Db=db});
            var stock=new StockMovementService(db,new WmsSequenceService(db),owner:owner);
            var source=new DownstreamSource(move.Quantity,roster.At(db).Authority);
            return owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,(access,t)=>
                stock.PostSourceWithinOwnerAsync(access,source,move.Plan,move.Plan.Id,t),default);
        }

        var proof=opening.Proof;
        if(replaceRoster)
        {
            var next=await roster.Registry.Write(Guid.NewGuid(),roster.Issue(signed.Change.Registrations,signed.Reference));
            Assert.NotEqual(signed.Reference,next.Reference);
        }
        else
        {
            var limited=proof with {Sets=proof.Sets.Select(s=>s with {Metrics=s.Metrics.Select(m=>
                m with {Condition=m.Condition with {Limit=Text(87)}}).ToArray()}).ToArray()};
            await opening.Source.Publish(h.Db,limited);
            move.Quantity.Plans[move.Plan.Id]=Declare(plan,limited);
        }
        var before=await CapacityFootprint(h);
        var pools=h.Db.Stocks.AsNoTracking().Where(s=>move.A.F.Rows.Contains(s.Id)).OrderBy(s=>s.Id)
            .Select(s=>new {s.Id,s.PhysicalQty,s.AllocatedQty});
        var initial=await pools.ToArrayAsync();
        var reason=replaceRoster?"USE_FENCE_CHANGED":"CAPACITY_LIMIT_EXCEEDED";
        await RsvError(reason,()=>Post(h.Db));
        Assert.Equal(before,await CapacityFootprint(h));
        Assert.Equal(initial,await pools.ToArrayAsync());
        Assert.Equal(0,move.Quantity.Decisions);
        output.WriteLine($"反序 4＋6 和 5，{reason}，写集保持 {before}");
        if(replaceRoster)return;

        await opening.Source.Publish(h.Db,proof);
        move.Quantity.Plans[move.Plan.Id]=plan;
        var response=await Post(h.Db);
        Assert.Equal("SUCCEEDED",response.Status);
        Assert.Equal(6,response.Result!.RelatedMovementIds.Length);
        Assert.Equal(6,response.Result.CapacityTransitions!.Length);
        Assert.Single(response.Result.CapacityTransitions.Select(x=>x.OperationKey).Distinct());
        await using var peer=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        var bytes=await peer.Database.SqlQuery<byte[]>($"""
            SELECT original_intent AS "Value" FROM cp6_stock_posting_v1.results
            WHERE tenant_id={h.Tenant} AND terminal_id={response.OperationId} AND command_id={move.Plan.Id}
            """).SingleAsync();
        using var original=JsonDocument.Parse(bytes);
        var saved=original.RootElement;
        Assert.Equal(groupDigest,saved.GetProperty("reservationGroupDigest").GetString());
        Assert.Equal(FormalJson(proof),FormalJson(saved.GetProperty("capacityGroup").Deserialize<StockCapacityProofV1>(RmaFormalStoreV1.Json)!));
        var header=await peer.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_reservation_v1.entries WHERE tenant_id={h.Tenant}
            AND step='useGroup' AND producer='TRANSFER' AND source_id={move.Inputs[0].ExecutionIdentity.Id}
            """).SingleAsync();
        var frozen=JsonSerializer.Deserialize<RsvUseGroup>(header,RmaFormalStoreV1.Json)!;
        Assert.Equal(groupDigest,frozen.Digest);
        Assert.Equal(signed.Reference,frozen.Roster);
        Assert.Equal(2,frozen.Stage.Claims.Length);
        var after=await CapacityFootprint(h);
        Assert.Equal(FormalJson(response),FormalJson(await Post(peer)));
        Assert.Equal(after,await CapacityFootprint(h));
        Assert.Equal(1,move.Quantity.Decisions);
        await f.AssertStock(15);
        output.WriteLine("原键更正成功，6 条容量引用共用一项操作，组摘要关联两份占用和原名册，换连接重放写集不变。");
    }

    private static StockCapacityProofV1 WithBasis(StockCapacityProofV1 proof,
        Func<StockCapacityBasisV1,StockCapacityBasisV1> map) =>
        proof with { Legs=proof.Legs.Select(l=>l with {Basis=l.Basis.Select(map).ToArray()}).ToArray() };

    [CurrentPermissionPostgresFact]
    public async Task WP1059_transit_exact_eighth_place_two_dispatches_and_split_receipts()
    {
        var probe=new TransitQueryProbe();
        await using var h=await Seed(probe);
        var g=await FreeSetup(h);
        var a=(await g.Receive(g.A,12,1)) with {CapacityQuantity=Text(4.00000002m)};
        var initial=await g.Head(a);
        await using var peer=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        await peer.Database.OpenConnectionAsync();
        var oldCut=await StockCommittedCutV1.Capture(peer,default);
        // 每两件 0.66666667 KG。单件四舍五入到八位不再精确，偶数件可精确表达。
        StockCapacityProofV1 Exact(StockCapacityProofV1 proof,decimal qty) =>
            WithBasis(proof,b=>b with {Fragment=b.Fragment with {
                Conversion=a.Conversion,Numerator=66_666_667,Denominator=200_000_000,
                MetricQuantity=Text(qty*0.333333335m)}});
        foreach(var start in new[]{0,6})
        {
            var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,start,start+6)],6));
            await g.Issue(send,Exact(g.Approve(send,await g.Head(),5,a),6));
            Assert.Equal("SUCCEEDED",(await g.Post(send)).Status);
        }
        Assert.Equal(Text(0),(await g.Head()).Physical);
        var one=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,1)],1));
        var rounded=WithBasis(g.Approve(one,await g.Head(),5),b=>b with {Fragment=b.Fragment with {
            Conversion=a.Conversion,Numerator=33_333_334,Denominator=100_000_000,MetricQuantity=Text(0.33333334m)}});
        var groups=StockCapacityGroupV1.Groups(Guid.NewGuid(),one.Canonical,rounded);
        var effects=StockPostingLegsV1.Plan(one.Manifest,one.Request,one.Conversions);
        Assert.False(await Cap.CheckTransitReceipts(peer,g.Space,groups,effects,oldCut,default));
        var now=await StockCommittedCutV1.Capture(peer,default);
        var mismatch=await Assert.ThrowsAsync<InvalidOperationException>(()=>Cap.CheckTransitReceipts(peer,g.Space,groups,effects,now,default));
        Assert.Equal("CAPACITY_SHARE_MISMATCH",mismatch.Message);
        output.WriteLine("双连接，发出前切点不见该释放，发出后切点识别错误比例。");
        await RejectConversion(g,one,rounded);
        foreach(var start in new[]{4,0,8})
        {
            var receive=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,start,start+4)],4));
            var proof=Exact(g.Approve(receive,await g.Head(),5),4);
            if(start==4) await RejectConversion(g,receive,WithBasis(proof,b=>b with {Fragment=b.Fragment with {
                Numerator=33_333_333,Denominator=100_000_000,MetricQuantity=Text(1.33333332m)}}));
            await g.Issue(receive,proof);
            var response=await g.Post(receive);
            Assert.Equal("SUCCEEDED",response.Status);
            Assert.Equal(FormalJson(response),FormalJson(await g.Post(receive)));
            output.WriteLine($"实收 [{start},{start+4})，域实物 {(await g.Head()).Physical}");
        }
        Assert.Equal(initial with {Revision="6"},await g.Head());
        Assert.Equal(12m,await h.Db.Stocks.Where(s=>s.LocationCd=="CAP-B").SumAsync(s=>s.PhysicalQty));
        await TransitReleasePlans(h,probe);
        // 在原沙箱再发一批，另一沙箱不得核销这条在途持有量。
        var next=await g.Receive(g.A,2,2);
        var sendNext=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(next,0,2)],2));
        await g.Issue(sendNext,g.Approve(sendNext,await g.Head(next),10,next));
        Assert.Equal("SUCCEEDED",(await g.Post(sendNext)).Status);
        var other=g with {Sandbox=Guid.NewGuid()};
        var stray=await other.Plan("TRANSIT_RECEIVE",(null,other.B,[Segment(next,0,2)],2));
        var sandboxHead=await other.Head();
        await other.Issue(stray,other.Approve(stray,sandboxHead,2));
        var before=await CapacityFootprint(h);
        var failure=await Record.ExceptionAsync(()=>other.Post(stray));
        var after=await other.Head();
        output.WriteLine($"同租户、环境、账户，另一沙箱接收 2 件。原沙箱发出 4 KG，实收申报 2 KG。结果 {failure?.Message??"成功"}，接收域 {sandboxHead.Physical} → {after.Physical}，写集 {before} → {await CapacityFootprint(h)}");
        var rejected=Assert.IsType<OrderPriceCorrectionException>(failure);
        Assert.Equal((422,"STOCK_CAPACITY_SOURCE_REQUIRED"),(rejected.Status,rejected.Message));
        Assert.Equal(sandboxHead,after);
        Assert.Equal(before,await CapacityFootprint(h));
        var corrected=stray with {Scope=stray.Scope with {Sandbox=g.Sandbox}};
        await g.Issue(corrected,g.Approve(corrected,await g.Head(),10,next));
        Assert.Equal("SUCCEEDED",(await g.Post(corrected)).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_transit_legacy_dispatch_then_group_receipt_same_registered_domain()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,5,2);
        // 旧接口只读端点的域，故以实际来源 A 为锚。实收时 B 的指标映射到该共享域。
        var leaf=g with {Parent=g.A.LocationId};
        var head=await leaf.Head(a);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,5)],5));
        var version=GroupRef("PRODUCT");
        var basis=WithBasis(leaf.Approve(send,head,10,a),b=>b with {Fragment=b.Fragment with {Conversion=version}});
        var legacy=Declare(send,basis) with {CapacityGroup=null};
        Assert.Null(g.Source.CapacityGroups);
        g.Source.Plans[send.Intent.Id]=legacy;
        var sent=await g.Post(send);
        Assert.Equal("SUCCEEDED",sent.Status);
        Assert.Single(sent.Result!.CapacityTransitions!);
        var empty=await leaf.Head();
        Assert.Equal((Text(0),"2"),(empty.Physical,empty.Revision));
        var used=await h.Db.Database.SqlQuery<decimal>($"""
            SELECT capacity_quantity AS "Value" FROM cp6_capacity_v1.used_ranges
            WHERE tenant_id={h.Tenant} AND sandbox_id={g.Sandbox} AND kind='RELEASED'
            """).SingleAsync();
        Assert.Equal(10m,used);
        var receive=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,5)],5));
        StockCapacityProofV1 Arrival(int rate)
        {
            var p=leaf.Approve(receive,empty,rate*5,a);
            var m=Assert.Single(p.Sets.SelectMany(s=>s.Metrics));
            p=p with {Sets=[MetricSet(g.B.WarehouseId,g.B.LocationId,g.Parent,m),MetricSet(g.B.WarehouseId,g.Parent,null)]};
            return WithBasis(p,b=>b with {Fragment=b.Fragment with {Conversion=version,
                Numerator=rate,MetricQuantity=Text(5*rate)}});
        }
        await g.Issue(receive,Arrival(1));
        var before=await CapacityFootprint(h);
        var error=await Record.ExceptionAsync(()=>g.Post(receive));
        var actual=await leaf.Head();
        var dest=await h.Db.Stocks.Where(s=>s.LocationCd=="CAP-B").SumAsync(s=>s.PhysicalQty);
        output.WriteLine($"旧单片发出实际释放 {used} KG，组实收 5 件申报 5 KG，上限 5。结果 {error?.Message??"成功"}，B 实物件数 {dest}，域 {empty.Physical} → {actual.Physical}，修订 {empty.Revision} → {actual.Revision}，写集 {before} → {await CapacityFootprint(h)}");
        var rejected=Assert.IsType<OrderPriceCorrectionException>(error);
        Assert.Equal((422,"STOCK_CAPACITY_SOURCE_REQUIRED"),(rejected.Status,rejected.Message));
        Assert.Equal(empty,actual);
        Assert.Equal(before,await CapacityFootprint(h));
        await RejectConversion(leaf,receive,WithBasis(Arrival(2),b=>b with {Fragment=b.Fragment with
            {Conversion=version with {Digest=GroupRef("PRODUCT").Digest}}}));
        await g.Issue(receive,WithBasis(Arrival(2),b=>b with {Fragment=b.Fragment with {Numerator=4,Denominator=2}}));
        Assert.Equal("SUCCEEDED",(await g.Post(receive)).Status);
        Assert.Equal(Text(10),(await leaf.Head()).Physical);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_transit_box_obligation_without_dispatch_metric_split_receipts_same_evidence()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,12,2);
        var dispatch=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,12)],12));
        await g.Issue(dispatch,g.Approve(dispatch,null,null));
        Assert.Equal("SUCCEEDED",(await g.Post(dispatch)).Status);
        // 发出时无容量指标。目的地按 6 箱、每箱 4 KG 登记，实际按件分两次收货。
        g=await ArrivalWarehouse(g);
        var box=new Cap.Share(new("SIMULATED-IN","arrival","boxes"),"UNRECEIVED",GroupRef("SIMULATED-IN"),
            new("BOX","1"),new(Text(0),Text(6)),Text(24),GroupRef("PRODUCT"),GroupRef("SIMULATED-IN"));
        Assert.NotEqual(box.Uom,a.Uom);
        var initial=await g.Head(box);
        StockCapacityProofV1 Match(StockPostingAuthorityV1 plan,Cap.Snapshot head,int count,int rate,int start,int end) =>
            WithBasis(g.Approve(plan,head,24,a),b=>b with {Original=box,Fragment=b.Fragment with {
                Kind="REALIZE_UNRECEIVED",Prior=box.Key,PriorRange=new(Text(start),Text(end)),
                Numerator=rate,MetricQuantity=Text(count*rate),Conversion=a.Conversion}});
        var first=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,4)],4));
        var ok=Match(first,initial,4,2,0,2);
        await g.Issue(first,ok);
        Assert.Equal("SUCCEEDED",(await g.Post(first)).Status);
        var partial=await g.Head();
        Assert.Equal((Text(8),Text(16)),(partial.Physical,partial.Unreceived));
        var second=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,4,12)],8));
        await RejectConversion(g,second,Match(second,partial,8,1,2,6));
        var wrong=Match(second,partial,8,1,2,4);
        var f=ok.Legs.Single().Basis.Single().Fragment;
        var s=wrong.Legs.Single().Basis.Single().Fragment;
        Assert.Equal((f.Root,f.Conversion,ok.Legs[0].Unit),(s.Root,s.Conversion,wrong.Legs[0].Unit));
        await g.Issue(second,wrong);
        var before=await CapacityFootprint(h);
        var error=await Record.ExceptionAsync(()=>g.Post(second));
        var after=await g.Head();
        var count=await h.Db.Stocks.Where(x=>x.LocationCd=="BIN-B").SumAsync(x=>x.PhysicalQty);
        output.WriteLine($"同根同域同换算，第一收 4 件 ×2，第二收 8 件 ×1，分别销 2 箱。第二收 {error?.Message??"成功"}，B 件数 {count}，实物 {partial.Physical} → {after.Physical}，未收 {partial.Unreceived} → {after.Unreceived}，修订 {partial.Revision} → {after.Revision}，写集 {before} → {await CapacityFootprint(h)}");
        var rejected=Assert.IsType<OrderPriceCorrectionException>(error);
        Assert.Equal((422,"STOCK_CAPACITY_SOURCE_REQUIRED"),(rejected.Status,rejected.Message));
        Assert.Equal(partial,after);
        Assert.Equal(before,await CapacityFootprint(h));
        await RejectConversion(g,second,WithBasis(Match(second,partial,8,2,2,6),b=>b with
            {Fragment=b.Fragment with {Conversion=a.Conversion with {Digest=GroupRef("PRODUCT").Digest}}}));
        await g.Issue(second,WithBasis(Match(second,partial,8,2,2,6),b=>b with
            {Fragment=b.Fragment with {Numerator=4,Denominator=2}}));
        Assert.Equal("SUCCEEDED",(await g.Post(second)).Status);
        Assert.Equal((Text(24),Text(0)),((await g.Head()).Physical,(await g.Head()).Unreceived));
    }

    private async Task<FreeGroup> ArrivalWarehouse(FreeGroup g)
    {
        var db=g.H.Db;
        var warehouse=new CP6.Entity.DomainModels.Wms.Warehouse {WarehouseCd="CAP-W2",WarehouseName="分收仓"};
        var parent=new CP6.Entity.DomainModels.Wms.Location {WarehouseCd="CAP-W2",LocationCd="BIN-P",LocationName="父位",AreaCd="A"};
        var place=new CP6.Entity.DomainModels.Wms.Location {WarehouseCd="CAP-W2",LocationCd="BIN-B",LocationName="实收位",AreaCd="A",ParentLocationCd="BIN-P"};
        db.Warehouses.Add(warehouse);
        db.Locations.AddRange(parent,place);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var destination=new ReturnStockPlaceV1("LOCATION",warehouse.Id,place.Id);
        return g with {A=destination,B=destination,Parent=parent.Id};
    }

    [CurrentPermissionPostgresFact]
    public Task WP1059_transit_matrix_group()=>TransitMatrix("整组");

    [CurrentPermissionPostgresFact]
    public Task WP1059_transit_matrix_single()=>TransitMatrix("旧单片");

    [CurrentPermissionPostgresFact]
    public Task WP1059_transit_matrix_empty()=>TransitMatrix("无登记");

    // 每个组合独立根和空间。一次、分次、交叉段及第二次改报复用同笔发出的不同区间。
    private async Task TransitMatrix(string source)
    {
        await using var h=await Seed();
        var local=await FreeSetup(h);
        var remote=await ArrivalWarehouse(local);
        foreach(var area in new[]{"同沙箱","异沙箱","跨仓"})
        foreach(var domain in new[]{"同域","不同域","无指标"})
        foreach(var unit in new[]{"同单位","异单位","无义务"})
        {
            if(domain=="同域" && (source=="无登记" || area=="跨仓") || domain=="无指标" && unit!="无义务") continue;
            var label=$"{source}/{domain}/{unit}/{area}";
            output.WriteLine($"准备 {label}");
            var sender=local with {Sandbox=Guid.NewGuid(),Source=new()};
            var receiver=(area=="跨仓"?remote:local) with {Sandbox=area=="异沙箱"?Guid.NewGuid():sender.Sandbox,Source=new()};
            var outbound=sender with {Parent=sender.A.LocationId};
            var inbound=receiver with {Parent=domain=="同域"?sender.A.LocationId:receiver.B.LocationId};
            var a=await sender.Receive(sender.A,16,domain=="不同域"?3:2);
            var conversion=GroupRef("PRODUCT");
            var registered=source!="无登记";
            if(registered) await outbound.Head(a);
            foreach(var (start,end) in new[]{(0,4),(4,10),(10,16)})
            {
                var send=await sender.Plan("TRANSIT_DISPATCH",(sender.A,null,[Segment(a,start,end)],end-start));
                var head=registered?await outbound.Head():null;
                var proof=sender.Approve(send,head,null,a);
                if(head!=null)
                {
                    var m=Metric(outbound.Domain,new(head.Revision,null,GroupRef("WMS-MASTER-01")),"UNLIMITED");
                    proof=WithBasis(proof with {Sets=[MetricSet(sender.A.WarehouseId,sender.A.LocationId,sender.Parent,m),
                        MetricSet(sender.A.WarehouseId,sender.Parent,null)]},b=>b with
                        {Fragment=b.Fragment with {Conversion=conversion}});
                }
                if(source=="旧单片")
                    sender.Source.Plans[send.Intent.Id]=Declare(send,proof) with {CapacityGroup=null};
                else if(registered || start!=0) await sender.Issue(send,proof);
                var sent=await sender.Post(send);
                Assert.Equal("SUCCEEDED",sent.Status);
                Assert.Equal(registered?1:0,sent.Result!.CapacityTransitions?.Length??0);
            }
            var metric=domain!="无指标";
            var ratio=unit=="异单位"?2:1;
            var due=unit=="无义务"?null:new Cap.Share(new("SIMULATED-IN","arrival",Guid.NewGuid().ToString("D")),
                "UNRECEIVED",GroupRef("SIMULATED-IN"),ratio==1?a.Uom:new("BOX","1"),new(Text(100),Text(100+16/ratio)),
                Text(32),GroupRef("PRODUCT"),GroupRef("SIMULATED-IN"));
            if(metric) await inbound.Head(due==null?[]:[due]);

            async Task Receive(string step,int left,int right,bool change=false)
            {
                var plan=await receiver.Plan("TRANSIT_RECEIVE",(null,receiver.B,[Segment(a,left,right)],right-left));
                var head=metric?await inbound.Head():null;
                var proof=receiver.Approve(plan,head,null,a);
                var rate=change?1:2;
                if(head!=null)
                {
                    var m=Metric(inbound.Domain,new(head.Revision,null,GroupRef("WMS-MASTER-01")),"UNLIMITED");
                    proof=WithBasis(proof with {Sets=[MetricSet(receiver.B.WarehouseId,receiver.B.LocationId,receiver.Parent,m),
                        MetricSet(receiver.B.WarehouseId,receiver.Parent,null)]},b=>b with {Original=due,Fragment=b.Fragment with
                        {
                            Kind=due==null?"KNOWN_NONE":"REALIZE_UNRECEIVED",Prior=due?.Key,
                            PriorRange=due==null?null:new(Text(100+left/ratio),Text(100+left/ratio+(right-left)*rate/(2*ratio))),
                            Numerator=rate*2,Denominator=2,MetricQuantity=Text((right-left)*rate),Conversion=conversion
                        }});
                }
                await receiver.Issue(plan,proof);
                if(area=="异沙箱" || change)
                {
                    var before=await CapacityFootprint(h);
                    var ex=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>receiver.Post(plan));
                    Assert.Equal((422,"STOCK_CAPACITY_SOURCE_REQUIRED"),(ex.Status,ex.Message));
                    Assert.Equal(before,await CapacityFootprint(h));
                    if(head!=null) Assert.Equal(head,await inbound.Head());
                    output.WriteLine($"核对 {label}/{step} 拒绝");
                    return;
                }
                var received=await receiver.Post(plan);
                Assert.Equal("SUCCEEDED",received.Status);
                Assert.Equal(metric?1:0,received.Result!.CapacityTransitions?.Length??0);
                output.WriteLine($"核对 {label}/{step} 放行");
            }
            await Receive("一次",0,4);
            await Receive("分次",4,8);
            if(metric) await Receive("二次变比",8,12,true);
            await Receive("部分相交",8,12);
            await Receive("尾段",12,16);
            if(metric && area!="异沙箱")
            {
                var head=await inbound.Head();
                Assert.Equal((Text(32),Text(0)),(head.Physical,head.Unreceived));
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_transit_legacy_sandbox_gap_is_follow_up_only()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var root=await g.Receive(g.A,2,1);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(root,0,2)],2));
        Assert.Equal("SUCCEEDED",(await g.Post(send)).Status);
        var other=g with {Sandbox=Guid.NewGuid()};
        var receive=await other.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(root,0,2)],2));
        await RejectTransit(other,receive,other.Approve(receive,null,null));
        other.Source.CapacityGroups=null;
        other.Source.Plans[receive.Intent.Id]=receive;
        var old=await other.Post(receive);
        output.WriteLine($"旧入口跨沙箱收货 {old.Status}，无容量引用。保留原行为，交总控另排。");
        Assert.Equal("SUCCEEDED",old.Status);
        Assert.Null(old.Result!.CapacityTransitions);
    }

    private static async Task RejectTransit(FreeGroup g,StockPostingAuthorityV1 plan,StockCapacityProofV1 proof)
    {
        await g.Issue(plan,proof);
        var before=await CapacityFootprint(g.H);
        var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>g.Post(plan));
        Assert.Equal((422,"STOCK_CAPACITY_SOURCE_REQUIRED"),(error.Status,error.Message));
        Assert.Equal(before,await CapacityFootprint(g.H));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_transit_actual_dispatch_digest_missing_release_and_precise_retry()
    {
        var probe=new TransitQueryProbe();
        await using var h=await Seed(probe);
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,6,2);
        a=a with {Key=a.Key with {Lineage=a.Original.Id.ToString("D").ToUpperInvariant()}};
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,6)],6));
        var version=GroupRef("PRODUCT");
        await g.Issue(send,WithBasis(g.Approve(send,await g.Head(a),12,a),
            b=>b with {Fragment=b.Fragment with {Conversion=version}}));
        Assert.Equal("SUCCEEDED",(await g.Post(send)).Status);
        var receive=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,6)],6));
        var good=WithBasis(g.Approve(receive,await g.Head(),12,a),b=>b with
            {Fragment=b.Fragment with {Conversion=version,Numerator=4,Denominator=2}});
        await RejectConversion(g,receive,WithBasis(good,b=>b with {Fragment=b.Fragment with
            {Conversion=version with {Digest=GroupRef("PRODUCT").Digest}}}));
        // 同一已提交切点下，逐项遮住实际查询结果。只干预测试读取，不修改已提交原件。
        probe.HideRelease=true;
        await RejectConversion(g,receive,good);
        probe.HideRelease=false;
        await g.Issue(receive,good);
        var before=await CapacityFootprint(h);
        var ok=await g.Post(receive);
        Assert.Equal("SUCCEEDED",ok.Status);
        Assert.Equal(Text(12),(await g.Head()).Physical);
        Assert.NotEqual(before,await CapacityFootprint(h));
        Assert.Equal(FormalJson(ok),FormalJson(await g.Post(receive)));
        var repeated=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,2,4)],2));
        await RejectConversion(g,repeated,g.Approve(repeated,await g.Head(),24,a));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_transit_box_coordinates_and_other_root_rate()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,8,2);
        var b=await g.Receive(g.A,4,3);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,8),Segment(b,0,4)],12));
        await g.Issue(send,g.Approve(send,null,null));
        await g.Post(send);
        var box=new Cap.Share(new("SIMULATED-IN","arrival","boxes"),"UNRECEIVED",GroupRef("SIMULATED-IN"),
            new("BOX","1"),new(Text(100),Text(104)),Text(16),GroupRef("PRODUCT"),GroupRef("SIMULATED-IN"));
        var head=await g.Head(box);
        var last=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,4,8)],4));
        StockCapacityProofV1 Boxes(StockPostingAuthorityV1 plan,Cap.Snapshot current,int start) =>
            WithBasis(g.Approve(plan,current,null,a),basis=>basis with {Original=box,Fragment=basis.Fragment with
            {
                Conversion=a.Conversion,Kind="REALIZE_UNRECEIVED",Prior=box.Key,
                PriorRange=new(Text(start),Text(start+2))
            }});
        // 相同总量和相同长度，错位两箱仍须拒绝。先收尾段，再补首段。
        await RejectConversion(g,last,Boxes(last,head,100));
        await g.Issue(last,Boxes(last,head,102));
        await g.Post(last);
        var first=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,4)],4));
        await g.Issue(first,Boxes(first,await g.Head(),100));
        await g.Post(first);
        var second=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(b,0,4)],4));
        await g.Issue(second,WithBasis(g.Approve(second,await g.Head(),null,b),
            basis=>basis with {Fragment=basis.Fragment with {Conversion=a.Conversion}}));
        Assert.Equal("SUCCEEDED",(await g.Post(second)).Status);
        var done=await g.Head();
        Assert.Equal((Text(28),Text(0)),(done.Physical,done.Unreceived));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_transit_legacy_partial_receipt_binds_next_group_rate()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,6,2);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,6)],6));
        await g.Post(send);
        var leaf=g with {Parent=g.B.LocationId};
        var first=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,2)],2));
        var old=WithBasis(leaf.Approve(first,await leaf.Head(),12,a),
            b=>b with {Fragment=b.Fragment with {Conversion=a.Conversion}});
        g.Source.Plans[first.Intent.Id]=Declare(first,old) with {CapacityGroup=null};
        Assert.Single((await g.Post(first)).Result!.CapacityTransitions!);
        var last=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,2,6)],4));
        var head=await leaf.Head();
        var good=leaf.Approve(last,head,12,a);
        var m=Assert.Single(good.Sets.SelectMany(s=>s.Metrics));
        good=WithBasis(good with {Sets=[MetricSet(g.B.WarehouseId,g.B.LocationId,g.Parent,m),
            MetricSet(g.B.WarehouseId,g.Parent,null)]},b=>b with {Fragment=b.Fragment with {Conversion=a.Conversion}});
        await RejectConversion(leaf,last,WithBasis(good,b=>b with {Fragment=b.Fragment with
            {Numerator=1,MetricQuantity=Text(4)}}));
        await g.Issue(last,good);
        Assert.Equal("SUCCEEDED",(await g.Post(last)).Status);
        Assert.Equal(Text(12),(await leaf.Head()).Physical);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_transit_uncommitted_dispatch_is_not_held()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,4,2);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,4)],4));
        var receive=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,4)],4));
        var effects=StockPostingLegsV1.Plan(receive.Manifest,receive.Request,receive.Conversions);
        await g.Issue(send,g.Approve(send,null,null));
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        var before=await CapacityFootprint(h);
        var aborted=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.ExecuteAsync<int>(
            OperationsOwnerV1.Stock,"query",true,async(access,ct)=>
            {
                var tx=h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("dispatch",ct);
                await stock.PostSourceWithinOwnerAsync(access,g.Source,send.Intent,send.Intent.Id,ct);
                await tx.ReleaseSavepointAsync("dispatch",ct);
                var cut=await StockCommittedCutV1.Capture(h.Db,ct);
                Assert.Null(await Cap.ReadTransit(h.Db,g.Space,effects,cut,ct));
                throw new RollbackCapacityProbe();
            },default));
        Assert.IsType<RollbackCapacityProbe>(aborted.InnerException);
        Assert.Equal(before,await CapacityFootprint(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task I2VR2_same_transit_two_connections_disjoint_halves()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,8,2);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,8)],8));
        await g.Issue(send,g.Approve(send,await g.Head(a),16,a));
        Assert.Equal("SUCCEEDED",(await g.Post(send)).Status);
        var empty=await g.Head();
        var next=g with {Source=new()};
        var first=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,4)],4));
        var second=await next.Plan("TRANSIT_RECEIVE",(null,g.A,[Segment(a,4,8)],4));
        StockCapacityProofV1 Proof(StockPostingAuthorityV1 p,Cap.Snapshot head)=>
            WithBasis(g.Approve(p,head,16,a),x=>x with {Fragment=x.Fragment with {Conversion=a.Conversion}});
        var issued=await g.Issue(first,Proof(first,empty));
        await next.Issue(second,Proof(second,empty));
        await using var peer=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        await peer.Database.OpenConnectionAsync();
        var pid=await peer.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
        var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked=false;
        issued.Before=async (db,phase)=>
        {
            if(phase!=StockCapacityPhaseV1.Hold) return;
            started.TrySetResult(true);
            for(var i=0;i<200 && !blocked;i++)
            {
                blocked=await db.Database.SqlQuery<bool>($"""SELECT pg_backend_pid()=ANY(pg_blocking_pids({pid})) AS "Value" """).SingleAsync();
                if(!blocked) await Task.Delay(25);
            }
        };
        var left=g.Post(first);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var right=Record.ExceptionAsync(()=>next.Post(second,peer));
        await Task.WhenAll(left,right);
        Assert.Equal("SUCCEEDED",left.Result.Status);
        var conflict=Assert.IsType<OrderPriceCorrectionException>(right.Result);
        var mid=await g.Head();
        output.WriteLine($"双连接实测阻塞={blocked}，先收结果={left.Result.Status}，后收={conflict.Message}，域={mid.Physical}，修订={mid.Revision}");
        Assert.True(blocked);
        Assert.Equal((409,"CAPACITY_REVISION_CONFLICT"),(conflict.Status,conflict.Message));
        Assert.Equal((Text(8),"3"),(mid.Physical,mid.Revision));
        await next.Issue(second,Proof(second,mid));
        var done=await next.Post(second,peer);
        Assert.Equal("SUCCEEDED",done.Status);
        var after=await CapacityFootprint(h);
        Assert.Equal(FormalJson(done),FormalJson(await next.Post(second,peer)));
        Assert.Equal(FormalJson(left.Result),FormalJson(await g.Post(first)));
        Assert.Equal(after,await CapacityFootprint(h));
        var head=await g.Head();
        Assert.Equal((Text(16),"4"),(head.Physical,head.Revision));
        var duplicate=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,3,5)],2));
        await RejectTransit(g,duplicate,Proof(duplicate,head));
        output.WriteLine("后收刷新域修订后原键成功，双键重放写集不变，合计 16 KG，跨已结段重复收被拒。");
    }

    [CurrentPermissionPostgresFact]
    public async Task I2VR2_cross_warehouse_old_and_group_dispatched_adjacent_ranges()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,8,2);
        var leaf=g with {Parent=g.A.LocationId};
        var head=await leaf.Head(a);
        var first=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,3)],3));
        var v=GroupRef("PRODUCT");
        var old=WithBasis(leaf.Approve(first,head,16,a),x=>x with {Fragment=x.Fragment with {Conversion=v}});
        g.Source.Plans[first.Intent.Id]=Declare(first,old) with {CapacityGroup=null};
        Assert.Single((await g.Post(first)).Result!.CapacityTransitions!);
        var last=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,3,8)],5));
        var current=leaf.Approve(last,await leaf.Head(),16,a);
        var metric=Assert.Single(current.Sets.SelectMany(s=>s.Metrics));
        current=WithBasis(current with {Sets=[MetricSet(g.A.WarehouseId,g.A.LocationId,g.Parent,metric),
            MetricSet(g.A.WarehouseId,g.Parent,null)]},x=>x with {Fragment=x.Fragment with {Conversion=v}});
        await g.Issue(last,current);
        Assert.Single((await g.Post(last)).Result!.CapacityTransitions!);
        Assert.Equal(Text(0),(await leaf.Head()).Physical);
        var receiver=await ArrivalWarehouse(g);
        var whole=await receiver.Plan("TRANSIT_RECEIVE",(null,receiver.B,[Segment(a,0,8)],8));
        var proof=WithBasis(receiver.Approve(whole,await receiver.Head(),16,a),
            x=>x with {Fragment=x.Fragment with {Conversion=v,Numerator=6,Denominator=3}});
        await RejectConversion(receiver,whole,WithBasis(proof,x=>x with {Fragment=x.Fragment with
            {Conversion=v with {Digest=GroupRef("PRODUCT").Digest}}}));
        await receiver.Issue(whole,proof);
        var ok=await receiver.Post(whole);
        Assert.Equal("SUCCEEDED",ok.Status);
        Assert.Equal(FormalJson(ok),FormalJson(await receiver.Post(whole)));
        Assert.Equal(Text(16),(await receiver.Head()).Physical);
        output.WriteLine("旧 3 件与新 5 件相邻发出，跨仓合收 8 件。换算异摘要拒，原键等值 6/3 成功并可重放。");
    }

    [CurrentPermissionPostgresFact]
    public async Task I2VR2_two_sandboxes_mixed_roots_no_destination_metrics()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var other=g with {Sandbox=Guid.NewGuid(),Source=new()};
        var a=await g.Receive(g.A,3,1);
        var b=await other.Receive(other.A,5,1);
        foreach(var (sender,item,count) in new[]{(g,a,3),(other,b,5)})
        {
            var send=await sender.Plan("TRANSIT_DISPATCH",(sender.A,null,[Segment(item,0,count)],count));
            await sender.Issue(send,sender.Approve(send,null,null));
            Assert.Equal("SUCCEEDED",(await sender.Post(send)).Status);
        }
        var mixed=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,3),Segment(b,0,5)],8));
        await RejectTransit(g,mixed,g.Approve(mixed,null,null));
        foreach(var (receiver,item,count) in new[]{(other,b,5),(g,a,3)})
        {
            var receive=await receiver.Plan("TRANSIT_RECEIVE",(null,receiver.B,[Segment(item,0,count)],count));
            await receiver.Issue(receive,receiver.Approve(receive,null,null));
            var ok=await receiver.Post(receive);
            Assert.Equal("SUCCEEDED",ok.Status);
            Assert.Null(ok.Result!.CapacityTransitions);
        }
        Assert.Equal(8m,await h.Db.Stocks.Where(s=>s.LocationCd=="CAP-B").SumAsync(s=>s.PhysicalQty));
        output.WriteLine("两个沙箱均有真实发出，混合两根整笔拒绝且写集不变。分别回到本沙箱后均成功，共 8 件。");
    }

    [CurrentPermissionPostgresFact]
    public async Task I2VR2_partial_dispatch_independent_box_obligation()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,12,2);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,4,12)],8));
        await g.Issue(send,g.Approve(send,null,null));
        var sent=await g.Post(send);
        Assert.Equal("SUCCEEDED",sent.Status);
        var dest=await ArrivalWarehouse(g);
        var due=new Cap.Share(new("SIMULATED-IN","arrival","tail"),"UNRECEIVED",GroupRef("SIMULATED-IN"),
            new("BOX","1"),new(Text(100),Text(104)),Text(16),GroupRef("PRODUCT"),GroupRef("SIMULATED-IN"));
        var initial=await dest.Head(due);
        var plan=await dest.Plan("TRANSIT_RECEIVE",(null,dest.B,[Segment(a,4,12)],8));
        var pair=new StockTransitPairV1(sent.OperationId,send.Lines.Single().LineKey,new(Text(4),Text(12)),due.Range);
        var proof=WithBasis(dest.Approve(plan,initial,16,a),x=>Paired(x,a,due,pair,100,104));
        await RejectConversion(dest,plan,WithBasis(proof,x=>x with {TransitPair=null}));
        await dest.Issue(plan,proof);
        var received=await dest.Post(plan);
        Assert.Equal("SUCCEEDED",received.Status);
        var after=await dest.Head();
        Assert.Equal((Text(16),Text(0)),(after.Physical,after.Unreceived));
        var writes=await CapacityFootprint(h);
        Assert.Equal(FormalJson(received),FormalJson(await dest.Post(plan)));
        Assert.Equal(writes,await CapacityFootprint(h));
    }

    private static Cap.Share PairDue(Cap.Share root,bool boxes,string id,int count=8)=>
        new(new("SIMULATED-IN","arrival",id),"UNRECEIVED",GroupRef("SIMULATED-IN"),
            boxes?new("BOX","1"):root.Uom,new(Text(100),Text(100+count/(boxes?2:1))),
            Text(2*count),GroupRef("PRODUCT"),GroupRef("SIMULATED-IN"));

    private static StockCapacityBasisV1 Paired(StockCapacityBasisV1 basis,Cap.Share root,Cap.Share due,
        StockTransitPairV1? pair,decimal start,decimal end) =>
        basis with {Original=due,TransitPair=pair,Fragment=basis.Fragment with {
            Kind="REALIZE_UNRECEIVED",Prior=due.Key,PriorRange=new(Text(start),Text(end)),Conversion=root.Conversion}};

    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WP1059_pair_split(bool boxes)
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,12,2);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,4,12)],8));
        await g.Issue(send,g.Approve(send,null,null));
        var sent=await g.Post(send);
        var dest=await ArrivalWarehouse(g);
        var due=PairDue(a,boxes,"split");
        var head=await dest.Head(due);
        var pair=new StockTransitPairV1(sent.OperationId,send.Lines.Single().LineKey,new(Text(4),Text(12)),due.Range);
        var middle=boxes?102:104;
        var end=boxes?104:108;
        var tail=await dest.Plan("TRANSIT_RECEIVE",(null,dest.B,[Segment(a,8,12)],4));
        var finish=WithBasis(dest.Approve(tail,head,16,a),b=>Paired(b,a,due,pair,middle,end));
        // 首收尾段。等长错位、无配对、错发出、错行和未发出的根起点均不能过。
        await RejectConversion(dest,tail,WithBasis(finish,b=>Paired(b,a,due,pair,100,middle)));
        await RejectConversion(dest,tail,WithBasis(finish,b=>b with {TransitPair=null}));
        await RejectConversion(dest,tail,WithBasis(finish,b=>b with {TransitPair=pair with {Dispatch=Guid.NewGuid()}}));
        await RejectConversion(dest,tail,WithBasis(finish,b=>b with {TransitPair=pair with {LineKey="missing"}}));
        var absent=pair with {RootRange=new(Text(0),Text(8))};
        var first=await dest.Plan("TRANSIT_RECEIVE",(null,dest.B,[Segment(a,4,8)],4));
        await RejectConversion(dest,first,WithBasis(dest.Approve(first,head,16,a),b=>Paired(b,a,due,absent,middle,end)));
        // 同一收货分成两片，后片临时重置两个起点。两片各自精确，合起来不能有两套配对。
        var mixed=await dest.Plan("TRANSIT_RECEIVE",(null,dest.B,[Segment(a,4,8),Segment(a,8,12)],8));
        var reset=pair with {RootRange=new(Text(8),Text(12)),ObligationRange=new(Text(middle),Text(end))};
        await RejectConversion(dest,mixed,WithBasis(dest.Approve(mixed,head,16,a),b=>b.Fragment.From==Text(4)
            ?Paired(b,a,due,pair,100,middle):Paired(b,a,due,reset,middle,end)));
        await dest.Issue(tail,finish);
        var received=await dest.Post(tail);
        Assert.Equal("SUCCEEDED",received.Status);
        head=await dest.Head();
        Assert.Equal((Text(8),Text(8)),(head.Physical,head.Unreceived));
        // 重建同一根的首段请求以带入新库存池版本。截短配对单看本段也精确，但与第一次冻结的不同。
        first=await dest.Plan("TRANSIT_RECEIVE",(null,dest.B,[Segment(a,4,8)],4));
        var begin=WithBasis(dest.Approve(first,head,16,a),b=>Paired(b,a,due,pair,100,middle));
        var shortened=pair with {RootRange=new(Text(4),Text(8)),ObligationRange=new(Text(100),Text(middle))};
        await RejectConversion(dest,first,WithBasis(begin,b=>b with {TransitPair=shortened}));
        await dest.Issue(first,begin);
        var completed=await dest.Post(first);
        Assert.Equal("SUCCEEDED",completed.Status);
        var done=await dest.Head();
        Assert.Equal((Text(16),Text(0)),(done.Physical,done.Unreceived));
        var writes=await CapacityFootprint(h);
        Assert.Equal(FormalJson(received),FormalJson(await dest.Post(tail)));
        Assert.Equal(FormalJson(completed),FormalJson(await dest.Post(first)));
        Assert.Equal(writes,await CapacityFootprint(h));
        output.WriteLine($"按{(boxes?"箱":"件")}预占，尾段先收 8 KG，换配对拒绝，原键更正后 16 KG，未收清零，两键重放无新增。");
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_pair_legacy()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,8,2);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,8)],8));
        await g.Issue(send,g.Approve(send,null,null));
        var sent=await g.Post(send);
        var due=PairDue(a,true,"legacy");
        var head=await g.Head(due);
        var first=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,0,4)],4));
        var legacy=WithBasis(g.Approve(first,head,16,a),b=>Paired(b,a,due,null,100,102));
        await g.Issue(first,legacy);
        var old=await g.Post(first);
        Assert.Equal("SUCCEEDED",old.Status);
        Task<byte[]> Original()=>h.Db.Database.SqlQuery<byte[]>($"""
            SELECT original_intent AS "Value" FROM cp6_stock_posting_v1.results WHERE tenant_id={h.Tenant}
                AND owner='WMS-STOCK-01' AND terminal_id={old.OperationId}
            """).SingleAsync();
        var bytes=await Original();
        using var doc=JsonDocument.Parse(bytes);
        var proof=doc.RootElement.GetProperty("capacityGroup");
        Assert.False(proof.GetProperty("legs")[0].GetProperty("basis")[0].TryGetProperty("transitPair",out _));
        Assert.Equal(Cap.GroupDigest(legacy),Cap.GroupDigest(proof));
        var last=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,4,8)],4));
        var tail=WithBasis(g.Approve(last,await g.Head(),16,a),b=>Paired(b,a,due,null,102,104));
        var changed=new StockTransitPairV1(sent.OperationId,send.Lines.Single().LineKey,
            new(Text(4),Text(8)),new(Text(102),Text(104)));
        await RejectConversion(g,last,WithBasis(tail,b=>b with {TransitPair=changed}));
        await g.Issue(last,tail);
        Assert.Equal("SUCCEEDED",(await g.Post(last)).Status);
        var writes=await CapacityFootprint(h);
        Assert.Equal(FormalJson(old),FormalJson(await g.Post(first)));
        Assert.Equal(bytes,await Original());
        Assert.Equal(writes,await CapacityFootprint(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_pair_matrix()
    {
        await using var h=await Seed();
        var local=await FreeSetup(h);
        var remote=await ArrivalWarehouse(local);
        foreach(var start in new[]{0,4})
        foreach(var boxes in new[]{false,true})
        foreach(var order in new[]{"整段","前先","后先"})
        {
            var g=local with {Sandbox=Guid.NewGuid(),Source=new()};
            var dest=remote with {Sandbox=g.Sandbox,Source=new()};
            var roots=new List<Cap.Share>();
            for(int i=0;i<4;i++) roots.Add(await g.Receive(g.A,start+8,2));
            ReturnStockSpanV1 Span(int i,int from,int to)=>Segment(roots[i],start+from,start+to);
            // 四个根依次覆盖一对一、一对多、多对一、多对多。第四根的第二笔发出跨两份义务。
            async Task<(Guid Id,string Line)> Send(params ReturnStockSpanV1[] spans)
            {
                var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,spans,spans.Sum(s=>Qty(s.To)-Qty(s.From))));
                await g.Issue(send,g.Approve(send,null,null));
                var result=await g.Post(send);
                Assert.Equal("SUCCEEDED",result.Status);
                return (result.OperationId,send.Lines.Single().LineKey);
            }
            var one=await Send(Span(0,0,8),Span(1,0,8),Span(2,0,4),Span(3,0,2));
            var two=await Send(Span(2,4,8),Span(3,2,6));
            await Send(Span(3,6,8));
            var mappings=new List<(Cap.Share Root,Cap.Share Due,StockTransitPairV1 Pair)>();
            for(int i=0;i<4;i++)
            {
                var width=i%2==0?8:4;
                for(int offset=0;offset<8;offset+=width)
                {
                    var due=PairDue(roots[i],boxes,$"pair-{i}-{offset}",width);
                    var origin=i==3 && offset==4?two:one;
                    mappings.Add((roots[i],due,new(origin.Id,origin.Line,
                        new(Text(start+offset),Text(start+offset+width)),due.Range)));
                }
            }
            var head=await dest.Head(mappings.Select(m=>m.Due).ToArray());
            var checkedZero=false;
            async Task Receive(int from,int to)
            {
                var pieces=mappings.Where(m=>Qty(m.Pair.RootRange.From)<start+to && Qty(m.Pair.RootRange.To)>start+from)
                    .Select(m=>Segment(m.Root,Math.Max(start+from,Qty(m.Pair.RootRange.From)),
                        Math.Min(start+to,Qty(m.Pair.RootRange.To)))).ToArray();
                var plan=await dest.Plan("TRANSIT_RECEIVE",(null,dest.B,pieces,4*(to-from)));
                var proof=WithBasis(dest.Approve(plan,head,64,roots.ToArray()),b=>
                {
                    var f=b.Fragment;
                    var (root,due,pair)=mappings.Single(m=>m.Root.Original.Id==f.Root &&
                        Qty(m.Pair.RootRange.From)<=Qty(f.From) && Qty(m.Pair.RootRange.To)>=Qty(f.To));
                    decimal Project(string value)=>100+(Qty(value)-Qty(pair.RootRange.From))/(boxes?2:1);
                    return Paired(b,root,due,pair,Project(f.From),Project(f.To));
                });
                if(!checkedZero)
                {
                    // 逐根单独查缺省起点，避免同组其他根的拒绝遮住某一格。完整显式配对仍按原顺序过账。
                    var effects=StockPostingLegsV1.Plan(plan.Manifest,plan.Request,plan.Conversions);
                    var cut=await StockCommittedCutV1.Capture(h.Db,default);
                    var leg=Assert.Single(proof.Legs);
                    foreach(var root in roots)
                    {
                        var part=leg.Basis.First(b=>b.Fragment.Root==root.Original.Id);
                        var implicitBasis=part with {TransitPair=null};
                        var rates=await Cap.ReadTransit(h.Db,dest.Space,effects,cut,default,[(leg.LineKey,implicitBasis)]);
                        Assert.Equal(start==0,rates!=null);
                        if(start!=0)
                            await RejectConversion(dest,plan,WithBasis(proof,b=>b==part?implicitBasis:b));
                    }
                    checkedZero=true;
                    output.WriteLine($"零点 {start}/{order}/{(boxes?"异":"同")} {(start==0?"有正腿":"无正腿拒绝")} 4 格");
                }
                await dest.Issue(plan,proof);
                Assert.Equal("SUCCEEDED",(await dest.Post(plan)).Status);
                head=await dest.Head();
                Assert.Equal(Text(64),head.Total);
            }
            if(order=="整段") await Receive(0,8);
            else
            {
                var first=order=="前先"?0:4;
                await Receive(first,first+4);
                Assert.Equal((Text(32),Text(32)),(head.Physical,head.Unreceived));
                await Receive(4-first,8-first);
            }
            Assert.Equal((Text(64),Text(0)),(head.Physical,head.Unreceived));
            output.WriteLine($"配对 {start}/{order}/{(boxes?"异":"同")} 一对一、一对多、多对一、多对多均收平 64 KG");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task I2VR3_two_roots_one_booking_three_uses()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,10,2);
        var b=await g.Receive(g.A,9,2);
        var d=await ArrivalWarehouse(g);
        var due=PairDue(a,true,"shared",12);
        var head=await d.Head(due);
        var one=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,2,6),Segment(b,3,9)],10));
        await g.Issue(one,g.Approve(one,null,null));
        var sent=await g.Post(one);
        var two=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,6,8)],2));
        await g.Issue(two,g.Approve(two,null,null));
        Assert.Equal("SUCCEEDED",(await g.Post(two)).Status);
        var pa=new StockTransitPairV1(sent.OperationId,one.Lines.Single().LineKey,new(Text(2),Text(8)),new(Text(100),Text(103)));
        var pb=pa with {RootRange=new(Text(3),Text(9)),ObligationRange=new(Text(103),Text(106))};
        var receive=await d.Plan("TRANSIT_RECEIVE",(null,d.B,[Segment(b,3,9),Segment(a,6,8),Segment(a,2,6)],12));
        var proof=WithBasis(d.Approve(receive,head,24,a,b),x=>x.Fragment.Root==b.Original.Id
            ?Paired(x,b,due,pb,103,106):x.Fragment.From==Text(6)?Paired(x,a,due,pa,102,103):Paired(x,a,due,pa,100,102));
        await d.Issue(receive,proof);
        var saved=await d.Post(receive);
        Assert.Equal("SUCCEEDED",saved.Status);
        var after=await d.Head();
        Assert.Equal((Text(24),Text(0),Text(24),"2"),(after.Physical,after.Unreceived,after.Total,after.Revision));
        Assert.Equal(3,saved.Result!.CapacityTransitions!.Length);
        Assert.Single(saved.Result.CapacityTransitions.Select(x=>x.OperationKey).Distinct());
        var ranges=await h.Db.Database.SqlQuery<decimal>($"""
            SELECT range_from AS "Value" FROM cp6_capacity_v1.used_ranges WHERE tenant_id={h.Tenant}
            """).Order().ToArrayAsync();
        Assert.Equal(new decimal[]{100,102,103},ranges);
        var writes=await CapacityFootprint(h);
        Assert.Equal(FormalJson(saved),FormalJson(await d.Post(receive)));
        Assert.Equal(writes,await CapacityFootprint(h));
        output.WriteLine("两根、两笔发出、一份预占，反序三片核销起点 100、102、103，域仅升一版，24 KG 收平且重放不增。");
    }

    [CurrentPermissionPostgresFact]
    public async Task I2VR3_late_origin_cut_and_equivalent_rate()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,12,2);
        var d=await ArrivalWarehouse(g);
        var due=PairDue(a,true,"late");
        var head=await d.Head(due);
        var tail=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,8,12)],4));
        await g.Issue(tail,g.Approve(tail,null,null));
        var last=await g.Post(tail);
        await using var peer=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        await peer.Database.OpenConnectionAsync();
        var cut=await StockCommittedCutV1.Capture(peer,default);
        var front=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,4,8)],4));
        await g.Issue(front,g.Approve(front,null,null));
        var first=await g.Post(front);
        var pair=new StockTransitPairV1(first.OperationId,front.Lines.Single().LineKey,new(Text(4),Text(12)),due.Range);
        var p=await d.Plan("TRANSIT_RECEIVE",(null,d.B,[Segment(a,8,12)],4));
        var proof=WithBasis(d.Approve(p,head,16,a),x=>Paired(x,a,due,pair,102,104));
        var effects=StockPostingLegsV1.Plan(p.Manifest,p.Request,p.Conversions);
        var groups=StockCapacityGroupV1.Groups(Guid.NewGuid(),p.Canonical,proof);
        Assert.NotNull(await Cap.ReadTransit(peer,d.Space,effects,cut,default));
        Assert.False(await Cap.CheckTransitReceipts(peer,d.Space,groups,effects,cut,default));
        Assert.True(await Cap.CheckTransitReceipts(peer,d.Space,groups,effects,await StockCommittedCutV1.Capture(peer,default),default));
        await RejectConversion(d,p,WithBasis(proof,x=>x with {TransitPair=pair with {Dispatch=last.OperationId,LineKey=tail.Lines.Single().LineKey}}));
        await d.Issue(p,proof);
        Assert.Equal("SUCCEEDED",(await d.Post(p)).Status);
        head=await d.Head();
        Assert.Equal((Text(8),Text(8)),(head.Physical,head.Unreceived));
        var q=await d.Plan("TRANSIT_RECEIVE",(null,d.B,[Segment(a,4,8)],4));
        var correct=WithBasis(d.Approve(q,head,16,a),x=>Paired(x,a,due,pair,100,102));
        await RejectConversion(d,q,WithBasis(correct,x=>x with {Fragment=x.Fragment with {
            Conversion=GroupRef("PRODUCT"),Numerator=1,MetricQuantity=Text(4),PriorRange=new(Text(100),Text(101))}}));
        await d.Issue(q,WithBasis(correct,x=>x with {Fragment=x.Fragment with {Numerator=6,Denominator=3}}));
        var ok=await d.Post(q);
        Assert.Equal("SUCCEEDED",ok.Status);
        var done=await d.Head();
        Assert.Equal((Text(16),Text(0)),(done.Physical,done.Unreceived));
        var writes=await CapacityFootprint(h);
        Assert.Equal(FormalJson(ok),FormalJson(await d.Post(q)));
        Assert.Equal(writes,await CapacityFootprint(h));
        output.WriteLine("旧切点有尾段、无起点，拒绝。新切点放行。错发出及换比例均无写入，原键 6/3 收平 16 KG。");
    }

    [CurrentPermissionPostgresFact]
    public async Task I2VR3_partial_booking_requires_zero_before_first_receipt()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,12,2);
        var d=await ArrivalWarehouse(g);
        var due=PairDue(a,true,"partial");
        var head=await d.Head(due);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,4,12)],8));
        await g.Issue(send,g.Approve(send,null,null));
        var sent=await g.Post(send);
        var pair=new StockTransitPairV1(sent.OperationId,send.Lines.Single().LineKey,new(Text(4),Text(12)),due.Range);
        var first=await d.Plan("TRANSIT_RECEIVE",(null,d.B,[Segment(a,4,8)],4));
        var right=WithBasis(d.Approve(first,head,16,a),x=>Paired(x,a,due,pair,100,102));
        var old=WithBasis(right,x=>Paired(x,a,due,null,102,104));
        var zero=await d.Plan("TRANSIT_RECEIVE",(null,d.B,[Segment(a,0,4)],4));
        var effects=StockPostingLegsV1.Plan(zero.Manifest,zero.Request,zero.Conversions);
        Assert.Null(await Cap.ReadTransit(h.Db,d.Space,effects,await StockCommittedCutV1.Capture(h.Db,default),default));

        await RejectConversion(d,first,old);
        await d.Issue(first,right);
        Assert.Equal("SUCCEEDED",(await d.Post(first)).Status);
        head=await d.Head();
        Assert.Equal((Text(8),Text(8)),(head.Physical,head.Unreceived));
        var tail=await d.Plan("TRANSIT_RECEIVE",(null,d.B,[Segment(a,8,12)],4));
        await d.Issue(tail,WithBasis(d.Approve(tail,head,16,a),x=>Paired(x,a,due,pair,102,104)));
        Assert.Equal("SUCCEEDED",(await d.Post(tail)).Status);
        var done=await d.Head();
        Assert.Equal((Text(16),Text(0)),(done.Physical,done.Unreceived));
        var used=await h.Db.Database.SqlQuery<decimal>($"""
            SELECT range_from AS "Value" FROM cp6_capacity_v1.used_ranges WHERE tenant_id={h.Tenant}
            """).Order().ToArrayAsync();
        Assert.Equal(new decimal[]{100,102},used);
    }

    [TenantManagementPostgresTheory]
    [InlineData("0.00000000","4.00000000",false)]
    [InlineData("0","4",false)]
    [InlineData("0.00","4.0",false)]
    [InlineData("4.00000000","8.00000000",false)]
    [InlineData("4","8",true)]
    public async Task I2VR3_legacy_piece_continuation(string left,string right,bool misplaced)
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var origin=Qty(left);
        var mid=Qty(right);
        var end=origin+8;
        var a=await g.Receive(g.A,end,2);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,origin,end)],8));
        var sent=await g.Post(send);
        Assert.Equal("SUCCEEDED",sent.Status);
        var leaf=g with {Parent=g.B.LocationId};
        var due=PairDue(a,true,"legacy-plain");
        var head=await leaf.Head(due);
        var p=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,origin,mid)],mid-origin));
        var split=100+(mid-origin)/2;
        var old=WithBasis(leaf.Approve(p,head,16,a),x=>
        {
            var b=Paired(x,a,due,null,misplaced?101:100,misplaced?103:split);
            return b with {Fragment=b.Fragment with {From=left,To=right,MetricQuantity="8.0",Numerator=6,Denominator=3}};
        });
        g.Source.Plans[p.Intent.Id]=Declare(p,old) with {CapacityGroup=null};
        var original=await g.Post(p);
        Assert.Equal("SUCCEEDED",original.Status);
        Task<byte[]> BytesOfFirst()=>h.Db.Database.SqlQuery<byte[]>($"""
            SELECT original_intent AS "Value" FROM cp6_stock_posting_v1.results
            WHERE tenant_id={h.Tenant} AND owner='WMS-STOCK-01' AND terminal_id={original.OperationId}
            """).SingleAsync();
        var bytes=await BytesOfFirst();
        using var doc=JsonDocument.Parse(bytes);
        var f=doc.RootElement.GetProperty("lines")[0].GetProperty("capacity")[0].GetProperty("fragments")[0];
        Assert.Equal((left,right),(f.GetProperty("from").GetString(),f.GetProperty("to").GetString()));
        var half=await leaf.Head();
        Assert.Equal((Text((mid-origin)*2),Text((end-mid)*2)),(half.Physical,half.Unreceived));
        var q=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,mid,end)],end-mid));
        var pair=origin==0?null:new StockTransitPairV1(sent.OperationId,send.Lines.Single().LineKey,
            new(Text(origin),Text(end)),due.Range);
        var good=WithBasis(leaf.Approve(q,half,16,a),x=>Paired(x,a,due,pair,split,104));
        var metric=Assert.Single(good.Sets.SelectMany(s=>s.Metrics));
        good=good with {Sets=[MetricSet(g.B.WarehouseId,g.B.LocationId,g.Parent,metric),
            MetricSet(g.B.WarehouseId,g.Parent,null)]};
        if(misplaced) await RejectConversion(leaf,q,good);
        else
        {
            await RejectConversion(leaf,q,WithBasis(good,x=>Paired(x,a,due,pair,100,102)));
            await RejectConversion(leaf,q,WithBasis(good,x=>x with {Fragment=x.Fragment with {From=mid.ToString("0",CultureInfo.InvariantCulture)}}));
            await g.Issue(q,good);
            Assert.Equal("SUCCEEDED",(await g.Post(q)).Status);
            var final=await leaf.Head();
            Assert.Equal((Text(16),Text(0)),(final.Physical,final.Unreceived));
        }
        var settled=await CapacityFootprint(h);
        Assert.Equal(FormalJson(original),FormalJson(await g.Post(p)));
        Assert.Equal(bytes,await BytesOfFirst());
        Assert.Equal(settled,await CapacityFootprint(h));
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WP1059_zero_claimed_by_other_obligation(bool together)
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,12,2);
        var d=await ArrivalWarehouse(g);
        var alpha=PairDue(a,true,"alpha",4);
        var beta=PairDue(a,true,"beta");
        var head=await d.Head(alpha,beta);
        var send=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,12)],12));
        await g.Issue(send,g.Approve(send,null,null));
        var sent=await g.Post(send);
        var pair=new StockTransitPairV1(sent.OperationId,send.Lines.Single().LineKey,new(Text(4),Text(12)),beta.Range);
        var zeroPair=pair with {RootRange=new(Text(0),Text(4)),ObligationRange=alpha.Range};
        var start=Segment(a,0,4);
        var middle=Segment(a,4,8);
        if(!together)
        {
            var front=await d.Plan("TRANSIT_RECEIVE",(null,d.B,[start],4));
            await d.Issue(front,WithBasis(d.Approve(front,head,24,a),x=>Paired(x,a,alpha,null,100,102)));
            Assert.Equal("SUCCEEDED",(await d.Post(front)).Status);
            head=await d.Head();
        }
        ReturnStockSpanV1[] spans=together?[middle,start]:[middle];
        var plan=await d.Plan("TRANSIT_RECEIVE",(null,d.B,spans,together?8:4));
        var good=WithBasis(d.Approve(plan,head,24,a),x=>x.Fragment.From==Text(0)
            ?Paired(x,a,alpha,null,100,102):Paired(x,a,beta,pair,100,102));
        var missing=WithBasis(good,x=>x.Original==beta?Paired(x,a,beta,null,102,104):x);
        await RejectConversion(d,plan,missing);
        if(together)
            await RejectConversion(d,plan,WithBasis(missing,x=>x.Original==alpha?x with {TransitPair=zeroPair}:x));
        await d.Issue(plan,good);
        Assert.Equal("SUCCEEDED",(await d.Post(plan)).Status);
        var tail=await d.Plan("TRANSIT_RECEIVE",(null,d.B,[Segment(a,8,12)],4));
        await d.Issue(tail,WithBasis(d.Approve(tail,await d.Head(),24,a),x=>Paired(x,a,beta,pair,102,104)));
        Assert.Equal("SUCCEEDED",(await d.Post(tail)).Status);
        var done=await d.Head();
        Assert.Equal((Text(24),Text(0)),(done.Physical,done.Unreceived));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1059_zero_same_transaction_late_commit_other_dispatch_and_spent()
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,12,2);
        var d=await ArrivalWarehouse(g);
        var due=PairDue(a,true,"split-zero",12);
        var head=await d.Head(due);
        var tail=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,4,12)],8));
        await g.Issue(tail,g.Approve(tail,null,null));
        Assert.Equal("SUCCEEDED",(await g.Post(tail)).Status);
        var first=await d.Plan("TRANSIT_RECEIVE",(null,d.B,[Segment(a,4,8)],4));
        var proof=WithBasis(d.Approve(first,head,24,a),x=>Paired(x,a,due,null,102,104));
        var effects=StockPostingLegsV1.Plan(first.Manifest,first.Request,first.Conversions);
        var groups=StockCapacityGroupV1.Groups(Guid.NewGuid(),first.Canonical,proof);
        var front=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,0,4)],4));
        await g.Issue(front,g.Approve(front,null,null));
        await using var peer=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        await peer.Database.OpenConnectionAsync();
        var before=await CapacityFootprint(h);
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        var aborted=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.ExecuteAsync<int>(
            OperationsOwnerV1.Stock,"query",true,async(access,ct)=>
            {
                var tx=h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("zero_dispatch",ct);
                await stock.PostSourceWithinOwnerAsync(access,g.Source,front.Intent,front.Intent.Id,ct);
                await tx.ReleaseSavepointAsync("zero_dispatch",ct);
                var own=await StockCommittedCutV1.Capture(h.Db,ct);
                Assert.NotNull(await Cap.ReadTransit(h.Db,d.Space,effects,own,ct));
                Assert.False(await Cap.CheckTransitReceipts(h.Db,d.Space,groups,effects,own,ct));
                throw new RollbackCapacityProbe();
            },default));
        Assert.IsType<RollbackCapacityProbe>(aborted.InnerException);
        Assert.Equal(before,await CapacityFootprint(h));
        var cut=await StockCommittedCutV1.Capture(peer,default);
        Assert.Equal("SUCCEEDED",(await g.Post(front)).Status);
        Assert.NotNull(await Cap.ReadTransit(peer,d.Space,effects,cut,default));
        Assert.False(await Cap.CheckTransitReceipts(peer,d.Space,groups,effects,cut,default));
        Assert.True(await Cap.CheckTransitReceipts(peer,d.Space,groups,effects,await StockCommittedCutV1.Capture(peer,default),default));

        // 本次只收另一笔的中段。零点随后也收完，末次仍按同一关系收平。
        await d.Issue(first,proof);
        Assert.Equal("SUCCEEDED",(await d.Post(first)).Status);
        foreach(var start in new[]{0,8})
        {
            var next=await d.Plan("TRANSIT_RECEIVE",(null,d.B,[Segment(a,start,start+4)],4));
            await d.Issue(next,WithBasis(d.Approve(next,await d.Head(),24,a),
                x=>Paired(x,a,due,null,100+start/2,102+start/2)));
            Assert.Equal("SUCCEEDED",(await d.Post(next)).Status);
        }
        var done=await d.Head();
        Assert.Equal((Text(24),Text(0)),(done.Physical,done.Unreceived));
    }

    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WP1059_legacy_all_pieces_must_match_even_if_disjoint(bool wrong)
    {
        await using var h=await Seed();
        var g=await FreeSetup(h);
        var a=await g.Receive(g.A,12,2);
        var dispatch=await g.Plan("TRANSIT_DISPATCH",(g.A,null,[Segment(a,4,12)],8));
        var sent=await g.Post(dispatch);
        var leaf=g with {Parent=g.B.LocationId};
        var due=PairDue(a,true,"legacy-multiple");
        var head=await leaf.Head(due);
        var p=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,4,6),Segment(a,6,8)],4));
        var old=WithBasis(leaf.Approve(p,head,18,a),x=>x.Fragment.From==Text(4)
            ?Paired(x,a,due,null,100,101):Paired(x,a,due,null,101,wrong?101.5m:102));
        g.Source.Plans[p.Intent.Id]=Declare(p,old) with {CapacityGroup=null};
        var original=await g.Post(p);
        Assert.Equal("SUCCEEDED",original.Status);
        var half=await leaf.Head();
        Assert.Equal((Text(8),Text(wrong?10:8)),(half.Physical,half.Unreceived));
        var q=await g.Plan("TRANSIT_RECEIVE",(null,g.B,[Segment(a,8,12)],4));
        var pair=new StockTransitPairV1(sent.OperationId,dispatch.Lines.Single().LineKey,new(Text(4),Text(12)),due.Range);
        var proof=WithBasis(leaf.Approve(q,half,18,a),x=>Paired(x,a,due,pair,102,104));
        var metric=Assert.Single(proof.Sets.SelectMany(s=>s.Metrics));
        proof=proof with {Sets=[MetricSet(g.B.WarehouseId,g.B.LocationId,g.Parent,metric),
            MetricSet(g.B.WarehouseId,g.Parent,null)]};
        if(wrong) await RejectConversion(leaf,q,proof);
        else
        {
            await g.Issue(q,proof);
            Assert.Equal("SUCCEEDED",(await g.Post(q)).Status);
            var done=await leaf.Head();
            Assert.Equal((Text(16),Text(0)),(done.Physical,done.Unreceived));
        }
        Assert.Equal(FormalJson(original),FormalJson(await g.Post(p)));
    }

    // 捕获本次实跑的 SQL 和参数，再对同结构的隔离临时表查看实际执行计划。
    private sealed class TransitQueryProbe : DbCommandInterceptor
    {
        internal bool HideRelease;
        internal readonly Dictionary<int,(string Sql,(string Name,object Value)[] Args)> Reads=new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData,InterceptionResult<DbDataReader> result,CancellationToken cancellationToken=default)
        {
            if(command.CommandText.Contains("/* stock-transit-release */",StringComparison.Ordinal))
            {
                var args=command.Parameters.Cast<DbParameter>().Select(p=>(p.ParameterName,p.Value!)).ToArray();
                var size=args.Select(p=>p.Item2).OfType<string[]>().First().Length;
                Reads[size]=(command.CommandText,args);
                if(HideRelease) command.CommandText="SELECT * FROM ("+command.CommandText+") AS hidden WHERE false";
            }
            return base.ReaderExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    private async Task TransitReleasePlans(Harness h,TransitQueryProbe probe)
    {
        Assert.True(probe.Reads.ContainsKey(1) && probe.Reads.ContainsKey(2));
        await using var tx=await h.Db.Database.BeginTransactionAsync();
        await using var cmd=h.Db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction=tx.GetDbTransaction();
        cmd.CommandText="""
            CREATE TEMP TABLE probe_used (LIKE cp6_capacity_v1.used_ranges INCLUDING INDEXES) ON COMMIT DROP;
            CREATE TEMP TABLE probe_shares (LIKE cp6_capacity_v1.shares INCLUDING INDEXES) ON COMMIT DROP;
            CREATE TEMP TABLE probe_ops (LIKE cp6_capacity_v1.operations INCLUDING INDEXES) ON COMMIT DROP;
            INSERT INTO probe_used SELECT * FROM cp6_capacity_v1.used_ranges WHERE tenant_id=@tenant;
            INSERT INTO probe_shares SELECT * FROM cp6_capacity_v1.shares WHERE tenant_id=@tenant;
            INSERT INTO probe_ops SELECT * FROM cp6_capacity_v1.operations WHERE tenant_id=@tenant;
            INSERT INTO probe_used
            SELECT u.environment_id,u.sandbox_id,u.tenant_id,u.domain_key,lpad(i::text,64,'0'),lpad(i::text,64,'0'),
                'RELEASED',0,1,1 FROM (SELECT * FROM probe_used LIMIT 1) u CROSS JOIN generate_series(1,60000) i;
            INSERT INTO probe_shares
            SELECT environment_id,sandbox_id,tenant_id,domain_key,share_key,'PHYSICAL',0,1,1,
                convert_to(repeat('b',512),'UTF8'),repeat('f',64),operation_key FROM probe_used WHERE share_key=operation_key;
            INSERT INTO probe_ops
            SELECT environment_id,sandbox_id,tenant_id,domain_key,operation_key,'x'::bytea,repeat('f',64),
                'x'::bytea,'x'::bytea,repeat('f',64) FROM probe_used WHERE share_key=operation_key;
            ANALYZE probe_used;
            ANALYZE probe_shares;
            ANALYZE probe_ops;
            """;
        var tenant=cmd.CreateParameter();
        tenant.ParameterName="tenant";
        tenant.Value=h.Tenant;
        cmd.Parameters.Add(tenant);
        await cmd.ExecuteNonQueryAsync();
        foreach(var (size,(sql,args)) in probe.Reads.OrderBy(p=>p.Key))
        {
            cmd.Parameters.Clear();
            foreach(var (name,value) in args)
            {
                var p=cmd.CreateParameter();
                p.ParameterName=name;
                p.Value=value;
                cmd.Parameters.Add(p);
            }
            cmd.CommandText="EXPLAIN (ANALYZE,BUFFERS,COSTS OFF,TIMING OFF) "+sql
                .Replace("cp6_capacity_v1.used_ranges","probe_used").Replace("cp6_capacity_v1.shares","probe_shares")
                .Replace("cp6_capacity_v1.operations","probe_ops");
            await using var reader=await cmd.ExecuteReaderAsync();
            var plan=new List<string>();
            while(await reader.ReadAsync()) plan.Add(reader.GetString(0));
            output.WriteLine($"同域另加 60000 条，取 {size} 个释放段。");
            foreach(var line in plan) output.WriteLine(line);
            Assert.Matches($@"actual rows={size}(\.0+)? loops=1",plan[0]);
            Assert.DoesNotContain(plan,line=>line.Contains("Seq Scan on probe_",StringComparison.Ordinal));
            foreach(var table in new[]{"probe_used","probe_shares","probe_ops"})
                Assert.Contains(plan,line=>line.Contains(table+"_pkey",StringComparison.Ordinal));
        }
    }
}
