using CP6.Core.Services.Integration;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0905_execution_projection_actual_portions_predecessors_and_withdrawal()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        f.Source.Mapping = SiteMapping();
        var start = await SendExecution(f, 0, "START");
        var authority = ExecutionAuthority(h);
        Task<IpqcExecutionChainV1> Read(string revision, bool current = true) =>
            authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, (access, ct) =>
                f.Owner.HoldIpqcChain(access, f.Root, start.Fact.Id, revision, current, ct));
        await ApplyExecution(f, start);
        await Denied(() => Read("1"), 404);
        var forty = await SendExecution(f, 0, "REPORT", "40");
        await Denied(() => Read("2"), 404);
        await ApplyExecution(f, forty);
        var initial = await Read("2");
        Assert.Single(initial.Reports);
        Assert.Equal(new MatRange("A", "0", "40"), Assert.Single(initial.Reports[0].Scope.Ranges));
        Assert.Equal("40", initial.Reports[0].Quantity.Value);
        var next = await f.Next(0, "REPORT", "80", "20");
        var report = await f.Owner.RecordAsync(next);
        var hundred = await f.Owner.WorkOrderDeliveryAsync(f.Root, report.OperationId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.Equal("STALE_HEAD", await Denied(() => Read("2"), 409));
        var pending = await f.Owner.WorkOrderFacts.AdoptAsync(Bytes(hundred));
        Assert.Equal("APPLIED", pending.State);
        var chain = await Read("3");
        Assert.Equal(2, chain.Reports.Length);
        Assert.Equal(Bytes(initial.Reports[0]), Bytes(chain.Reports[0]));
        var last = chain.Reports[1];
        Assert.Equal(new[] { new MatRange("A", "0", "60"), new("B", "60", "80"), new("B", "80", "100") }, last.Scope.Ranges);
        Assert.Equal(new[] { "GOOD", "GOOD", "DEFECT" }, last.Parts.Select(p => p.Classification));
        Assert.Equal("100", last.Quantity.Value);
        Assert.Equal(forty.Fact, chain.Reports[0].Adoption.Fact);
        Assert.Equal(hundred.Fact, last.Adoption.Fact);
        var split = last.Adoption with { Coverage = [new("0", "40", "GOOD"), new("40", "80", "GOOD"), new("80", "100", "DEFECT")] };
        Assert.Equal(last.Manifest, ProductionExecutionOwnerV1.ProjectReport(split, f.Source.Mapping!).Manifest);
        var shifted = split with { PhysicalFrom = "10", PhysicalTo = "110", Coverage = [new("10", "90", "GOOD"), new("90", "110", "DEFECT")] };
        var translated = ProductionExecutionOwnerV1.ProjectReport(shifted, f.Source.Mapping!);
        Assert.Equal(last.Scope.Ranges, translated.Scope.Ranges);
        Assert.Equal("10", translated.Parts[0].PhysicalFrom);
        Assert.Equal(Bytes(initial.Reports), Bytes((await Read("2", false)).Reports));
        await Denied(() => Read("03"), 404);
        await Denied(() => Read("4"), 404);
        await ApplyExecution(f, await SendExecution(f, 0, "COMPLETE"));
        Assert.Equal(Bytes(chain.Reports), Bytes((await Read("3")).Reports));
        f.Source.Visible = false;
        await Denied(() => Read("3", false), 404);
        Assert.Equal(0, await h.Db.QualityInspections.CountAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0905_execution_missing_mapping_preserves_execution_and_blocks_qa()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var f = await PrepareExecution(h);
        var start = await SendExecution(f, 0, "START");
        await ApplyExecution(f, start);
        await ApplyExecution(f, await SendExecution(f, 0, "REPORT", "100"));
        var authority = ExecutionAuthority(h);
        Assert.Equal("MAPPING_NOT_CONFIGURED", await Denied(() =>
            authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, (a, ct) =>
                f.Owner.HoldIpqcChain(a, f.Root, start.Fact.Id, "2", true, ct)), 409));
        await ApplyExecution(f, await SendExecution(f, 0, "COMPLETE"));
        Assert.Equal(3, await AdoptionCount(h, "decisions"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0905_execution_staged_adoption_and_root_lock_in_both_orders()
    {
        var hook = new AdoptionInterceptor();
        var name = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(name, [hook]);
        var f = await PrepareExecution(h);
        f.Source.Mapping = SiteMapping();
        var start = await SendExecution(f, 0, "START");
        await ApplyExecution(f, start);
        var report = await SendExecution(f, 0, "REPORT", "40");
        var wo = f.Owner.WorkOrderFacts;
        await wo.ReceiveAsync(Bytes(report));
        var authority = ExecutionAuthority(h);
        Task<IpqcExecutionChainV1> Read(OperationsAccessV1 a, CancellationToken ct) =>
            f.Owner.HoldIpqcChain(a, f.Root, start.Fact.Id, "2", true, ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authority.ExecuteAsync<int>(OperationsOwnerV1.Mes, "start", true, async (a, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("staged", ct);
                await wo.ResolveWithinAsync(a, f.Root, report.OperationId, ct);
                await Denied(() => Read(a, ct), 404);
                await tx.RollbackToSavepointAsync("staged", ct);
                await Denied(() => Read(a, ct), 404);
                await wo.ResolveWithinAsync(a, f.Root, report.OperationId, ct);
                await tx.ReleaseSavepointAsync("staged", ct);
                await Denied(() => Read(a, ct), 404);
                throw new InvalidOperationException("模拟外层回滚");
            }));
        Assert.Equal(1, await AdoptionCount(h, "decisions"));
        await using var peer = server.ContextForDatabase(name, new TenantContext { CurrentTenantId = h.Tenant });
        var cut = await peer.Database.SqlQueryRaw<string>("SELECT pg_current_snapshot()::text AS \"Value\"").SingleAsync();
        Assert.Equal("APPLIED", (await wo.ResolveAsync(f.Root, report.OperationId)).State);
        Assert.False(await peer.Database.SqlQuery<bool>($"""
            SELECT pg_visible_in_snapshot(writer_xid,CAST({cut} AS pg_snapshot)) AS "Value"
            FROM cp6_mes_wo_exec_v1.decisions WHERE tenant_id={h.Tenant} AND operation_id={report.OperationId}
            """).SingleAsync());
        hook.Roots = 0;
        await authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (a, ct) =>
        {
            var tx = h.Db.Database.CurrentTransaction!;
            await tx.CreateSavepointAsync("locks", ct);
            await Read(a, ct);
            await wo.ReadWithinAsync(a, f.Root, start.Fact.Id, 2, ct);
            Assert.Equal(1, hook.Roots);
            await tx.RollbackToSavepointAsync("locks", ct);
            await wo.ReadWithinAsync(a, f.Root, start.Fact.Id, 2, ct);
            await Read(a, ct);
            Assert.Equal(2, hook.Roots);
            return true;
        });
    }
}
