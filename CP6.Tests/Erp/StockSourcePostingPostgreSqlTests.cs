using System.Globalization;
using Cap = CP6.Core.Services.Wms.CapacityOccupancyStoreV1;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 只模拟上游已保存的来源与质量决定。读取、两条账腿、库存、原结果及队列运行在真实库存 Owner 和 PostgreSQL 内。
    private sealed class SimulatedQuantitySource : IStockQuantitySourceV1
    {
        public IStockCapacityGroupSourceV1? CapacityGroups { get; set; }
        public string Producer { get; init; } = "SIMULATED-STOCK-SOURCE";
        internal readonly Dictionary<Guid,StockPostingAuthorityV1> Plans=new();
        internal bool Visible=true;
        internal string? AbortOnce;
        internal int Decisions;
        internal StockSourceRejectionV1? FinalRejection;
        internal StockClaimCorrectionV1? ClaimCorrection;

        public async Task<StockClaimCorrectionAdmissionV1?> ReadClaimCorrectionAsync(CP6Context db,OperationsAccessV1 access,
            StockSourceCanonicalV1 locator,bool forWrite,CancellationToken ct)
        {
            if (ClaimCorrection is not { } correction || correction.Locator!=locator) return null;
            var original=await ReadPlanAsync(db,access,correction.OriginalPlan,ct);
            return original is null ? null : new(original.Scope,correction);
        }
        public Task<StockSourceRejectionV1?> HoldFinalRejectionAsync(CP6Context db,OperationsAccessV1 current,
            StockPostingAuthorityV1 plan,CancellationToken ct)=>Task.FromResult(FinalRejection?.Intent==plan.Intent ? FinalRejection : null);


        public Task<StockPostingAuthorityV1?> ReadPlanAsync(CP6Context db,OperationsAccessV1 reader,ReturnStockPlanRefV1 intent,CancellationToken ct)
        {
            if (!Visible || !Plans.TryGetValue(intent.Id,out var plan) || plan.Intent!=intent) return Task.FromResult<StockPostingAuthorityV1?>(null);
            return Task.FromResult<StockPostingAuthorityV1?>(plan with
                { Scope=plan.Scope with { Transaction=db.Database.CurrentTransaction!,Actor=reader.ActorId } });
        }
        public Task<StockPostingAuthorityV1?> HoldCurrentAsync(CP6Context db,OperationsAccessV1 current,ReturnStockPlanRefV1 intent,CancellationToken ct)
            =>ReadPlanAsync(db,current,intent,ct);
        public async Task<StockSourceClosureV1?> HoldClosureAsync(CP6Context db,OperationsAccessV1 actor,ReturnStockPlanRefV1 intent,
            FulfilmentRefV1 decision,CancellationToken ct)
        {
            var plan=await ReadPlanAsync(db,actor,intent,ct);
            return plan==null || decision.Id!="closure/"+intent.Id.ToString("D") ? null : new(plan,decision,true);
        }

        public Task<bool> CanReadOriginalAsync(CP6Context db,OperationsAccessV1 reader,StockPostingOriginalV1 original,CancellationToken ct)
            =>Task.FromResult(Visible);
        public async Task RequireFinalAsync(CP6Context db,OperationsAccessV1 current,StockPostingAuthorityV1 admitted,
            ReturnStockResponseV1 result,CancellationToken ct)
        {
            Decisions++;
            Assert.Same(admitted.Scope.Transaction,db.Database.CurrentTransaction);
            Assert.Equal(current.ActorId,admitted.Scope.Actor);
            if (AbortOnce is {} abort)
            {
                AbortOnce=null;
                if (abort=="40001") await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE serialization_failure; END $$",ct);
                else if (abort=="40P01") await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE deadlock_detected; END $$",ct);
                else throw new InvalidOperationException("模拟最终准入撤回");
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox()
    {
        var fault=new CommitFault();
        await using var h=await Seed(fault);
        var receipt=await PhysicalReturnSetup(h,false);
        await EngineeringAction(h,"wms-stock","query");
        await EngineeringAction(h,"wms-stock","edit");
        var admin=await h.Db.Database.SqlQueryRaw<Guid?>("""SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton""").SingleOrDefaultAsync();
        if (admin==null) await RegisterScope(h);
        var warehouse=await h.Db.Warehouses.AsNoTracking().SingleAsync(w=>w.WarehouseCd=="W01");
        var a=await h.Db.Locations.AsNoTracking().SingleAsync(l=>l.WarehouseCd=="W01" && l.LocationCd=="RMA-Q");
        var warehouseB=new CP6.Entity.DomainModels.Wms.Warehouse {WarehouseCd="POST-W",WarehouseName="跨站点验收仓",AllowNegative=true};
        var siteB=Guid.NewGuid();
        h.Db.Space_Sites.Add(new(){Id=siteB,SiteCode="POST-B",SiteName="跨站点验收"});
        h.Db.Warehouses.Add(warehouseB);
        var b=new CP6.Entity.DomainModels.Wms.Location {WarehouseCd=warehouseB.WarehouseCd,LocationCd="POST-B",AreaCd="A",LocationName="数量过账验收点"};
        h.Db.Locations.Add(b);
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        var sandbox=Guid.NewGuid();
        var source=new SimulatedQuantitySource();
        var owner=FormalRmaAuthority(h);
        var stock=new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        var originalLine=await h.Db.OutboundOrderDetails.AsNoTracking().SingleAsync(d=>d.Id==Guid.Parse(receipt.Case.ShipmentLineId));
        var product=originalLine.ProductCd;
        var dimension=receipt.Case.Dimensions with { Lot=new("TRACKED","SIM-LOT","SIM-LOT",null) };
        var unit=dimension.BaseUomRef;
        FulfilmentRefV1 Ref(string key)=>new(source.Producer,key,"1",RmaFormalStoreV1.Digest(key));
        var here=new ReturnStockPlaceV1("LOCATION",warehouse.Id,a.Id);
        var there=new ReturnStockPlaceV1("LOCATION",warehouseB.Id,b.Id);
        var transit=new { kind="TRANSIT",transitAccountRef=Ref("TRANSIT") };
        var external=new { kind="EXTERNAL",custodyReceiptRef=Ref("CUSTODY") };
        var consumed=new { kind="CONSUMED",consumptionRef=Ref("CONSUMED") };
        async Task<ReturnStockPlanRefV1> Plan(string kind,string quantity,object? from,object to,ReturnStockSpanV1[] spans,
            string? direction=null,ReturnStockReceiptRefV1? returned=null)
        {
            var id=Guid.NewGuid();
            var key=id.ToString("D");
            var wire=new ReturnStockWireSourceV1(source.Producer,"APPROVED",key,"1",key,"1");
            var authority=Ref(key); var allowance=Ref(key+"/allowance");
            var use=new ReturnStockUseV1(StockPostingManifestV1.Action(kind),dimension.OriginPurposeRef,null,null);
            var input=new ReturnStockSourceUseV1(wire,allowance,unit,null);
            var place=from ?? to;
            var locations=new[]{from,to}.OfType<ReturnStockPlaceV1>().Select(l=>l.LocationId).Distinct().ToArray();
            var pools=await (from s in h.Db.Stocks join l in h.Db.Locations on new {s.WarehouseCd,s.LocationCd} equals new {l.WarehouseCd,l.LocationCd}
                where locations.Contains(l.Id) && s.ProductCd==product && s.LotNo=="SIM-LOT" select s.Id).ToArrayAsync();
            var expected=new List<ReturnStockPoolVersionV1>();
            foreach(var pool in pools)
            {
                var revision=await h.Db.Database.SqlQuery<long>($"""SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences WHERE tenant_id={h.Tenant} AND pool_id={pool}""").SingleAsync();
                expected.Add(new(pool,revision.ToString(CultureInfo.InvariantCulture)));
            }
            object line=kind switch {
                "RECEIPT"=>new {clientLineKey=key,dimensions=dimension,destination=to,inputQuantity=quantity,sourceUse=input,
                    qualityBasis=new ReturnStockQualityV1("EXPLICIT_SKIP",Ref("QA"))},
                "ADJUSTMENT"=>new {clientLineKey=key,direction,dimensions=direction=="GAIN" ? dimension : null,place,
                    spans,inputQuantity=quantity,sourceUse=input,countOrDisposalDecision=Ref("COUNT")},
                "RETURN"=>new {clientLineKey=key,spans,sourcePlace=from,destination=to,inputQuantity=quantity,sourceUse=input,
                    retainedClaimIds=Array.Empty<Guid>(),returnQuality=new ReturnStockReturnQualityV1("REACCEPTED",Ref("QA"))},
                "CONSUME" or "SHIP"=>new {clientLineKey=key,spans,sourcePlace=from,destination=to,inputQuantity=quantity,sourceUse=input,
                    reservationMode="AUTHORIZED_FREE",claimSpends=Array.Empty<object>(),freeIssueAuthority=Ref("FREE")},
                _=>new {clientLineKey=key,spans,sourcePlace=from,destination=to,inputQuantity=quantity,sourceUse=input,retainedClaimIds=Array.Empty<Guid>()}
            };
            var part=new ReturnStockPartV1(key,wire,new(source.Producer,key,kind),quantity,unit,quantity,unit,allowance,StockPostingBusinessV1.Line(line));
            var manifest=new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1",wire,kind,use.Action,DateTimeOffset.UnixEpoch,
                [part],authority,new("SIMULATED-SITE",Ref("SITE"),Ref("SITE").Digest));
            var data=kind=="RETURN" ? JsonSerializer.SerializeToElement(new { kind,originalMovementRef=returned,lines=new[]{line} },RmaJson) :
                JsonSerializer.SerializeToElement(new {kind,lines=new[]{line}},RmaJson);
            var request=new ReturnStockPlanRequestV1(wire,Ref(key+"/manifest") with {Digest=RmaFormalStoreV1.Digest(manifest)},
                manifest.OccurredAt,use,expected.ToArray(),data,"已批准模拟数量计划");
            var intent=new ReturnStockPlanRefV1(id,"1",RmaFormalStoreV1.Digest(request));
            source.Plans.Add(id,new(new(h.Tenant,h.User,ScopeEnvironment,"DEMO",null!,sandbox),intent,new(source.Producer,key),manifest,request,
                authority,[new(key,dimension,product,"SIM-LOT",null,allowance,unit,quantity,use,Ref("PURPOSE"),Ref("QA"),"RELEASED",
                    Ref("FREE"),Ref("COUNT"),[],locations.Select(loc=>new StockPostingPlaceAuthorityV1(loc==b.Id ? warehouseB.Id : warehouse.Id,loc,loc==b.Id ? siteB : dimension.SiteId,Ref(loc.ToString("D")))).ToArray())],new Dictionary<FulfilmentRefV1,StockPostingConversionV1>()));
            return intent;
        }
        Task<ReturnStockResponseV1> Post(ReturnStockPlanRefV1 intent,Guid? command=null)=>owner.ExecuteAsync(
            OperationsOwnerV1.Stock,"query",true,(access,t)=>stock.PostSourceWithinOwnerAsync(access,source,intent,command??intent.Id,t),default);
        async Task<int> Count()=>await h.Db.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.outbox WHERE tenant_id={h.Tenant} AND event_type='STOCK_QUANTITY_POSTED'""").SingleAsync();

        var arrival=await Plan("RECEIPT","10",null,here,[]);
        source.AbortOnce="40001";
        var first=await Post(arrival);
        Assert.Equal(2,source.Decisions);
        Assert.Equal(1,await Count());
        Assert.Equal(FormalJson(first),FormalJson(await Post(arrival)));
        ReturnStockPlanRefV1 WrapArrival(string quantity)
        {
            var current=source.Plans[arrival.Id];
            var wrapper=Guid.NewGuid();
            var wire=current.Manifest.Parent with { ExecutionKey=wrapper.ToString("D") };
            var data=System.Text.Json.Nodes.JsonNode.Parse(current.Request.Data.GetRawText())!;
            var line=data["lines"]![0]!;
            line["sourceUse"]!["source"]=JsonSerializer.SerializeToNode(wire,RmaJson);
            line["inputQuantity"]=quantity;
            var part=current.Manifest.Parts.Single() with { Source=wire,InputQuantity=quantity,BaseQuantity=quantity,
                LineBusinessDigest=StockPostingBusinessV1.Line(line) };
            var manifest=current.Manifest with {Parent=wire,Parts=[part]};
            var request=current.Request with { Source=wire,Data=JsonSerializer.SerializeToElement(data),
                ExecutionManifestRef=current.Request.ExecutionManifestRef with {Digest=RmaFormalStoreV1.Digest(manifest)} };
            var intent=new ReturnStockPlanRefV1(wrapper,"1",RmaFormalStoreV1.Digest(request));
            source.Plans.Add(wrapper,current with {Intent=intent,Manifest=manifest,Request=request,
                Alias=new(current.Canonical,new(source.Producer,wire.ExecutionKey),Ref("approved-wrapper/"+wire.ExecutionKey))});
            return intent;
        }
        var wrapped=WrapArrival("10.00000000");
        var published=source.Plans[wrapped.Id];
        source.Plans[wrapped.Id]=published with {Alias=null};
        Assert.Equal("SOURCE_BINDING_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Post(wrapped))).Message);
        source.Plans[wrapped.Id]=published;
        Assert.Equal(FormalJson(first),FormalJson(await Post(wrapped)));
        Assert.Equal(FormalJson(first),FormalJson(await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (access,t)=>stock.ReadSourceCommandWithinOwnerAsync(access,source,wrapped.Id,t),default)));
        Assert.Equal("SAME_KEY_DIFFERENT_PAYLOAD",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Post(WrapArrival("9")))).Message);
        Assert.Equal(1,await Count());
        var root=Assert.Single(first.Result!.Roots).RootId;
        ReturnStockSpanV1[] Range(string start,string end)=>[new(root,start,end)];
        var move=await Plan("MOVE","4",here,there,Range("0","4"));
        source.AbortOnce="40P01";
        Assert.Equal(2,(await Post(move)).Result!.RelatedMovementIds.Length);
        Assert.Equal(4,source.Decisions);
        Assert.Equal(dimension.SiteId,await h.Db.Database.SqlQuery<Guid>($"""
            SELECT origin_site AS "Value" FROM cp6_stock_posting_v1.root_identities WHERE tenant_id={h.Tenant} AND root_id={root}
            """).SingleAsync());
        Assert.Equal(2,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(DISTINCT dimension_digest)::int AS "Value" FROM cp6_stock_posting_v1.pool_writes
            WHERE tenant_id={h.Tenant} AND lot='SIM-LOT'
            """).SingleAsync());
        var impossible=await Plan("MOVE","1",there,here,Range("7","8"));
        Assert.Equal("STOCK_ROOT_POSITION_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Post(impossible))).Message);
        foreach(var badIdentity in new[] {dimension with { Owner=new("CUSTOMER",Ref("ALIEN")) },
            dimension with { TechnicalIdentity=new("KNOWN",Ref("OTHER-TECH"),null) },dimension with { HandlingUnitRef=Ref("OTHER-LPN") }})
        {
            var wrong=await Plan("MOVE","1",there,here,Range("1","2"));
            var plan=source.Plans[wrong.Id];
            source.Plans[wrong.Id]=plan with { Lines=[plan.Lines[0] with { Dimensions=badIdentity }] };
            Assert.Equal("STOCK_ROOT_DIMENSION_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Post(wrong))).Message);
        }
        await Post(await Plan("TRANSIT_DISPATCH","2",there,transit,Range("0","2")));
        await Post(await Plan("TRANSIT_RECEIVE","2",transit,here,Range("0","2")));
        var ship=await Post(await Plan("SHIP","2",here,external,Range("0","2")));
        var badReturn=await Plan("RETURN","2",external,there,Range("0","2"),returned:first.Result.Receipt);
        Assert.Equal("STOCK_RETURN_ORIGINAL_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Post(badReturn))).Message);
        await Post(await Plan("RETURN","2",external,there,Range("0","2"),returned:ship.Result!.Receipt));
        await Post(await Plan("CONSUME","1",there,consumed,Range("0","1")));
        var gain=await Post(await Plan("ADJUSTMENT","3",null,here,[],"GAIN"));
        var gained=Assert.Single(gain.Result!.Roots).RootId;
        await Post(await Plan("ADJUSTMENT","1",here,here,[new(gained,"1","2")],"LOSS"));
        Assert.Equal(9,await Count());
        Assert.Equal(11m,await h.Db.Stocks.Where(s=>s.LotNo=="SIM-LOT").SumAsync(s=>s.PhysicalQty));
        var rejected=await Plan("MOVE","1",here,there,Range("8","9"));
        source.AbortOnce="FINAL";
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Post(rejected));
        Assert.Equal(9,await Count());
        Assert.Equal(11m,await h.Db.Stocks.Where(s=>s.LotNo=="SIM-LOT").SumAsync(s=>s.PhysicalQty));
        Assert.Equal(FormalJson(first),FormalJson(await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (access,t)=>stock.ReadSourceCommandWithinOwnerAsync(access,source,arrival.Id,t),default)));
        var stale=await Plan("MOVE","1",here,there,Range("7","8"));
        await h.Db.Locations.Where(l=>l.Id==b.Id).ExecuteUpdateAsync(change=>change.SetProperty(l=>l.CapacityQty,1m));
        Assert.Equal("STOCK_LOCATION_CAPACITY_EXCEEDED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Post(rejected))).Message);
        Assert.Equal(9,await Count());
        var before=await h.Db.Stocks.Where(s=>s.LotNo=="SIM-LOT" && s.LocationCd==a.LocationCd).Select(s=>s.PhysicalQty).SingleAsync();
        Assert.Equal(8m,before);
        await h.Db.Locations.Where(l=>l.Id==b.Id).ExecuteUpdateAsync(change=>change.SetProperty(l=>l.CapacityQty,0m));
        fault.Armed=true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Post(rejected))).Message);
        Assert.Equal(10,await Count());
        var recovered=await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (access,t)=>stock.ReadSourceCommandWithinOwnerAsync(access,source,rejected.Id,t),default);
        Assert.Equal(FormalJson(recovered),FormalJson(await Post(rejected)));
        Assert.Equal(10,await Count());
        Assert.Equal("STOCK_POOL_VERSION_CONFLICT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Post(stale))).Message);
        var closing=await Plan("MOVE","1",here,there,Range("7","8"));
        var decision=Ref("closure/"+closing.Id.ToString("D"));
        Task<ReturnStockResponseV1> Seal(FulfilmentRefV1 proof)=>owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,
            (access,t)=>stock.SealSourceWithinOwnerAsync(access,source,closing,closing.Id,proof,t),default);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Seal(decision))).Status);
        await EngineeringAction(h,"wms-stock","operation.seal");
        Assert.Equal("STOCK_SOURCE_CLOSURE_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Seal(Ref("wrong")))).Message);
        var tombstone=await Seal(decision);
        Assert.Equal("SEALED_NO_EFFECT",tombstone.Status);
        Assert.Equal(FormalJson(tombstone),FormalJson(await Seal(decision)));
        Assert.Equal(FormalJson(tombstone),FormalJson(await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",false,
            (a,t)=>stock.ReadSourceCommandWithinOwnerAsync(a,source,closing.Id,t),default)));
        Assert.Equal(410,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Post(closing))).Status);
        Assert.Equal(10,await Count());
        Assert.Equal(0m,await h.Db.Database.SqlQuery<decimal>($"""
            SELECT amount AS "Value" FROM cp6_stock_posting_v1.source_uses WHERE tenant_id={h.Tenant}
            AND origin_key={closing.Id.ToString("D")}
            """).SingleAsync());
        var deniedPlan=await Plan("CONSUME","1",here,consumed,Range("9","10"));
        source.FinalRejection=new(deniedPlan,Ref("QUALITY-HARD-REJECTION"),"QUALITY_DISPOSITION_REJECTED");
        var denied=await Post(deniedPlan);
        Assert.Equal("REJECTED",denied.Status);
        source.FinalRejection=null;
        Assert.Equal(FormalJson(denied),FormalJson(await Post(deniedPlan,Guid.NewGuid())));
        Assert.Equal(10,await Count());
        var rivalA=await Plan("CONSUME","1",here,consumed,Range("9","10"));
        var rivalB=await Plan("CONSUME","1",here,consumed,Range("9","10"));
        await using var secondDb=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var secondOwner=FormalRmaAuthority(h with {Db=secondDb});
        var secondStock=new StockMovementService(secondDb,new WmsSequenceService(secondDb),owner:secondOwner);
        async Task<bool> Compete(OperationsOwnerV1 authority,StockMovementService mover,ReturnStockPlanRefV1 intent)
        {
            try
            {
                await authority.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,
                    (a,t)=>mover.PostSourceWithinOwnerAsync(a,source,intent,intent.Id,t),default);
                return true;
            }
            catch (OrderPriceCorrectionException error) when (error.Message is "STOCK_POOL_VERSION_CONFLICT" or "STOCK_ROOT_POSITION_MISMATCH")
            { return false; }
        }
        Assert.Single((await Task.WhenAll(Compete(owner,stock,rivalA),Compete(secondOwner,secondStock,rivalB))).Where(w=>w));
        Assert.Equal(11,await Count());
        Assert.Equal(10m,await h.Db.Stocks.Where(s=>s.LotNo=="SIM-LOT").SumAsync(s=>s.PhysicalQty));
        await AssertReceiptCapacity(h,source,sandbox,warehouse.Id,(qty,place)=>Plan("RECEIPT",qty,null,place,[]),
            (place,span)=>Plan("MOVE","10",place,here,[span]),intent=>Post(intent));
        source.Visible=false;
        Assert.Equal("STOCK_ORIGINAL_NOT_FOUND",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Post(arrival))).Message);
    }

    private static async Task AssertReceiptCapacity(Harness h,SimulatedQuantitySource source,Guid sandbox,Guid warehouse,
        Func<string,ReturnStockPlaceV1,Task<ReturnStockPlanRefV1>> receipt,
        Func<ReturnStockPlaceV1,ReturnStockSpanV1,Task<ReturnStockPlanRefV1>> move,Func<ReturnStockPlanRefV1,Task<ReturnStockResponseV1>> post)
    {
        var dock=new CP6.Entity.DomainModels.Wms.Location {WarehouseCd="W01",LocationCd="POST-CAP",AreaCd="A",LocationName="到货占容验收"};
        h.Db.Locations.Add(dock); await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        var destination=new ReturnStockPlaceV1("LOCATION",warehouse,dock.Id);
        var space=new Cap.Space(ScopeEnvironment,"SIMULATION",sandbox);
        var domain=new Cap.Domain(warehouse,dock.Id,new("LOAD","1"),new("EA","1"),new("EXACT8","1"));
        Cap.Evidence Evidence(string role)=>new(role,Guid.NewGuid(),"1",RmaFormalStoreV1.Digest(role));
        var approved=Evidence("SIMULATED-IN-DECISION");
        var obligation=new Cap.Share(new("SIMULATED-IN","arrival-40","unreceived"),"UNRECEIVED",Evidence("SIMULATED-TASK"),
            new("EA","1"),new("1000.00000000","1040.00000000"),"40.00000000",Evidence("CONVERSION"),approved);
        await using (var setup=await h.Db.Database.BeginTransactionAsync())
        {
            var cap=await Cap.Open(h.Db,space,[domain]);
            await cap.Register(new("SIMULATED-TASK","register-40"),domain,obligation,new("0","110.00000000",approved));
            await cap.BindAlias(new("SIMULATED-TASK","bind-40"),domain,obligation.Key,new("IN","same-40",approved),new("1","110.00000000",approved));
            await setup.CommitAsync();
        }
        async Task<Cap.Snapshot> LoadCapacity()
        {
            await using var tx=await h.Db.Database.BeginTransactionAsync();
            var view=await (await Cap.Open(h.Db,space,[domain])).Read(domain);
            await tx.CommitAsync(); return view;
        }
        async Task<ReturnStockPlanRefV1> ReceiptCapacity(string quantity,string kind,string limit)
        {
            var request=await receipt(quantity,destination);
            var state=source.Plans[request.Id];
            var metric=decimal.Parse(quantity,CultureInfo.InvariantCulture).ToString("0.00000000",CultureInfo.InvariantCulture);
            var f=new StockCapacityFragmentV1(null,"0",quantity,kind,kind=="KNOWN_NONE" ? null : obligation.Key,
                kind=="KNOWN_NONE" ? null : new("1000.00000000","1010.00000000"),metric,Evidence("CONVERSION"),approved,approved,1,1);
            var cut=new StockCapacityCutV1(domain,"TO",new((await LoadCapacity()).Revision,limit,approved),[f]);
            source.Plans[request.Id]=state with {Lines=[state.Lines.Single() with {Capacity=[cut]}]};
            return request;
        }
        await post(await ReceiptCapacity("60","KNOWN_NONE","100.00000000"));
        var beforeReceipt=await LoadCapacity();
        Assert.Equal(("60.00000000","40.00000000","100.00000000"),(beforeReceipt.Physical,beforeReceipt.Unreceived,beforeReceipt.Total));
        var missingAllocation=await receipt("10",destination);
        Assert.Equal("STOCK_CAPACITY_SOURCE_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>post(missingAllocation))).Message);
        var realization=await ReceiptCapacity("10","REALIZE_UNRECEIVED","100.00000000");
        source.AbortOnce="FINAL";
        await Assert.ThrowsAsync<InvalidOperationException>(()=>post(realization));
        Assert.Equal(beforeReceipt,await LoadCapacity());
        Assert.Equal(60m,await h.Db.Stocks.Where(z=>z.LocationCd==dock.LocationCd).SumAsync(z=>z.PhysicalQty));
        var realized=await post(realization);
        Assert.Equal(FormalJson(realized),FormalJson(await post(realization)));
        Assert.Equal(realized.Result!.Roots.Single().RootId,Assert.Single(realized.Result.CapacityTransitions!).Root);
        var after=await LoadCapacity();
        Assert.Equal(("70.00000000","30.00000000","100.00000000"),(after.Physical,after.Unreceived,after.Total));
        var independent=await ReceiptCapacity("10","KNOWN_NONE","105.00000000");
        Assert.Equal("CAPACITY_LIMIT_EXCEEDED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>post(independent))).Message);
        Assert.Equal(after,await LoadCapacity());
        var separate=await post(await ReceiptCapacity("10","KNOWN_NONE","110.00000000"));
        Assert.Equal("110.00000000",(await LoadCapacity()).Total);
        Assert.Equal(80m,await h.Db.Stocks.Where(z=>z.LocationCd==dock.LocationCd).SumAsync(z=>z.PhysicalQty));
        var physical=Assert.Single(separate.Result!.CapacityTransitions!);
        var departure=await move(destination,new(physical.Root,"0","10"));
        var moving=source.Plans[departure.Id];
        var release=new StockCapacityFragmentV1(physical.Root,"0","10","RELEASE_PHYSICAL",
            new("WMS-STOCK-01",physical.Root.ToString("D"),physical.OperationKey),new("0.00000000","10.00000000"),
            "10.00000000",Evidence("CONVERSION"),approved,approved,1,1);
        var gate=new StockCapacityCutV1(domain,"FROM",new((await LoadCapacity()).Revision,"110.00000000",approved),[release]);
        source.Plans[departure.Id]=moving with {Lines=[moving.Lines.Single() with {Capacity=[gate]}]};
        await post(departure);
        Assert.Equal("100.00000000",(await LoadCapacity()).Total);
        Assert.Equal(70m,await h.Db.Stocks.Where(z=>z.LocationCd==dock.LocationCd).SumAsync(z=>z.PhysicalQty));

        var scale=new CP6.Entity.DomainModels.Wms.Location {WarehouseCd="W01",LocationCd="POST-WEIGHT",AreaCd="A",LocationName="按千克占容验收"};
        h.Db.Locations.Add(scale); await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        var kg=domain with {LocationId=scale.Id,Uom=new("KG","1")};
        await using (var setup=await h.Db.Database.BeginTransactionAsync())
        {
            await Cap.Open(h.Db,space,[kg]); await setup.CommitAsync();
        }
        var measured=await receipt("10",new("LOCATION",warehouse,scale.Id));
        var measuring=source.Plans[measured.Id];
        var kgGate=new StockCapacityCutV1(kg,"TO",new("0","5.00000000",approved),[new(null,"0","10","KNOWN_NONE",
            null,null,"5.00000000",Evidence("EA-TO-KG"),approved,approved,1,2)]);
        var wrongGate=kgGate with {Fragments=[kgGate.Fragments[0] with {MetricQuantity="10.00000000"}]};
        source.Plans[measured.Id]=measuring with {Lines=[measuring.Lines[0] with {Capacity=[wrongGate]}]};
        Assert.Equal("STOCK_CAPACITY_SOURCE_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>post(measured))).Message);
        source.Plans[measured.Id]=measuring with {Lines=[measuring.Lines[0] with {Capacity=[kgGate]}]};
        await post(measured);
        await using (var verify=await h.Db.Database.BeginTransactionAsync())
        {
            var snapshot=await (await Cap.Open(h.Db,space,[kg])).Read(kg);
            Assert.Equal("5.00000000",snapshot.Physical); Assert.Equal("KG",snapshot.Domain.Uom.Id);
            Assert.Equal(10m,await h.Db.Stocks.Where(z=>z.LocationCd==scale.LocationCd).SumAsync(z=>z.PhysicalQty));
            await verify.CommitAsync();
        }
    }
}
