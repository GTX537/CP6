using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.Replenish;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using System.Data;
using System.Data.Common;
using K=CP6.Core.Services.Wms.StockKernel.StockDirectMoveValuesV1;
namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static StockRefV1 StockRef(RepRefV1 r)=>new(r.Owner,r.Id,r.Version,r.DigestDomain,r.CodecVersion,r.Digest);
    private static StockRefV1 StockRef(string owner,string id)=>StockRef(RepReference(owner,id));
    private static StockOpeningV1 StockOpening(RepObservationV1 o,string limit="100",bool claim=true)
    {
        var metric=StockRef(o.Targets[0].CapacityDomains[0].MetricRef);var unit=StockRef(o.Rules[0].BaseUomRef);
        var domains=o.Locations.Select((l,i)=>i==2?StockRef(o.Targets[0].CapacityDomains[0].DomainRef):StockRef("MASTER","capacity-"+i)).ToArray();
        var locations=o.Locations.Select((l,i)=>new StockLocationV1(StockRef(l.Ref),l.NativeLocationId,"W1",i==0?"SRC-A":i==1?"SRC-B":"PIK-BLOCK-CHECK",["SIM-P"],[domains[i]])).ToArray();
        var roots=o.Roots.Select(r=>new StockOpeningRootV1(StockRef(r.Span.RootRef),StockRef("SIMULATED-SOURCE","opening-"+r.Span.RootRef.Id),
            new(StockRef(r.ProductRef),StockRef(r.TechnicalRef),StockRef(r.OwnerRef),StockRef(r.BaseUomRef),StockRef("MASTER","sale-use"),StockRef(o.Scope.SiteRef)),
            r.Span.To,false,[new("0",r.Span.To,StockRef(r.LocationRef))],[new(metric,unit,"1","1")],StockRef(r.MasterConditionRef),true)).ToArray();
        return new(StockRef("STOCK","opening-"+Guid.NewGuid()),"SIMULATED",locations,roots,
            claim?[new(StockRef("STOCK","sale-claim"),StockRef("STOCK","binding"),new(roots[0].Ref,"0","2"),"ALLOCATED",StockRef("RSV","move-use"),true)]:[],
            domains.Select((d,i)=>new StockCapacityV1(d,metric,unit,i==2?"LIMITED":"UNLIMITED",i==2?limit:null,"0")).ToArray(),
            [new(StockRef(o.Rules[0].ProductRef),"SIM-P")]);
    }
    private static StockMoveInputV1 StockMove(StockOpeningV1 o,string from="0",string to="2")
        =>new(Guid.NewGuid().ToString("D"),Guid.NewGuid(),StockRef("WMS_TRANSFER","demand"),StockRef("WMS_TRANSFER","stage"),o.Locations[0].Ref,o.Locations[2].Ref,[new(o.Roots[0].Ref,from,to)]);
    private static Task<T> StockTransaction<T>(RepFixture f,Harness h,Func<StockDirectMoveV1,CancellationToken,Task<T>> body)
        =>f.Authority.ExecuteAsync(OperationsOwnerV1.Replenish,"prepare",true,(a,t)=>body(new(h.Db,ScopeFence(h).EnvironmentId,f.Authority),t),default);
    private static async Task OpenStock(RepFixture f,Harness h,StockOpeningV1 opening)
        =>await StockTransaction(f,h,async(k,t)=>{await k.OpenSimulation(opening,t);return true;});

    [CurrentPermissionPostgresFact]
    public async Task StockMove_actual_root_partition_two_legs_claim_preservation_capacity_and_original_replay()
    {
        await using var h=await Seed();var f=await RepSetup(h);await DraftActions(h);var opening=StockOpening(f.Observation);await OpenStock(f,h,opening);var input=StockMove(opening);
        var receipt=await StockTransaction(f,h,(k,t)=>k.Move(input,t));Assert.Equal("POSTED",receipt.State);Assert.Equal(2,receipt.Movements.Length);
        Assert.Equal(new[]{"OUT","IN"},receipt.Movements.Select(x=>x.Direction));Assert.All(receipt.Movements,x=>Assert.Equal("2.00000000",x.Quantity));
        var current=await StockTransaction(f,h,(k,t)=>k.Root(opening.Roots[0].Ref,t));Assert.Equal(2,current.Revision);
        Assert.Equal(new[]{"2.00000000","1.00000000"},current.Slices.Select(x=>K.Text(K.Number(x.To)-K.Number(x.From))));
        Assert.Equal(opening.Locations[2].Ref,current.Slices[0].LocationRef);Assert.Equal(opening.Locations[0].Ref,current.Slices[1].LocationRef);
        Assert.Equal(opening.Claims[0],Assert.Single(receipt.Claims));Assert.Equal(opening.Claims[0],Assert.Single(await StockTransaction(f,h,(k,t)=>k.Claims(input.Spans[0],t))));
        Assert.Equal(K.Hash(receipt),K.Hash(await StockTransaction(f,h,(k,t)=>k.Move(input,t))));
        Assert.Equal("2.00000000",await h.Db.Database.SqlQuery<string>($"SELECT occupied::text AS \"Value\" FROM cp6_stock_move_v1.capacities WHERE tenant_id={h.Tenant} AND id={K.Key(opening.Capacities[2].DomainRef)}").SingleAsync());
        Assert.Equal("STOCK_SOURCE_POSITION_CHANGED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>StockTransaction(f,h,(k,t)=>k.Move(input with{CanonicalKey=Guid.NewGuid().ToString(),OperationId=Guid.NewGuid()},t)))).Message);
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_stock_move_v1.decisions WHERE tenant_id={h.Tenant}").SingleAsync());
    }
    [CurrentPermissionPostgresFact]
    public async Task StockMove_source_target_write_failure_rolls_back_root_capacity_receipt_and_parent()
    {
        var hook=new StartWriteHook();await using var h=await Seed(hook);var f=await RepSetup(h);await DraftActions(h);var opening=StockOpening(f.Observation);await OpenStock(f,h,opening);var input=StockMove(opening);var hit=false;
        hook.Before=c=>{if(c.CommandText.Contains("INSERT INTO cp6_stock_move_v1.decisions",StringComparison.Ordinal)){hit=true;throw new InvalidOperationException("simulated-final-receipt-write-fault");}return Task.CompletedTask;};
        await Assert.ThrowsAsync<InvalidOperationException>(()=>StockTransaction(f,h,(k,t)=>k.Move(input,t)));hook.Before=null;Assert.True(hit);
        var root=await StockTransaction(f,h,(k,t)=>k.Root(opening.Roots[0].Ref,t));Assert.Equal(1,root.Revision);Assert.Equal(opening.Locations[0].Ref,Assert.Single(root.Slices).LocationRef);
        Assert.Null(await StockTransaction(f,h,(k,t)=>k.Original(input,t)));Assert.Equal("POSTED",(await StockTransaction(f,h,(k,t)=>k.Move(input,t))).State);
    }
    [CurrentPermissionPostgresFact]
    public async Task StockMove_stop_wins_or_returns_posted_and_never_releases_claim()
    {
        await using var h=await Seed();var f=await RepSetup(h);await DraftActions(h);var opening=StockOpening(f.Observation);await OpenStock(f,h,opening);var input=StockMove(opening);
        var sealedResult=await StockTransaction(f,h,(k,t)=>k.Seal(input,t));Assert.Equal("SEALED_NO_EFFECT",sealedResult.State);Assert.Empty(sealedResult.Movements);
        Assert.Equal(K.Hash(sealedResult),K.Hash(await StockTransaction(f,h,(k,t)=>k.Move(input,t))));
        Assert.Equal(opening.Claims[0],Assert.Single(await StockTransaction(f,h,(k,t)=>k.Claims(input.Spans[0],t))));
        var second=StockMove(opening);var posted=await StockTransaction(f,h,(k,t)=>k.Move(second,t));Assert.Equal(K.Hash(posted),K.Hash(await StockTransaction(f,h,(k,t)=>k.Seal(second,t))));
    }
    [CurrentPermissionPostgresFact]
    public async Task StockMove_current_capacity_claim_and_two_end_location_conditions_fail_before_effect()
    {
        await using var h=await Seed();var f=await RepSetup(h);await DraftActions(h);var opening=StockOpening(f.Observation,"1");await OpenStock(f,h,opening);var input=StockMove(opening);
        Assert.Equal("STOCK_CAPACITY_INSUFFICIENT",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>StockTransaction(f,h,(k,t)=>k.Move(input,t)))).Message);
        var blocked=opening.Claims[0] with{MoveAllowed=false};await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_stock_move_v1.claim_bindings SET body={K.Bytes(blocked)} WHERE tenant_id={h.Tenant}");
        Assert.Equal("STOCK_CLAIM_USE_FORBIDDEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>StockTransaction(f,h,(k,t)=>k.Move(input with{Spans=[input.Spans[0] with{To="1"}]},t)))).Message);
        await h.Db.Locations.Where(x=>x.Id==opening.Locations[2].NativeLocationId).ExecuteUpdateAsync(x=>x.SetProperty(l=>l.IsBlocked,true));
        Assert.Equal("STOCK_LOCATION_USE_FORBIDDEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>StockTransaction(f,h,(k,t)=>k.Move(input,t)))).Message);
        Assert.Null(await StockTransaction(f,h,(k,t)=>k.Original(input,t)));
    }
    [CurrentPermissionPostgresFact]
    public async Task StockMove_legacy_raw_writer_is_fenced_and_tenant_environment_do_not_alias()
    {
        await using var h=await Seed();var f=await RepSetup(h);await DraftActions(h);var opening=StockOpening(f.Observation);await OpenStock(f,h,opening);
        var failure=await Assert.ThrowsAsync<Npgsql.PostgresException>(()=>h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public."T_Stock"("Id","TenantId","WarehouseCd","LocationCd","ProductCd","LotNo","PhysicalQty","AllocatedQty","AvailableQty","OwnerType","QcStatus","IsDeleted")
            VALUES({Guid.NewGuid()},{h.Tenant},'W1','SRC-A','SIM-P','',1,0,1,'SELF','PASSED',false)
            """));Assert.Contains("STOCK_ROOT_WRITER_REQUIRED",failure.Message);
        await using var other=await Seed();var of=await RepSetup(other);await DraftActions(other);
        Assert.Equal("STOCK_ROOT_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>StockTransaction(of,other,(k,t)=>k.Root(opening.Roots[0].Ref,t)))).Message);
        await using var transaction=await h.Db.Database.BeginTransactionAsync();
        Assert.Equal("STOCK_ROOT_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>new StockDirectMoveV1(h.Db,Guid.NewGuid(),f.Authority).Root(opening.Roots[0].Ref,default))).Message);
    }
    [CurrentPermissionPostgresFact]
    public async Task StockMove_maximum_root_coordinates_preserve_one_eighth_decimal_unit()
    {
        await using var h=await Seed();var f=await RepSetup(h);await DraftActions(h);var opening=StockOpening(f.Observation,claim:false);
        var root=opening.Roots[0] with{Quantity="9999999999999.99999999",Slices=[new("0","9999999999999.99999999",opening.Locations[0].Ref)]};
        opening=opening with{Roots=[root,opening.Roots[1]]};await OpenStock(f,h,opening);
        var input=StockMove(opening,"9999999999999.99999998","9999999999999.99999999");var receipt=await StockTransaction(f,h,(k,t)=>k.Move(input,t));
        Assert.All(receipt.Movements,x=>Assert.Equal("0.00000001",x.Quantity));
        var current=await StockTransaction(f,h,(k,t)=>k.Root(root.Ref,t));Assert.Equal(root.Quantity,K.Text(current.Slices.Aggregate(System.Numerics.BigInteger.Zero,(n,s)=>n+K.Number(s.To)-K.Number(s.From))));
    }
    [CurrentPermissionPostgresFact]
    public async Task StockMove_concurrent_stop_and_execution_share_one_permanent_decision()
    {
        await using var h=await Seed();var f=await RepSetup(h);await DraftActions(h);var opening=StockOpening(f.Observation);await OpenStock(f,h,opening);var input=StockMove(opening);
        await using var peerDb=server.Context(new CP6.Core.Services.Common.TenantContext{CurrentTenantId=h.Tenant});var peer=h with{Db=peerDb};var pf=f with{Authority=RepAuthority(peer)};
        var results=await Task.WhenAll(StockTransaction(f,h,(k,t)=>k.Move(input,t)),StockTransaction(pf,peer,(k,t)=>k.Seal(input,t)));
        Assert.Equal(K.Hash(results[0]),K.Hash(results[1]));
        var root=await StockTransaction(f,h,(k,t)=>k.Root(opening.Roots[0].Ref,t));Assert.Equal(results[0].State=="POSTED"?2:1,root.Revision);
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_stock_move_v1.decisions WHERE tenant_id={h.Tenant}").SingleAsync());
    }
    [CurrentPermissionPostgresFact]
    public async Task StockMove_different_roots_compete_for_same_final_capacity_domain()
    {
        await using var h=await Seed();var f=await RepSetup(h);await DraftActions(h);var opening=StockOpening(f.Observation,"2");await OpenStock(f,h,opening);var first=StockMove(opening);
        var second=StockMove(opening) with{SourceLocationRef=opening.Locations[1].Ref,Spans=[new(opening.Roots[1].Ref,"0","2")]};
        await using var peerDb=server.Context(new CP6.Core.Services.Common.TenantContext{CurrentTenantId=h.Tenant});var peer=h with{Db=peerDb};var pf=f with{Authority=RepAuthority(peer)};
        async Task<bool> Move(RepFixture fixture,Harness actor,StockMoveInputV1 command)
        {try{await StockTransaction(fixture,actor,(k,t)=>k.Move(command,t));return true;}catch(OrderPriceCorrectionException e)when(e.Message=="STOCK_CAPACITY_INSUFFICIENT"){return false;}}
        Assert.Single(await Task.WhenAll(Move(f,h,first),Move(pf,peer,second)),x=>x);
        Assert.Equal("2.00000000",await h.Db.Database.SqlQuery<string>($"SELECT occupied::text AS \"Value\" FROM cp6_stock_move_v1.capacities WHERE tenant_id={h.Tenant} AND id={K.Key(opening.Capacities[2].DomainRef)}").SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task StockMove_two_products_in_different_pools_compete_for_one_location_metric()
    {
        await using var h = await Seed();
        var fixture = await RepSetup(h);
        await DraftActions(h);
        var opening = StockOpening(fixture.Observation, limit: "10", claim: false);
        var otherProduct = new StockProductMapV1(StockRef("SIMULATED-PRODUCT", "second-product"), "SIM-Q");
        var otherRoot = opening.Roots[1];
        opening = opening with
        {
            Products = [.. opening.Products, otherProduct],
            Locations = opening.Locations.Select(l => l with { ProductCodes = ["SIM-P", "SIM-Q"] }).ToArray(),
            Roots =
            [
                opening.Roots[0] with { Quantity = "10", Slices = [new("0", "10", opening.Locations[0].Ref)] },
                otherRoot with { Dimension = otherRoot.Dimension with { ProductRef = otherProduct.Ref },
                    Quantity = "10", Slices = [new("0", "10", opening.Locations[1].Ref)] }
            ]
        };
        await OpenStock(fixture, h, opening);
        var first = StockMove(opening, to: "10");
        var second = StockMove(opening) with
        {
            SourceLocationRef = opening.Locations[1].Ref,
            Spans = [new(otherRoot.Ref, "0", "10")]
        };
        await using var peerDb = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
        var peer = h with { Db = peerDb };
        var peerFixture = fixture with { Authority = RepAuthority(peer) };
        async Task<bool> TryMove(RepFixture f, Harness actor, StockMoveInputV1 command)
        {
            try
            {
                await StockTransaction(f, actor, (k, ct) => k.Move(command, ct));
                return true;
            }
            catch (OrderPriceCorrectionException error) when (error.Message == "STOCK_CAPACITY_INSUFFICIENT")
            {
                return false;
            }
        }
        var results = await Task.WhenAll(TryMove(fixture, h, first), TryMove(peerFixture, peer, second));
        Assert.Single(results, posted => posted);
        var winner = results[0] ? first : second;
        var loser = results[0] ? second : first;
        Assert.Equal("POSTED", (await StockTransaction(fixture, h, (k, ct) => k.Original(winner, ct)))?.State);
        Assert.Null(await StockTransaction(fixture, h, (k, ct) => k.Original(loser, ct)));
        var shared = await StockTransaction(fixture, h, (k, ct) => k.CapacitySnapshot(opening.Capacities[2].DomainRef, ct));
        Assert.Equal("10.00000000", shared.Occupied);
        var unchanged = await StockTransaction(fixture, h, (k, ct) => k.Root(loser.Spans[0].RootRef, ct));
        Assert.Equal(loser.SourceLocationRef, Assert.Single(unchanged.Slices).LocationRef);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockMove_one_location_cannot_register_independent_heads_for_the_same_metric_uuid()
    {
        await using var h = await Seed();
        var fixture = await RepSetup(h);
        await DraftActions(h);
        var opening = StockOpening(fixture.Observation);
        var uuid = Guid.NewGuid();
        var metric = StockRef("SIMULATED-METRIC", uuid.ToString("D"));
        var first = opening.Capacities[2] with { MetricRef = metric };
        var second = first with
        {
            DomainRef = StockRef("SIMULATED-CAPACITY", "second-head"),
            MetricRef = metric with { Id = uuid.ToString("N").ToUpperInvariant(), Version = "2" }
        };
        var target = opening.Locations[2] with { CapacityDomainRefs = [first.DomainRef, second.DomainRef] };
        opening = opening with
        {
            Capacities = [opening.Capacities[0], opening.Capacities[1], first, second],
            Locations = [opening.Locations[0], opening.Locations[1], target]
        };
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => OpenStock(fixture, h, opening));
        Assert.Equal("STOCK_CAPACITY_DOMAIN_AMBIGUOUS", failure.Message);
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_stock_move_v1.openings WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
        var equivalent = metric with { Id = uuid.ToString("N").ToUpperInvariant() };
        opening = opening with
        {
            Capacities = [opening.Capacities[0], opening.Capacities[1], first],
            Locations = [opening.Locations[0], opening.Locations[1], target with { CapacityDomainRefs = [first.DomainRef] }],
            Roots = opening.Roots.Select(root => root with
                { Rates = [.. root.Rates, root.Rates[0] with { MetricRef = equivalent }] }).ToArray()
        };
        await OpenStock(fixture, h, opening);
        Assert.Equal("POSTED", (await StockTransaction(fixture, h, (k, t) => k.Move(StockMove(opening), t))).State);
    }

    private sealed class CapacityLockProbe : DbCommandInterceptor
    {
        internal List<DbTransaction?> Locks { get; } = [];
        internal List<string> Failures { get; } = [];
        internal List<Guid> MembershipTransactions { get; } = [];
        internal Func<Task>? BeforeMembership { get; set; }
        internal Action? BeforeRootLock { get; set; }
        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData data,
            CancellationToken ct = default)
        {
            if (data.Exception.GetBaseException() is Npgsql.PostgresException failure) Failures.Add(failure.SqlState);
            return Task.CompletedTask;
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("FROM cp6_stock_move_v1.capacities", StringComparison.Ordinal) &&
                command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal))
                Locks.Add(command.Transaction);
            if(command.CommandText.Contains("FROM cp6_stock_move_v1.root_heads",StringComparison.Ordinal) &&
                command.CommandText.Contains("FOR UPDATE",StringComparison.Ordinal))BeforeRootLock?.Invoke();
            return ValueTask.FromResult(result);
        }
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<int> result,CancellationToken ct=default)
        {
            if (BeforeMembership != null && command.CommandText.StartsWith("LOCK TABLE cp6_platform_admin_guard_v1.root ",StringComparison.Ordinal))
            {
                MembershipTransactions.Add(data.Context!.Database.CurrentTransaction!.TransactionId);
                await BeforeMembership();
            }
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task StockMove_changed_location_membership_rolls_back_and_recollects_same_rep_command()
    {
        var probe = new CapacityLockProbe();
        await using var h = await Seed(probe);
        var fixture = await RepExecutionSetup(h);
        var order = await IssueExecution(fixture);
        var command = Exec(order);
        var target = fixture.Opening.Locations[2];
        var env = ScopeFence(h).EnvironmentId;
        await using var peer = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
        Task<int> SetMembership(StockLocationV1 value) => peer.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_stock_move_v1.locations SET body={K.Bytes(value)} WHERE tenant_id={h.Tenant}
                AND environment_id={env} AND id={K.Key(target.Ref)}
            """);
        Assert.Equal(1, await SetMembership(target with { ProductCodes = [.. target.ProductCodes, "SIM-RETIRED"] }));
        probe.BeforeMembership = async () =>
        {
            if (probe.MembershipTransactions.Count == 1) Assert.Equal(1, await SetMembership(target));
        };
        var result = await fixture.Owner.ExecutionAsync(Guid.Parse(order.Ref.Id), "complete", command);
        Assert.Equal("MOVED", result.Lifecycle);
        Assert.Equal(2, probe.MembershipTransactions.Count);
        Assert.Equal(2, probe.MembershipTransactions.Distinct().Count());
        Assert.Equal("COMMITTED", (await fixture.Owner.OperationAsync(command.Command.CommandKey)).State);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_stock_move_v1.decisions WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task StockMove_native_deadlock_restarts_real_rep_completion_with_original_key_and_one_receipt()
    {
        var probe = new CapacityLockProbe();
        await using var h = await Seed(probe);
        var fixture = await RepExecutionSetup(h);
        var order = await IssueExecution(fixture);
        var command = Exec(order);
        var id = Guid.Parse(order.Ref.Id);
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var updateReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.BeforeRootLock=()=>updateReached.TrySetResult();
        if (WeeklyObservation.Enabled) probe.BeforeMembership = () => Task.CompletedTask;
        await using var peer = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
        async Task HoldRootThenWait()
        {
            await updateReached.Task.WaitAsync(time.Token);
            await peer.Database.ExecuteSqlRawAsync("LOCK TABLE cp6_stock_move_v1.decisions IN SHARE MODE", time.Token);
            await peer.Database.CurrentTransaction!.CommitAsync(time.Token);
            WeeklyObservation.Record("79.peer.commit", true);
        }
        await using var transaction = await peer.Database.BeginTransactionAsync(time.Token);
        await peer.Database.ExecuteSqlRawAsync("SET LOCAL deadlock_timeout='10s'", time.Token);
        await peer.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT root_id FROM cp6_stock_move_v1.root_heads WHERE tenant_id={h.Tenant}
                AND environment_id={ScopeFence(h).EnvironmentId} AND root_id={K.Key(fixture.Opening.Roots[0].Ref)} FOR UPDATE
            """, time.Token);
        var waiting = HoldRootThenWait();
        try
        {
            var committed = await fixture.Owner.ExecutionAsync(id, "complete", command, time.Token);
            Assert.Equal("MOVED", committed.Lifecycle);
        }
        catch (Exception error) when (WeeklyObservation.Enabled)
        {
            WeeklyObservation.Record("79.complete.error", new { type = error.GetType().Name, code = WeeklyObservation.Code(error.Message) });
            throw;
        }
        finally
        {
            WeeklyObservation.Record("79.beforeCancel", new { reached = updateReached.Task.IsCompleted,
                cancelled = time.IsCancellationRequested, failures = probe.Failures.ToArray(),
                transactions = probe.MembershipTransactions.Distinct().Count() });
            if (!updateReached.Task.IsCompleted) time.Cancel();
            try { await waiting; }
            catch (Exception error) when (WeeklyObservation.Enabled)
            {
                WeeklyObservation.Record("79.peer.error", new { type = error.GetType().Name, cancelled = time.IsCancellationRequested });
                throw;
            }
        }
        Assert.Contains("40P01", probe.Failures);
        Assert.Equal("COMMITTED", (await fixture.Owner.OperationAsync(command.Command.CommandKey)).State);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_stock_move_v1.decisions WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task StockMove_two_location_aliases_acquire_one_capacity_row_in_the_outer_transaction()
    {
        var probe = new CapacityLockProbe();
        await using var h = await Seed(probe);
        var fixture = await RepSetup(h);
        await DraftActions(h);
        var opening = StockOpening(fixture.Observation);
        var shared = opening.Capacities[0].DomainRef;
        opening = opening with { Locations = [opening.Locations[0], opening.Locations[1],
            opening.Locations[2] with { CapacityDomainRefs = [shared] }] };
        await OpenStock(fixture, h, opening);
        var input = StockMove(opening);
        StockDirectMoveV1 firstParticipant;
        await using (var outer = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var stock = firstParticipant = new StockDirectMoveV1(h.Db, ScopeFence(h).EnvironmentId, fixture.Authority);
            Assert.Equal("POSTED", (await stock.Move(input, default)).State);
            Assert.Same(outer.GetDbTransaction(), Assert.Single(probe.Locks));
            Assert.Equal("POSTED", (await stock.Move(input, default)).State);
            Assert.Single(probe.Locks);
            await outer.RollbackAsync();
        }
        Assert.Null(await StockTransaction(fixture, h, (k, t) => k.Original(input, t)));
        Assert.Equal(1, (await StockTransaction(fixture, h, (k, t) => k.Root(input.Spans[0].RootRef, t))).Revision);
        await using var peer = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
        await using var owner = await h.Db.Database.BeginTransactionAsync();
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => firstParticipant.Move(input, default));
        Assert.Equal("STOCK_QUANTITY_TRANSACTION_REQUIRED", stale.Message);
        var participant = new StockDirectMoveV1(h.Db, ScopeFence(h).EnvironmentId, fixture.Authority);
        await participant.Fence(false, default);
        var upgrade = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => participant.Move(input, default));
        Assert.Equal("LOCK_PLAN_UNPROVEN", upgrade.Message);
        Assert.Null(await participant.Original(input, default));
        await using var independent = await peer.Database.BeginTransactionAsync();
        var unrelated = new StockDirectMoveV1(peer, ScopeFence(h).EnvironmentId, fixture.Authority);
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => unrelated.Move(input, default));
        Assert.Equal("STOCK_QUANTITY_TRANSACTION_REQUIRED", failure.Message);
        var readFailure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => unrelated.Original(input, default));
        Assert.Equal("STOCK_QUANTITY_TRANSACTION_REQUIRED", readFailure.Message);
        await independent.CommitAsync();
        Assert.Null(await participant.Original(input, default));
    }

    [Fact]
    public void StockMove_registry_preserves_stage_and_local_order_and_rejects_missing_alias_reverse_or_cycle()
    {
        StockResourceUse Use(string alias, StockResourceStage stage, int depth = 0) =>
            new(alias, new("原关系", alias), new(stage, depth, "原登记所有者", alias), StockResourceMode.Shared);
        var catalogue = Use("目录", StockResourceStage.Catalogue);
        var movement = Use("原移动", StockResourceStage.Movement);
        var canonical = Use("原来源", StockResourceStage.Canonical);
        var warehouse = Use("仓", StockResourceStage.Scope);
        var location = Use("库位", StockResourceStage.Scope, 1);
        var metric = Use("容量", StockResourceStage.Detail);
        var second = metric with { Alias = "另一端的容量", Mode = StockResourceMode.Exclusive };
        var receipt = Use("回执", StockResourceStage.LocalTerminal);
        var audit = Use("审计", StockResourceStage.LocalTerminal);
        StockResourceUse[] all = [audit, receipt, second, metric, location, warehouse, canonical, movement, catalogue];
        var aliases = all.Select(member => member.Alias).ToArray();
        StockResourceEdge[] edges = [new(movement.Alias, canonical.Alias), new(receipt.Alias, audit.Alias)];
        var result = StockResourceRegistrationV1.Collect(aliases, all, edges);
        Assert.Equal(new[] { catalogue, movement, canonical, warehouse, location, metric, receipt, audit }
            .Select(member => member.Physical), result.Select(row => row.Physical));
        var folded = Assert.Single(result, row => row.Physical == metric.Physical);
        Assert.Equal(2, folded.Aliases.Length);
        Assert.Equal(StockResourceMode.Exclusive, folded.Mode);
        void Reject(StockResourceUse[] uses, StockResourceEdge[] relations) =>
            Assert.Equal("LOCK_PLAN_UNPROVEN", Assert.Throws<OrderPriceCorrectionException>(
                () => StockResourceRegistrationV1.Collect(aliases, uses, relations)).Message);
        Reject(all.Where(use => use != second).ToArray(), edges);
        Reject(all, [new(movement.Alias, catalogue.Alias)]);
        Reject(all, [.. edges, new(audit.Alias, receipt.Alias)]);
        Reject(all, [new("未登记的叶", receipt.Alias)]);
        Reject([.. all, second with { Physical = new("另一个关系", second.Physical.RowKey) }], edges);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockMove_incomplete_registered_writer_set_blocks_new_effect_and_keeps_prior_original()
    {
        await using var h = await Seed();
        var fixture = await RepSetup(h);
        await DraftActions(h);
        var opening = StockOpening(fixture.Observation, claim: false);
        await OpenStock(fixture, h, opening);
        var posted = StockMove(opening, to: "1");
        var receipt = await StockTransaction(fixture, h, (k, ct) => k.Move(posted, ct));
        var pending = StockMove(opening, from: "1", to: "2");
        var target = opening.Locations[2];
        var environment = ScopeFence(h).EnvironmentId;
        Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM cp6_stock_move_v1.writer_bindings WHERE tenant_id={h.Tenant} AND environment_id={environment}
                AND location_id={K.Key(target.Ref)} AND product_code={opening.Products[0].NativeProductCode}
            """));
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            StockTransaction(fixture, h, (k, ct) => k.Move(pending, ct)));
        Assert.Equal("LOCK_PLAN_UNPROVEN", denied.Message);
        Assert.Null(await StockTransaction(fixture, h, (k, ct) => k.Original(pending, ct)));
        Assert.Equal(K.Hash(receipt), K.Hash(await StockTransaction(fixture, h, (k, ct) => k.Move(posted, ct))));
        var capacity = await StockTransaction(fixture, h, (k, ct) => k.CapacitySnapshot(opening.Capacities[2].DomainRef, ct));
        Assert.Equal("1.00000000", capacity.Occupied);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockMove_serialization_victim_recovers_original_then_retries_the_same_intent()
    {
        await using var h = await Seed();
        var fixture = await RepSetup(h);
        await DraftActions(h);
        var opening = StockOpening(fixture.Observation, claim: false);
        await OpenStock(fixture, h, opening);
        var input = StockMove(opening, to: "1");
        var concurrent = StockMove(opening, from: "1", to: "2");
        await using var peerDb = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
        var peer = h with { Db = peerDb };
        var peerFixture = fixture with { Authority = RepAuthority(peer) };
        await using (var outer = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var stock = new StockDirectMoveV1(h.Db, ScopeFence(h).EnvironmentId, fixture.Authority);
            await stock.CapacitySnapshot(opening.Capacities[2].DomainRef, default);
            await StockTransaction(peerFixture, peer, (k, t) => k.Move(concurrent, t));
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => stock.Move(input, default));
            Assert.Equal(Npgsql.PostgresErrorCodes.SerializationFailure,
                Assert.IsType<Npgsql.PostgresException>(failure.InnerException).SqlState);
            await outer.RollbackAsync();
        }
        Assert.Null(await StockTransaction(fixture, h, (k, t) => k.Original(input, t)));
        var receipt = await StockTransaction(fixture, h, (k, t) => k.Move(input, t));
        var original = await StockTransaction(fixture, h, (k, t) => k.Original(input, t));
        Assert.Equal(input.CanonicalKey, receipt.CanonicalKey);
        Assert.Equal(K.Hash(receipt), K.Hash(original!));
    }
}
