using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Replenish;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using static CP6.Core.Services.Wms.Replenish.ReplenishPlanningValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task RepBasis_savepoint_release_and_outer_rollback_never_expose_staged_original()
    {
        await using var h=await Seed();
        var f=await RepSetup(h);
        var suggestion=await f.Owner.SuggestAsync(SuggestInput(f.Observation));
        var store=new ReplenishPlanningStoreV1(h.Db,ScopeEnvironment);
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId=h.Tenant });
        var other=new ReplenishPlanningStoreV1(peer,ScopeEnvironment);
        var key=Guid.NewGuid().ToString("D");
        async Task Stage()=>await store.SaveCommand(h.User,key,"generate",Hash(suggestion),Guid.Parse(suggestion.Ref.Id),suggestion,default);
        await using(var tx=await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("before_command");
            await Stage();
            Assert.Null(await store.Command(h.User,key,default));
            Assert.Null(await other.Command(h.User,key,default));
            await tx.RollbackToSavepointAsync("before_command");
            Assert.Null(await store.Command(h.User,key,default));
            await Stage();
            await tx.ReleaseSavepointAsync("before_command");
            Assert.Null(await store.Command(h.User,key,default));
            Assert.Null(await other.Command(h.User,key,default));
            await tx.RollbackAsync();
        }
        Assert.Null(await other.Command(h.User,key,default));
        await using var reader=await peer.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        Assert.Null(await other.Command(h.User,key,default));
        await using(var tx=await h.Db.Database.BeginTransactionAsync())
        {
            await Stage();
            await tx.CommitAsync();
        }
        Assert.Null(await other.Command(h.User,key,default));
        await reader.CommitAsync();
        Assert.NotNull(await store.Command(h.User,key,default));
    }

    [Fact]
    public void RepBasis_total_quantity_is_wide_but_commands_and_mixed_dimensions_stay_separate()
    {
        var maximum=Number("9999999999999",positive:true);
        Assert.Equal("19999999999998.00000000",Text(maximum+maximum));
        Assert.Equal(400,Assert.Throws<OrderPriceCorrectionException>(()=>Number("19999999999998")).Status);
        Assert.Throws<OrderPriceCorrectionException>(()=>Number("1.000000001"));
        var root=RepReference("STOCK",Guid.NewGuid().ToString());
        var first=new RepSpanV1(root,"0","2");
        var alias=first with {RootRef=root with {Id=root.Id.ToUpperInvariant()}};
        Assert.Equal(Number("2"),Union([first,alias]));
        var slot=Slot(root,root,root,root,root);
        Assert.Equal(slot,Slot(root with {Id=Guid.Parse(root.Id).ToString("B").ToUpperInvariant(),Version="2",Digest=Hash("新版")},root,root,root,root));
        Assert.NotEqual(Slot(root with {Id="Pick"},root,root,root,root),Slot(root with {Id="PICK"},root,root,root,root));
        Assert.NotEqual(slot,Slot(root,root,root,RepReference("MASTER","other"),root));
        Assert.NotEqual(slot,Slot(root,root,root,root,RepReference("MASTER","KG")));
    }

    [CurrentPermissionPostgresFact]
    public async Task RepBasis_exact_target_3_incoming_2_source_20_and_lagging_transfer()
    {
        await using var h=await Seed();
        var f=await RepSetup(h,"3");
        var o=f.Observation;
        var source=o.Roots[0] with { Span=o.Roots[0].Span with { To="20" } };
        var incoming=new RepIncomingObservationV1("task",LegacySlot(o.Locations[2].Ref,o.Rules[0].ProductRef,
            o.Rules[0].TechnicalRef,o.Rules[0].OwnerRef,o.Rules[0].BaseUomRef),
            [new(RepReference("STOCK","in-transit"),"0","2")],"COMPLETE");
        o=NewCut(o) with { Roots=[source],Incoming=[incoming,incoming with {IntentKey="transfer"}] };
        await f.Owner.PublishSimulationAsync(new(o));
        var original=await f.Owner.SuggestAsync(SuggestInput(o));
        var row=Assert.Single(original.Rows);
        Assert.Equal("5.00000000",row.Proposed!.Value);
        Assert.Equal("2.00000000",row.OpenIncoming!.Value);
        var selected=BatchInput(original);
        var saved=await f.Owner.GenerateAsync(selected);
        var existing=await f.Owner.GenerateAsync(selected with {Command=RepCommand()});
        Assert.Equal(saved.Ref,existing.Ref);
        Assert.Equal("EXISTING",Assert.Single(existing.Items).Outcome);
        var own=incoming with {IntentKey="task-registered", OpenSpans=row.Sources[0].Spans};
        var linked=NewCut(o) with { Incoming=[incoming,own,own with {IntentKey="transfer-registered"}] };
        await f.Owner.PublishSimulationAsync(new(linked));
        var after=Assert.Single((await f.Owner.SuggestAsync(SuggestInput(linked))).Rows);
        Assert.Equal("7.00000000",after.OpenIncoming!.Value);
        Assert.Equal("10.00000000",after.EffectivePosition!.Value);
        Assert.Null(after.AllocationPlanRef);
        Assert.Equal(1,await IntentCount(h));
        var stale=NewCut(linked) with { Incoming=[incoming,own with {Coverage="UNKNOWN"}] };
        await f.Owner.PublishSimulationAsync(new(stale));
        Assert.Null(Assert.Single((await f.Owner.SuggestAsync(SuggestInput(stale))).Rows).Proposed);
    }

    private async Task<(ReplenishPlanningOwnerV1 Owner, StockCutRestrictionFixture Restrictions,
        RepRuleBasisV1 Basis, ReturnStockDimensionsV1 Dimensions)> NativeRepSetup(Harness h)
    {
        var scenario = await PhysicalReturnSetup(h, originalRoot: false, quantity: 20m);
        var work = await PreparePhysical(scenario, "0", "20");
        await scenario.Owner.CommitPhysicalReturnAsync(scenario.Approval.Application.ApplicationId, work.Work.WorkId,
            Guid.NewGuid(), PhysicalAction(work));
        var dims = scenario.Case.Dimensions;
        var source = await h.Db.Locations.AsNoTracking().SingleAsync(l => l.LocationCd == "RMA-Q");
        var target = new Location { WarehouseCd = "W01", LocationCd = "PICK-APPROVED", AreaCd = "A", IsPickable = true };
        h.Db.Locations.Add(target);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        // 库存原件夹具已建立仓库范围，此处只补补货动作及数据范围。
        await EngineeringAction(h,"wms-replenish","query");
        await EngineeringAction(h,"wms-replenish","generate");
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId=72, ResourceKey="wms-replenish", ScopeType=5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await RegisterScope(h);
        var root = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT root_id AS "Value" FROM cp6_stock_posting_v1.root_identities WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        var restrictions = new StockCutRestrictionFixture(root) { QualitySpans = [new(root,"0","3")] };
        var owner = NativeRepOwner(h,restrictions);
        var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(w => w.WarehouseCd == "W01");
        RepRefV1 Master(string id) => RepReference("MASTER", id);
        var map = new[] { source, target }.Select(l => new RepLocationMapV1(Master(l.Id.ToString()), l.Id)).ToArray();
        var scope = new RepScopeV1(Master(dims.SiteId.ToString()), Master(warehouse.Id.ToString()));
        var dimension = RepNativeDimensionV1.From(dims);
        var unit = dimension.Unit;
        var rule = new RepRuleV1(Master("approved"), [map[1].Ref], dimension.Product, dimension.Technical,
            dimension.Owner, unit, new("10",unit), new("10",unit), null, Master("reserve"),
            DateTimeOffset.UtcNow.AddHours(-1), null, "COMPLETE");
        var slot = Slot(rule,map[1].Ref);
        var proof = new RepTargetBasisV1(slot,RepReference("WMS-STOCK-01","initialized"),
            [new(Master("capacity"),Master("pieces"),unit,"UNLIMITED",null)],dims);
        var incoming = new RepIncomingObservationV1("task",proof.DemandSlot(),[new(RepReference("WMS-STOCK-01","external"),"0","2")],"COMPLETE");
        // 仅模拟已批准的专业原件和限制服务，库存来自上面真实过账的原生切点。
        var basis = new RepRuleBasisV1(h.Tenant, ScopeEnvironment, Master("approved-basis"), null, DateTimeOffset.UtcNow.AddHours(1),
            scope, null, map, [rule], [proof],
            [new(root,map[0].Ref,rule.SourceRuleRef,Master("condition"),null,DateTimeOffset.UtcNow.AddDays(-1),
                [new(Master("capacity"),Master("pieces"),unit,"1","1")])],
            RepReference("WMS-TRANSFER-01","incoming"),[incoming,incoming with { IntentKey="transfer" }]);
        return (owner,restrictions,basis,dims);
    }

    private static ReplenishPlanningOwnerV1 NativeRepOwner(Harness h, StockCutRestrictionFixture restrictions)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope("wms-stock", "库存", [1,2,3,4,5], 1);
        catalog.RegisterFields("wms-stock", [new("UnitPrice","单价")]);
        catalog.RegisterScope("wms-replenish", "补货", [1,2,3,4,5], 1);
        catalog.RegisterFields("wms-replenish", [new("OperatorCd","操作人"),new("Remarks","备注")]);
        catalog.Seal();
        var authority = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
        var stock = new StockOperationsService(h.Db, authority, null, restrictions);
        return new ReplenishPlanningOwnerV1(h.Db, authority, ScopeFence(h),Options.Create(new ReplenishSimulationOptionsV1()),stock);
    }

    private static RepRuleBasisV1 NextRepBasis(RepRuleBasisV1 original)
    {
        var location = original.Locations[1];
        var alias = location.Ref with { Id=location.NativeLocationId.ToString("N").ToUpperInvariant(), Version="2", Digest=Hash("地点新版") };
        var rule = original.Rules[0] with { Ref=original.Rules[0].Ref with {Version="2"}, TargetLocationRefs=[alias] };
        var proof = original.Targets[0] with {Slot=Slot(rule,alias)};
        return original with { Approval=original.Approval with {Version="2"}, Previous=original.Approval,
            Locations=[original.Locations[0], location with {Ref=alias}], Rules=[rule], Targets=[proof],
            Incoming=original.Incoming.Select(i=>i with {DemandSlotKey=proof.DemandSlot()}).ToArray() };
    }

    [CurrentPermissionPostgresFact]
    public async Task RepBasis_native_root_current_restrictions_disclosure_and_frozen_demand()
    {
        await using var h = await Seed();
        var (owner,restrictions,basis,_) = await NativeRepSetup(h);
        var rule = basis.Rules[0];
        var unit = rule.BaseUomRef;
        var observation = await owner.AdoptBasisAsync(basis);
        Assert.Equal("OBSERVED",observation.DataKind);
        Assert.Equal(observation.CutRef,(await owner.AdoptBasisAsync(basis)).CutRef);
        var successor=basis with { Approval=basis.Approval with {Version="2"}, Previous=basis.Approval };
        foreach(var wrong in new[] { basis.Approval with {Owner="another"},basis.Approval with {Digest=""},basis.Approval with {Version=""} })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.AdoptBasisAsync(successor with {Previous=wrong}));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.AdoptBasisAsync(successor with {Previous=null}));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.AdoptBasisAsync(successor with {TenantId=Guid.NewGuid()}));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.AdoptBasisAsync(successor with {Targets=[]}));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.AdoptBasisAsync(successor with {Rules=[rule with {MaxQuantity=new("11",unit)}]}));
        var input = SuggestInput(observation);
        var suggested = await owner.SuggestAsync(input);
        var row = Assert.Single(suggested.Rows);
        Assert.Equal("MOVE",restrictions.LastRequest!.Action);
        Assert.Equal("0.00000000",row.OnHand!.Value);
        Assert.Equal("2.00000000",row.OpenIncoming!.Value);
        Assert.Equal("8.00000000",row.Proposed!.Value);
        Assert.Equal("3.00000000",Assert.Single(Assert.Single(row.Sources).Spans).From);
        var selected = BatchInput(suggested);
        restrictions.Sequence++;
        Assert.Equal(412,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.GenerateAsync(selected))).Status);
        restrictions.Sequence--;
        restrictions.Complete = false;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.SuggestAsync(SuggestInput(observation)));
        restrictions.Complete = true;
        var alias = row.TargetLocationRef with { Id=row.TargetLocationRef.Id.ToUpperInvariant() };
        var competing = await owner.SuggestAsync(SuggestInput(observation) with {TargetLocationRefs=[alias]});
        await using var peerDb = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId=h.Tenant });
        var peer = NativeRepOwner(h with {Db=peerDb},restrictions);
        async Task<RepBatchV1?> Register(ReplenishPlanningOwnerV1 participant, RepBatchInputV1 request)
        {
            try { return await participant.GenerateAsync(request); }
            catch (OrderPriceCorrectionException ex) when (ex.Message=="REP_DEMAND_CHANGED") { return null; }
        }
        var other = BatchInput(competing);
        var attempts = await Task.WhenAll(Register(owner,selected),Register(peer,other));
        var saved = Assert.Single(attempts.OfType<RepBatchV1>());
        if (attempts[0] == null) { selected=other; row=Assert.Single(competing.Rows); }
        var order = Assert.Single(Assert.Single(saved.Items).Splits).OrderRef;
        var demand = await owner.SourceDemandAsync(Guid.Parse(order.Id.ToUpperInvariant()));
        Assert.Equal(order,demand.OrderRef);
        Assert.Equal(row.AllocationPlanRef,demand.PlanRef);
        Assert.Equal(row.Proposed,demand.Quantity);
        Assert.Equal("REGISTERED_COUNTED",demand.State);
        Assert.Equal("3.00000000",Assert.Single(demand.Spans).From);
        Assert.Equal(saved.Ref,(await owner.GenerateAsync(selected with { Command = RepCommand() })).Ref);
        Assert.Equal("10.00000000",Assert.Single((await owner.SuggestAsync(SuggestInput(observation))).Rows).OpenIncoming!.Value);
        Assert.Equal(20m,(await h.Db.Stocks.AsNoTracking().SingleAsync(x => x.LocationCd=="RMA-Q")).PhysicalQty);
        var outcome = await owner.PlanningOperationAsync(selected.Command.CommandKey);
        Assert.Equal("COMMITTED",outcome.State);
        restrictions.Disclose = false;
        async Task<(int,string)> Denied(Func<Task> call)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(call);
            return (error.Status,error.Message);
        }
        var hidden = await Denied(() => owner.SourceDemandAsync(Guid.NewGuid()));
        Assert.Equal(404,hidden.Item1);
        Assert.Equal(hidden,await Denied(() => owner.SourceDemandAsync(Guid.Parse(order.Id))));
        Assert.Equal(hidden,await Denied(() => owner.OperationAsync(selected.Command.CommandKey)));
        Assert.Equal(hidden,await Denied(() => owner.OperationAsync(Guid.NewGuid().ToString())));
        Assert.Equal(hidden,await Denied(() => owner.PlanningOperationAsync(Guid.NewGuid().ToString())));
        Assert.Equal(hidden,await Denied(() => owner.PlanningOperationAsync(selected.Command.CommandKey)));
        Assert.Equal(hidden,await Denied(() => owner.GenerateAsync(selected with { Command=selected.Command with { Reason="变更" } })));
        restrictions.Disclose = true;
        Assert.Equal(saved.Ref,(await owner.GenerateAsync(selected)).Ref);
        var next = await owner.AdoptBasisAsync(NextRepBasis(basis));
        var rechecked = await owner.SuggestAsync(SuggestInput(next));
        var full = Assert.Single(rechecked.Rows);
        Assert.Equal("10.00000000",full.OpenIncoming!.Value);
        Assert.Equal("10.00000000",full.EffectivePosition!.Value);
        Assert.Equal("0.00000000",full.Proposed!.Value);
        Assert.Null(full.AllocationPlanRef);
        Assert.Equal(demand.IntentRef,Assert.Single((await owner.CutAsync(Guid.Parse(rechecked.CutRef.Id))).ActiveIntentRefs));
        Assert.Equal(row.TargetLocationRef,(await owner.PlanAsync(Guid.Parse(demand.PlanRef.Id))).TargetLocationRef);
        Assert.Equal(1,await IntentCount(h));
        await h.Db.Locations.Where(l => l.Id == basis.Locations[1].NativeLocationId).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsPickable,false));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.SuggestAsync(SuggestInput(observation)));
        Assert.Equal(saved.Ref,(await owner.BatchAsync(Guid.Parse(saved.Ref.Id))).Ref);
    }

    [CurrentPermissionPostgresFact]
    public async Task RepBasis_historical_slot_recounts_original_stock_without_rewriting_the_intent()
    {
        await using var h = await Seed();
        var (owner,_,basis,_) = await NativeRepSetup(h);
        var first = await owner.AdoptBasisAsync(basis);
        var suggestion = await owner.SuggestAsync(SuggestInput(first));
        var row = Assert.Single(suggestion.Rows);
        var plan = await owner.PlanAsync(Guid.Parse(row.AllocationPlanRef!.Id));
        var split = Assert.Single(plan.Splits);
        var store = new ReplenishPlanningStoreV1(h.Db,ScopeEnvironment);
        var doc = await store.Read(Guid.Parse(plan.Ref.Id),"plan",default);
        // 仅在隔离库装入旧格式的已登记原件，保持旧槽算法独立于新实现。
        var legacy = Hash(new {target=row.TargetLocationRef,product=row.ProductRef,technical=row.TechnicalRef,
            owner=row.OwnerRef,unit=row.BaseUomRef});
        Assert.NotEqual(plan.DemandSlotKey,legacy);
        var input = new RepOrderInputV1(first.Scope,row.ProductRef,row.TechnicalRef,row.OwnerRef,row.BaseUomRef,
            row.TargetLocationRef,split.Source,split.Quantity,2,"BATCH",suggestion.Ref,"模拟历史登记",null);
        var orderId = Guid.NewGuid();
        var orderRef = ReplenishPlanningValuesV1.Ref("order",orderId,input);
        var zero = Q(0,row.BaseUomRef);
        var order = new RepOrderV1(orderRef,input,plan.Ref,"REGISTERED","KNOWN",split.Quantity,zero,split.Quantity,
            null,[],["READ"],suggestion.CutRef,"1");
        var id = Guid.NewGuid();
        var intent = new RepIntentV1(ReplenishPlanningValuesV1.Ref("active-intent",id,new {plan.Ref,demandSlotKey=legacy,plan.TotalQuantity}),
            legacy,plan.Ref,"REGISTERED_COUNTED",split.Quantity,split.Quantity,zero,zero,
            [new(split.SplitKey,orderRef,split.Quantity,"REGISTERED")],suggestion.CutRef,"COMPLETE");
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await store.SaveOrderVersion(orderId,orderId,order,doc.CreatorId,null,default);
            await store.Save(id,"intent",doc.CreatorId,null,doc.ScopeKey,intent,default);
            await tx.CommitAsync();
        }
        var blocked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.GenerateAsync(BatchInput(suggestion)));
        Assert.Equal("REP_DEMAND_CHANGED",blocked.Message);
        var next = await owner.AdoptBasisAsync(NextRepBasis(basis));
        var after = Assert.Single((await owner.SuggestAsync(SuggestInput(next))).Rows);
        Assert.Equal("10.00000000",after.OpenIncoming!.Value);
        Assert.Null(after.AllocationPlanRef);
        Assert.Equal(legacy,(await owner.IntentAsync(id)).DemandSlotKey);
        Assert.Equal(Bytes(intent),(await store.Read(id,"intent",default)).Body);
        Assert.Equal(1,await IntentCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task RepBasis_stock_dimensions_separate_lots_precision_and_incoming_before_summing()
    {
        await using var h = await Seed();
        var (owner,_,basis,dims) = await NativeRepSetup(h);
        var proof = basis.Targets[0];
        var rule = basis.Rules[0];
        var target = rule.TargetLocationRefs[0];
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.AdoptBasisAsync(basis with
            { Targets=[proof with { Dimensions=null }] }));
        foreach (var incomplete in new[] { dims with {Lot=new("TRACKED",null,"A",null)},
                     dims with {PrecisionPolicyRef=new("DECIMAL_8","")} })
            Assert.Equal("REP_DIMENSION_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>owner.AdoptBasisAsync(basis with {Targets=[proof with {Dimensions=incomplete}]}))).Message);
        var observed = await owner.AdoptBasisAsync(basis);
        var doc = await new ReplenishPlanningStoreV1(h.Db,ScopeEnvironment).Read(Guid.Parse(observed.CutRef.Id),"rule-basis",default);
        var evidence = ReplenishPlanningStoreV1.Decode<RepBasisEvidenceV1>(doc.Body);
        var capture = (await new StockSourceCutStoreV1(h.Db,doc.CreatorId).Read(evidence.StockCut,default))!;
        var original = capture.Facts.Single(f=>f.Root?.RootId==basis.Sources[0].Root).Root!;
        var book = capture.Facts.Single(f=>f.Pool!=null).Pool!;
        var other = Guid.NewGuid();
        var next = NextRepBasis(basis);
        // 真实 PG 库位和首个库存切点。用同合同的两池短例隔离数量维度，不写第二份库存流水。
        StockSourceFactV1[] Pool(Guid root, string count, string location, ReturnStockDimensionsV1 d)
        {
            var id = Guid.NewGuid();
            return [new(id,"POOL",Pool:book with { Location=location, Lot=d.Lot.LotCode??"", BookPhysical=count,
                        Availability=new(id,"COMPLETE",count,"0",count,"0","0",count,null) }),
                new(id,"ROOT",Root:original with {RootId=root,Dimensions=d}),
                new(id,"SLICE",Slice:new(new(root,"0",count),[]))];
        }
        var two = basis with { Sources=[basis.Sources[0],basis.Sources[0] with { Root=other }], Incoming=[] };
        async Task<RepRowV1> Project(bool atTarget, ReturnStockDimensionsV1 second)
        {
            var location = atTarget ? "PICK-APPROVED" : "RMA-Q";
            StockSourceFactV1[] facts = [..Pool(original.RootId,"3",location,dims),..Pool(other,"4",location,second)];
            var sample = two;
            if (atTarget)
            {
                var reserve = Guid.NewGuid();
                facts = [..facts,..Pool(reserve,"20","RMA-Q",dims)];
                sample = two with {Sources=[basis.Sources[0] with {Root=reserve}]};
            }
            var projection = await owner.ProjectBasis(sample,capture with {Facts=facts},observed.CutRef,default);
            return ReplenishPlanningCalculatorV1.Calculate(projection,rule,target,[],[],DateTimeOffset.UtcNow,sample).Row;
        }
        var sameTarget = await Project(true,dims);
        Assert.Equal("7.00000000",sameTarget.OnHand!.Value);
        Assert.Equal("3.00000000",sameTarget.Proposed!.Value);
        var sameSource = await Project(false,dims);
        Assert.Equal("7.00000000",sameSource.Proposed!.Value);
        Assert.Equal(2,Assert.Single(sameSource.Sources).Spans.Length);
        var firstIncoming = next.Incoming[0] with {OpenSpans=[new(RepReference("WMS-STOCK-01","external-A"),"0","3")]};
        var secondIncoming = next.Incoming[1] with {OpenSpans=[new(RepReference("WMS-STOCK-01","external-B"),"0","4")]};
        foreach (var different in new[] { dims with { Lot=new("TRACKED","other","other",null) },
                     dims with { PrecisionPolicyRef=dims.PrecisionPolicyRef with {Version="2"} } })
        {
            foreach (var atTarget in new[] { true,false })
                Assert.Equal("REP_DIMENSION_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                    ()=>Project(atTarget,different))).Message);
            var wrong = proof with {Dimensions=different};
            Assert.NotEqual(proof.DemandSlot(),wrong.DemandSlot());
            var mismatched = secondIncoming with { DemandSlotKey=wrong.DemandSlot() };
            Assert.Equal("REP_BASIS_INCOMPLETE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>owner.AdoptBasisAsync(next with {Incoming=[firstIncoming,mismatched]}))).Message);
            Assert.Equal("REP_DIMENSION_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>owner.AdoptBasisAsync(next with {Targets=[wrong],Incoming=[]}))).Message);
        }
        Assert.Equal(0,await IntentCount(h));
        Assert.Equal(observed.CutRef,(await owner.AdoptBasisAsync(basis)).CutRef);
        var valid = await owner.AdoptBasisAsync(next with {Incoming=[firstIncoming,secondIncoming]});
        var result = Assert.Single((await owner.SuggestAsync(SuggestInput(valid))).Rows);
        Assert.Equal("7.00000000",result.OpenIncoming!.Value);
        Assert.Equal("3.00000000",result.Proposed!.Value);
    }

    [CurrentPermissionPostgresFact]
    public async Task RepBasis_three_rows_one_stale_and_ambiguous_aliases_have_no_effect()
    {
        await using var h=await Seed();
        var f=await RepSetup(h,"3");
        var o=NewCut(f.Observation);
        var rules=Enumerable.Range(1,3).Select(i => o.Rules[0] with
            { Ref=RepReference("MASTER","rule-"+i), ProductRef=RepReference("PLM","p-"+i) }).ToArray();
        o=o with { Rules=rules, Targets=rules.Select(r=>o.Targets[0] with { ProductRef=r.ProductRef }).ToArray(),
            Roots=rules.SelectMany(r=>o.Roots.Select(x=>x with { ProductRef=r.ProductRef,
                Span=x.Span with { RootRef=RepReference("STOCK",r.Ref.Id+x.Span.RootRef.Id) } })).ToArray() };
        await f.Owner.PublishSimulationAsync(new(o));
        var suggested=await f.Owner.SuggestAsync(SuggestInput(o));
        Assert.Equal(3,suggested.Rows.Length);
        var stale=NewCut(o) with { Roots=[..o.Roots[..^1],o.Roots[^1] with { StockObservationRef=RepReference("STOCK","later") }] };
        await f.Owner.PublishSimulationAsync(new(stale));
        Assert.Equal(412,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Owner.GenerateAsync(BatchInput(suggested)))).Status);
        Assert.False(await new ReplenishPlanningStoreV1(h.Db,ScopeEnvironment).Documents().AnyAsync(d=>d.Kind=="order"||d.Kind=="intent"||d.Kind=="batch"));
        var root=RepReference("STOCK",Guid.NewGuid().ToString());
        var task=new RepIncomingObservationV1("task",Slot(rules[0],o.Locations[2].Ref),[new(root,"0","2")],"COMPLETE");
        var alias=task with { IntentKey="transfer",OpenSpans=[new(root with { Version="2" },"0","2")] };
        var ambiguous=NewCut(o) with { Incoming=[task,alias] };
        await f.Owner.PublishSimulationAsync(new(ambiguous));
        var row=Assert.Single((await f.Owner.SuggestAsync(SuggestInput(ambiguous))).Rows,x=>x.RuleRef==rules[0].Ref);
        Assert.Equal("UNKNOWN",row.Coverage);
        Assert.Null(row.Proposed);
        Assert.Null(row.AllocationPlanRef);
        var other=NewCut(o) with { Roots=o.Roots.Select(x=>x with { OwnerRef=RepReference("MASTER","foreign") }).ToArray() };
        await f.Owner.PublishSimulationAsync(new(other));
        Assert.All((await f.Owner.SuggestAsync(SuggestInput(other))).Rows,x=>Assert.Null(x.AllocationPlanRef));
    }

    [CurrentPermissionPostgresFact]
    public async Task RepBasis_confirmed_abort_retries_full_original_and_audit_once()
    {
        var hook=new StartWriteHook();
        await using var h=await Seed(hook);
        var f=await RepSetup(h,"3");
        var command=SuggestInput(f.Observation);
        var attempts=0;
        hook.Before=async query=>
        {
            if(!query.CommandText.Contains("INSERT INTO cp6_replenish_v1.commands",StringComparison.Ordinal)||++attempts!=1)return;
            await using var fault=query.Connection!.CreateCommand();
            fault.Transaction=query.Transaction;
            fault.CommandText="DO $$ BEGIN RAISE EXCEPTION '模拟回滚' USING ERRCODE='40001'; END $$";
            await fault.ExecuteNonQueryAsync();
        };
        var suggestion=await f.Owner.SuggestAsync(command);
        hook.Before=null;
        Assert.Equal(2,attempts);
        var proof=Assert.IsType<RepDecisionV1>(suggestion.Decision);
        Assert.Equal(command.Command.CommandKey,proof.CommandKey);
        Assert.Equal("suggest",proof.Action);
        Assert.Equal(suggestion.Ref,proof.ResultRef);
        Assert.Equal(suggestion.Ref,(await f.Owner.SuggestAsync(command)).Ref);
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant} AND owner={ReplenishPlanningValuesV1.Owner}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task RepBasis_history_page_after_500_keeps_zero_and_current_grants()
    {
        await using var h=await Seed();
        await SeedReplenish(h);
        var service=Replenishments(h,await GrantReplenish(h));
        for(var i=0;i<500;i++)h.Db.ReplenishOrders.Add(new() { ReplenishNo=$"RP-{i:D4}",WarehouseCd="W1",
            FromLocationCd="FROM",ToLocationCd="TO",ProductCd="P1",Qty=1m,Status=ReplenishStatus.Pending,Creator="price-owner" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var page=await service.SearchPageAsync(new(){Page=2,PageSize=500,Status=0});
        Assert.Equal(501,page.Total);
        Assert.Single(page.Items);
        await h.Db.WmsRoleScopes.Where(x=>x.WarehouseCd=="W1").ExecuteUpdateAsync(x=>x.SetProperty(g=>g.AreaCd,"TARGET"));
        Assert.Empty((await service.SearchPageAsync(new(){Page=1,PageSize=500,Status=0})).Items);
    }

    [CurrentPermissionPostgresFact]
    public async Task RepBasis_http_missing_subkey_and_revoked_source_are_byte_identical()
    {
        await using var h=await Seed();
        var f=await RepSetup(h,"3");
        var command=SuggestInput(f.Observation);
        var suggested=await f.Owner.SuggestAsync(command);
        var batch=await f.Owner.GenerateAsync(BatchInput(suggested));
        var settings=await DocumentHostSettings(new());
        settings["ReplenishSimulation__Enabled"]="true";
        await using var host=await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,settings);
        var session=await Login(host,h);
        async Task<byte[]> Read(string route,System.Net.HttpStatusCode status=System.Net.HttpStatusCode.NotFound)
        {
            using var response=await host.Send(OperationsRequest(session,System.Net.Http.HttpMethod.Get,
                "/api/wms/replenish/v1/"+route));
            Assert.Equal(status,response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var route="planning-operations/"+command.Command.CommandKey;
        var demand="orders/"+batch.Items[0].Splits[0].OrderRef.Id+"/source-demand";
        var original=await Read(route,System.Net.HttpStatusCode.OK);
        using var result=JsonDocument.Parse(original);
        Assert.Equal("COMMITTED",result.RootElement.GetProperty("state").GetString());
        var absent=await Read("planning-operations/"+Guid.NewGuid());
        Assert.NotEmpty(absent);
        Assert.Equal(absent,await Read("orders/"+Guid.NewGuid()+"/source-demand"));
        await h.Db.WmsRoleScopes.Where(s=>s.WarehouseCd=="W1").ExecuteUpdateAsync(s=>s.SetProperty(x=>x.AreaCd,"TARGET"));
        Assert.Equal(absent,await Read(route));
        Assert.Equal(absent,await Read(demand));
        await h.Db.WmsRoleScopes.Where(s=>s.WarehouseCd=="W1").ExecuteUpdateAsync(s=>s.SetProperty(x=>x.AreaCd,"NO-READ"));
        Assert.Equal(absent,await Read(route));
        Assert.Equal(absent,await Read("planning-operations/"+Guid.NewGuid()));
        await RevokePhysicalGrant(h,"wms-replenish","query");
        Assert.Equal(absent,await Read(route));
    }

    [CurrentPermissionPostgresFact]
    public async Task RepBasis_legacy_profile_catalogue_matches_before_any_replenishment()
    {
        await using var h=await Seed();
        // 仅核对旧补货路径的原锁登记。此时未发布补货规则，未调用任何补货命令。
        var (business,_)=OperationsOwnerV1.GraphTableNames(h.Db,OperationsOwnerV1.Replenish,true);
        var names=business.Append(StockProfileExecutorV1.Auth).Concat(StockProfileRegistryV1.Relations
            .Where(r=>!r.EnvironmentRows && r.Mode==StockResourceMode.Exclusive).Select(r=>r.Name))
            .Where(n=>StockProfileRegistryV1.FenceTriggers(n)!=null).ToArray();
        var rows=await h.Db.Database.SqlQuery<StockTableBinding>($"""
            SELECT n AS "Name",to_regclass(n)::oid::bigint AS "Oid",true AS "Expected",
                coalesce(string_agg(t.tgname::text||':'||t.tgenabled::text||':'||pg_get_triggerdef(t.oid)||':'||
                  encode(sha256(convert_to(regexp_replace(btrim(p.prosrc,E' \r\n\t'),'[[:space:]]+',' ','g'),'UTF8')),'hex'),
                  ',' ORDER BY t.tgname::text COLLATE "C"),'') AS "Triggers"
            FROM unnest({names}) n LEFT JOIN pg_trigger t ON t.tgrelid=to_regclass(n) AND NOT t.tgisinternal
            LEFT JOIN pg_proc p ON p.oid=t.tgfoid GROUP BY n
            """).ToArrayAsync();
        var diffs=rows.Where(r=>r.Triggers!=StockProfileRegistryV1.FenceTriggers(r.Name)).Select(r=>
        {
            static string[] Names(string s)=>System.Text.RegularExpressions.Regex.Matches(s,@"(?:^|,)(\w+):\w:CREATE")
                .Select(m=>m.Groups[1].Value).ToArray();
            var expected=StockProfileRegistryV1.FenceTriggers(r.Name)!;
            return $"{r.Name} 登记 {string.Join("/",Names(expected))} 实际 {string.Join("/",Names(r.Triggers))}";
        });
        Assert.True(rows.Length==names.Length && !diffs.Any(),string.Join("；",diffs));
    }
}
