using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 只模拟最终检验专业来源。保留首次签发的完整范围、当前政策及计划，不能跨原件借用。
    private sealed class OutputPolicyFixture : IOutputInspectionSourceV1
    {
        internal bool Current = true;
        internal bool Visible = true;
        private OutputInspectionBindingV1? original;
        private readonly Guid policy = Guid.NewGuid(), plan = Guid.NewGuid();
        public Task<OutputInspectionProofV1?> HoldAsync(CP6Context db, Guid actor, OutputInspectionBindingV1 binding, CancellationToken ct)
        {
            Assert.NotNull(db.Database.CurrentTransaction);
            original ??= binding;
            if (!Current || !Visible || binding != original || binding.Mode != "DEMO" ||
                binding.Tenant != db.CurrentTenantId || actor != binding.Actor) return Task.FromResult<OutputInspectionProofV1?>(null);
            return Task.FromResult<OutputInspectionProofV1?>(new(binding, new("QA-POL", policy, "1", MaterialValuesV1.Digest(binding)),
                new("QA-PLAN", plan, "1", MaterialValuesV1.Digest(new { plan, binding })), "REQUIRED", "DISCRETE"));
        }

        public Task<bool> CanReadAsync(CP6Context db, Guid actor, OutputInspectionProofV1 proof, CancellationToken ct) =>
            Task.FromResult(Visible && proof.Binding == original && proof.Binding.Tenant == db.CurrentTenantId &&
                proof.Binding.Actor == actor && proof.Policy.Id == policy && proof.Plan.Id == plan);
    }

    private static async Task OutputActions(Harness h)
    {
        foreach (var action in new[] { "output.read", "output.declare", "output.split", "output.receipt" })
            await EngineeringAction(h, OperationsOwnerV1.Production, action);
        foreach (var action in new[] { "query", "post" }) await EngineeringAction(h, OperationsOwnerV1.Receipt, action);
    }

    private static async Task<WorkOrderExecutionDeliveryV1[]> OutputEnds(ExecutionFixture f, bool applyLast = true)
    {
        var ends = new List<WorkOrderExecutionDeliveryV1>();
        for (var i = 0; i < 2; i++)
        {
            await ApplyExecution(f, await SendExecution(f, i, "START"));
            await ApplyExecution(f, await SendExecution(f, i, "REPORT", "100"));
            var end = await SendExecution(f, i, "COMPLETE");
            if (i == 0 || applyLast) await ApplyExecution(f, end);
            ends.Add(end);
        }
        return ends.ToArray();
    }

    private static OutputDeclarationV1 ConfirmOutput(OutputPreparationV1 prepared) =>
        new(Guid.NewGuid(), prepared.RootId, prepared.OperationId, prepared.Plan!.Digest,
            [new("A", "0", "40"), new("B", "40", "100")]);

    private static async Task<OutputDeclarationV1> PrepareOutput(Harness h, ExecutionFixture f, FinalOutputOwnerV1 service)
    {
        await OutputActions(h);
        var end = (await OutputEnds(f))[1];
        return ConfirmOutput(await service.PrepareAsync(new(Guid.NewGuid(), f.Root, end.Event.Receipt.OperationId)));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0808_ack_gap_then_applied_two_hundreds_freeze_one_budget_and_whole_population()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        await OutputActions(h);
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, [new OutputPolicyFixture()]);
        var before = await h.Db.Stocks.CountAsync();
        var ends = await OutputEnds(f, false);
        Assert.Equal("SOURCE_NOT_FINAL", await Denied(() =>
            service.PrepareAsync(new(Guid.NewGuid(), f.Root, ends[0].Event.Receipt.OperationId)), 409));
        var end = ends[1];
        await f.Owner.WorkOrderFacts.ReceiveAsync(Bytes(end));
        var prepare = new OutputPrepareCommandV1(Guid.NewGuid(), f.Root, end.Event.Receipt.OperationId);
        var pending = await service.PrepareAsync(prepare);
        Assert.Equal("WAITING_WO_FACT", pending.State);
        Assert.Null(pending.Plan);
        Assert.Empty(pending.ProducingExecutionFactRefs);
        Assert.Equal("APPLIED", (await f.Owner.WorkOrderFacts.ResolveAsync(f.Root, end.OperationId)).State);
        var ready = await service.PrepareAsync(prepare);
        Assert.Equal(end.Fact, Assert.Single(ready.ProducingExecutionFactRefs));
        var wip = await service.SupplyForExecutionAsync(f.Root, prepare.ExecutionId);
        Assert.Equal("100.00000000", wip.WorkInProcess);
        Assert.Null(wip.Produced);
        var command = ConfirmOutput(ready);
        foreach (var bad in new OutputPartitionV1[][] {
            [new("A", "0", "40"), new("B", "20", "100")], [new("A", "0", "40")],
            [new("A", "0", "40.5", true), new("B", "40.5", "100")] })
            await Denied(() => service.DeclareAsync(command with { Partitions = bad }), 409);
        var result = await service.DeclareAsync(command);
        var output = result.Output;
        Assert.Equal("100.00000000", output.Quantity);
        Assert.Equal("FINAL_OUTPUT", output.Kind);
        Assert.Equal(end.Event.Evidence.IdentityDomain, output.Fact.IdentityDomain);
        Assert.Equal(end.Event.Evidence.StableOccurrenceId, output.Fact.ActualId);
        Assert.Equal(end.Fact, Assert.Single(output.ProducingExecutionFactRefs));
        Assert.Equal(ends[0].Fact, Assert.Single(output.Fact.Dependencies));
        Assert.Equal("100.00000000", output.Quality.Binding.Range.To);
        Assert.Equal("TRIAL_INSPECTION", output.Quality.Binding.Stage);
        Assert.Empty(output.Quality.ReceiptMappings);
        Assert.Equal("NOT_DECIDED", output.QualityDecision);
        Assert.Equal("NOT_RECEIVED", output.PhysicalReceipt);
        Assert.False(output.ManufacturingCompleted);
        Assert.Equal(2, output.Partitions.Length);
        Assert.Equal("100.00000000", Assert.Single(output.Coordinates).Output.To);
        Assert.Equal(before, await h.Db.Stocks.CountAsync());
        Assert.Equal(100m, await h.Db.Database.SqlQuery<decimal>($"""
            SELECT sum(unit_start) AS "Value" FROM cp6_mes_exec_v1.events WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        var supply = await service.SupplyAsync(f.Root, output.Id);
        var moved = await service.SupplyForExecutionAsync(f.Root, prepare.ExecutionId);
        Assert.Equal("0.00000000", moved.WorkInProcess);
        Assert.True(MaterialValuesV1.Equal(supply, moved.Produced));
        var inspection = await service.InspectionSourceAsync(f.Root, output.Id);
        Assert.Equal("OUT-QA-SOURCE-1", inspection.Schema);
        Assert.Equal(output.Quality.SourceKey, inspection.SourceKey);
        Assert.Equal(output.Quality.Binding.Range, Assert.Single(inspection.OutputRanges));
        Assert.Empty(inspection.ReceiptMappings);
        Assert.Equal(f.Root, supply.RootId);
        Assert.Equal(output.Reference, supply.OutputRef);
        Assert.Equal("100.00000000", supply.Produced);
        Assert.Equal("0.00000000", supply.WorkInProcess);
        Assert.Null(supply.Available);
        Assert.True(MaterialValuesV1.Equal(result, await service.OriginalAsync(f.Root, command.OperationId)));
        Assert.True(MaterialValuesV1.Equal(result, await service.DeclareAsync(command)));
        await Denied(() => service.DeclareAsync(command with { Partitions = [new("C", "0", "100")] }), 409);
        await Denied(() => service.DeclareAsync(command with { OperationId = Guid.NewGuid() }), 409);
        Assert.Equal(1, await OutputCount(h));
    }

    private static Task<int> OutputCount(Harness h) => h.Db.Database.SqlQuery<int>($"""
        SELECT count(*)::int AS "Value" FROM cp6_mes_output_v1.outputs WHERE tenant_id={h.Tenant}
        """).SingleAsync();

    private static async Task<(InboundReceiptProtocolV1 Protocol, ReturnStockPlaceV1 Place)> OutputInbound(Harness h)
    {
        var authority = FormalRmaAuthority(h);
        var seq = new WmsSequenceService(h.Db);
        var warehouse = new Warehouse { WarehouseCd = "FG08", WarehouseName = "模拟成品库", WarehouseType = 1 };
        var location = new Location { WarehouseCd = warehouse.WarehouseCd, LocationCd = "HOLD", AreaCd = "A" };
        h.Db.Warehouses.Add(warehouse);
        h.Db.Locations.Add(location);
        h.Db.WmsRoleScopes.Add(new() { RoleId = 72, WarehouseCd = warehouse.WarehouseCd, AreaCd = "A" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var service = new InboundService(h.Db, seq, new StockMovementService(h.Db, seq, owner: authority), owner: authority);
        return (service.ReceiptProtocol, new("LOCATION", warehouse.Id, location.Id));
    }

    private static async Task<OutputGrantCommandV1> RequestOutput(
        (InboundReceiptProtocolV1 Protocol, ReturnStockPlaceV1 Place) inbound, FinalOutputV1 output, string from, string to)
    {
        var input = new InboundProductionRequestV1(Guid.NewGuid(), "TRIAL", output.Site.Id, output.Reference,
            output.LineKey, new(from, to), Format(Number(to) - Number(from)), output.Unit, null,
            inbound.Place, DateTimeOffset.UnixEpoch, "隔离模拟试制收货申请");
        var draft = await inbound.Protocol.RegisterProductionAsync(Bytes(input), input.RequestKey, default);
        var work = await inbound.Protocol.PrepareProductionAsync(Guid.Parse(draft.Ref.Id), draft.EntityTag, Guid.NewGuid(),
            new("1", draft.InputDigest), default);
        Assert.Equal("FENCED", work.Status);
        return new(output.Fact.Scope.RootId, output.Id, input.RequestKey, draft.Ref);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0808_concurrent_grants_40_60_same_lineage_subject_and_original_no_extra_stock()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var f = await PrepareExecution(h);
        var policy = new OutputPolicyFixture();
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, [policy]);
        var output = (await service.DeclareAsync(await PrepareOutput(h, f, service))).Output;
        var inbound = await OutputInbound(h);
        var forty = await RequestOutput(inbound, output, "0", "40");
        var sixty = await RequestOutput(inbound, output, "40", "100");
        await using var peer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        var other = new FinalOutputOwnerV1(peer, f.Other(h with { Db = peer }), [policy]);
        var granted = await Task.WhenAll(service.GrantAsync(forty), other.GrantAsync(sixty));
        Assert.All(granted, g =>
        {
            Assert.Equal(output.Allowance, g.Allowance);
            Assert.Equal("HELD", g.State);
            Assert.Equal(output.Reference, g.OutputRef);
            Assert.Equal("MES_OUTPUT", g.Subject.ReceiptSource.Producer);
            Assert.Equal(output.Id.ToString("D"), g.Subject.ReceiptSource.DocumentId);
            Assert.Equal("0.00000000", g.Subject.Range.From);
        });
        Assert.NotEqual(granted[0].Leaf, granted[1].Leaf);
        Assert.Equal("40.00000000", granted[0].Subject.Range.To);
        Assert.Equal("60.00000000", granted[1].Subject.Range.To);
        Assert.Equal("40.00000000", granted[1].SourceRange.From);
        Assert.Equal("100.00000000", granted[1].SourceRange.To);
        var alias = forty with { Request = forty.Request with { Id = forty.Request.Id.ToUpperInvariant() } };
        Assert.True(MaterialValuesV1.Equal(granted[0], await service.GrantAsync(alias)));
        Assert.True(MaterialValuesV1.Equal(granted[1], await service.GrantOriginalAsync(sixty)));
        var api = new ProductionResultController(null!);
        var original = JsonSerializer.Serialize(forty, MaterialValuesV1.Json);
        foreach (var raw in new[] { original.Replace("\"owner\":\"WMS_IN\",", ""),
            original.Replace("\"WMS_IN\"", "null"), original.Replace("\"WMS_IN\"", "\"\"") })
        {
            using var missing = JsonDocument.Parse(raw);
            if (raw.Contains("\"owner\":\"\""))
                await Denied(() => api.OutputGrant(missing.RootElement, service, default), 400);
            else
                Assert.IsType<BadRequestObjectResult>(await api.OutputGrant(missing.RootElement, service, default));
        }
        var excess = await RequestOutput(inbound, output, "30", "80");
        await Denied(() => service.GrantAsync(excess), 409);
        var tooMuch = await RequestOutput(inbound, output, "100", "101");
        await Denied(() => service.GrantAsync(tooMuch), 409);
        foreach (var wrong in new[] { forty.Request with { Digest = new string('a',64) },
            forty.Request with { Owner = "MES" }, forty.Request with { Version = "2" },
            forty.Request with { Id = sixty.Request.Id } })
            await Denied(() => service.GrantAsync(forty with { Request = wrong }), 409);
        var authority = ExecutionAuthority(h);
        Task<OutputGrantV1> Check(OutputReceiptSubjectV1? subject) =>
            authority.ExecuteAsync(OperationsOwnerV1.Mes, "start", true, (a, ct) =>
                service.HoldForReceiptAsync(h.Db, a, forty, granted[0].GrantRef, subject, ct));
        await Denied(() => Check(null), 409);
        await Denied(() => Check(granted[1].Subject), 409);
        Assert.True(MaterialValuesV1.Equal(granted[0], await Check(granted[0].Subject)));
        policy.Current = false;
        await Denied(() => Check(granted[0].Subject), 409);
        Assert.True(MaterialValuesV1.Equal(granted[0], await service.GrantOriginalAsync(forty)));
        policy.Current = true;
        var close = new OutputCloseCommandV1(Guid.NewGuid(), forty);
        var closed = await service.CloseAsync(close);
        Assert.False(closed.BudgetReleased);
        Assert.Equal("FENCE_ONLY", closed.State);
        Assert.True(MaterialValuesV1.Equal(closed, await service.CloseAsync(close)));
        Assert.True(MaterialValuesV1.Equal(closed, await service.CloseOriginalAsync(close)));
        await Denied(() => Check(granted[0].Subject), 410);
        await Denied(() => service.GrantAsync(excess), 409);
        Assert.Empty(await h.Db.InboundReceipts.ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0808_defect_gap_preserves_physical_coordinates_and_splits_only_good()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        await OutputActions(h);
        await ApplyExecution(f, await SendExecution(f, 0, "START"));
        await ApplyExecution(f, await SendExecution(f, 0, "REPORT", "100"));
        await ApplyExecution(f, await SendExecution(f, 0, "COMPLETE"));
        await ApplyExecution(f, await SendExecution(f, 1, "START"));
        var command = await f.Next(1, "REPORT", "90", "10");
        f.Source.Current = f.Source.Current! with
        {
            Parts = [new("0", "30", "GOOD"), new("30", "40", "DEFECT"), new("40", "100", "GOOD")]
        };
        var intent = (await f.Owner.ContextAsync(f.No)).Operations[1].Intent!;
        var reported = await f.Owner.RecordAsync(command with { Intent = intent });
        await ApplyExecution(f, await f.Owner.WorkOrderDeliveryAsync(f.Root, reported.OperationId,
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default));
        var end = await SendExecution(f, 1, "COMPLETE");
        await ApplyExecution(f, end);
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, [new OutputPolicyFixture()]);
        var plan = await service.PrepareAsync(new(Guid.NewGuid(), f.Root, end.Event.Receipt.OperationId));
        var output = (await service.DeclareAsync(new(Guid.NewGuid(), f.Root, plan.OperationId,
            plan.Plan!.Digest, [new("同标签", "0", "40"), new("同标签", "40", "90")]))).Output;
        Assert.Equal("90.00000000", output.Quantity);
        Assert.Equal("40.00000000", output.Coordinates[1].Physical.From);
        Assert.Equal("30.00000000", output.Coordinates[1].Output.From);
        var grant = await service.GrantAsync(await RequestOutput(await OutputInbound(h), output, "20", "50"));
        Assert.Equal(2, grant.Coordinates.Length);
        Assert.Equal(new QualityRangeV1("20.00000000", "30.00000000"), grant.Coordinates[0].Produced);
        Assert.Equal(new QualityRangeV1("40.00000000", "60.00000000"), grant.Coordinates[1].Produced);
        Assert.Equal("30.00000000", grant.Subject.Range.To);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0808_supply_lag_does_not_add_a_stale_representative()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        await OutputActions(h);
        var service = new FinalOutputOwnerV1(h.Db, f.Owner, []);
        await ApplyExecution(f, await SendExecution(f, 0, "START"));
        await ApplyExecution(f, await SendExecution(f, 0, "REPORT", "100"));
        await ApplyExecution(f, await SendExecution(f, 0, "COMPLETE"));
        await ApplyExecution(f, await SendExecution(f, 1, "START"));
        var first = await SendExecution(f, 1, "REPORT", "40");
        await ApplyExecution(f, first);
        var forty = await service.SupplyForExecutionAsync(f.Root, first.Event.Receipt.OperationId);
        Assert.Equal("40.00000000", forty.WorkInProcess);
        var next = await SendExecution(f, 1, "REPORT", "100");
        var lag = await service.SupplyForExecutionAsync(f.Root, first.Event.Receipt.OperationId);
        Assert.Equal("UNKNOWN", lag.State);
        Assert.Null(lag.WorkInProcess);
        Assert.Null(lag.Produced);
        await ApplyExecution(f, next);
        Assert.Equal("UNKNOWN", (await service.SupplyForExecutionAsync(f.Root, first.Event.Receipt.OperationId)).State);
        Assert.Equal("100.00000000", (await service.SupplyForExecutionAsync(f.Root, next.Event.Receipt.OperationId)).WorkInProcess);
    }
}
