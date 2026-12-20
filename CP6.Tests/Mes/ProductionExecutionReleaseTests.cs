using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0807_real_release_holds_original_routing_claim_and_blocks_after_suspension()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [new ReleasePlans()]);
        foreach (var action in new[] { "query", "start", "report", "complete" })
            await EngineeringAction(h, OperationsOwnerV1.Production, action);
        var (f, orders, original, _) = await CreateReleasePair(h, _ => Task.CompletedTask);
        var snapshot = await orders.ReadManufacturingSnapshotAsync(original.WorkOrderId, original.SnapshotId, default);
        var operation = Assert.Single(snapshot.Operations);
        var id = operation.Operation.OccurrenceId;
        var root = new WorkOrderReleaseRootV1(snapshot.RootId, snapshot.Id, original.SnapshotDigest, []);
        var (quality, control, _) = await RegisterWorkOrderQuality(h, f, root, snapshot, operation);
        var (resources, scope) = await ActivateReleaseResources(h, f, snapshot, operation);
        var authority = ExecutionAuthority(h);
        var evidence = new SimulatedWorkOrderResourceEvidence(h, new("SIMULATED-WP08-07", Guid.NewGuid(), "1", new string('a',64)));
        var release = new WorkOrderReleaseOwnerV1(h.Db, authority, orders, ScopeFence(h), quality, resources,
            Documents(h, f.Files), [], [evidence]);
        var digest = await release.PrepareQualityAsync(new(root.RootId, root.SnapshotId, root.SnapshotDigest, id, control), default);
        // 设备启用保留微秒，取整后不得把实际开始移到启用之前。
        var now = DateTimeOffset.FromUnixTimeSeconds(f.Clock.GetUtcNow().ToUnixTimeSeconds() + 1);
        f.Clock.Current = now;
        var candidate = new WorkOrderResourceCandidateV1(root.RootId, root.SnapshotId, root.SnapshotDigest,
            id, scope.Id, scope.Version, now, now.AddMinutes(20), now.AddMinutes(8));
        var preflight = await release.PrepareResourceAsync(candidate, default);
        var claim = await release.ClaimResourceAsync(new(Guid.NewGuid(), preflight.Id, candidate), default);
        var request = new WorkOrderReleaseCommandV1(Guid.NewGuid(), [root with { Occurrences = [new(id,digest,claim.CommandId)] }]);
        await release.ReleaseAsync(request, default);
        var site = new SimulatedSite();
        var service = new ProductionExecutionOwnerV1(h.Db, authority, ScopeFence(h), new("DEMO"), orders, release, resources, quality, [site]);
        var context = await service.ContextAsync(original.WorkOrderNo);
        var binding = site.Scopes[id];
        Assert.Equal(claim.CommandId, binding.ClaimId);
        Assert.Equal(claim.AdmissionDigest, binding.ClaimDigest);
        Assert.Equal(operation.Routing, binding.Routing);
        Assert.Null(Assert.Single(context.Operations).Intent);
        var time = now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var measures = snapshot.Reservation.Shares.Select(s =>
            new ProductionMeterV1(s.Limit, s.Limit.Profile == "REL-OPERATION-OCCURRENCE-v1" ? "1" : s.Granted)).ToArray();
        site.Current = new(binding, new("MES_SITE", Guid.NewGuid(), "1", MaterialValuesV1.Digest(time)),
            new("MES_WO", binding.Reservation.Id, "1", binding.Reservation.InputDigest),
            new("MES_SITE", h.User, "1", MaterialValuesV1.Digest(h.User)), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "0", "2", "0", "START", "NONE", "0", "0", new(time, time, "UTC"), [], measures, [], []);
        var start = new ProductionExecutionCommandV1(Guid.NewGuid(), Assert.Single((await service.ContextAsync(original.WorkOrderNo)).Operations).Intent!);
        Assert.Equal("RUNNING", (await service.RecordAsync(start)).State);
        var count = await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_resource_control_v1.claims WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        Assert.Equal(1, count);
        site.Current = site.Current with { Action = "REPORT", Mode = "INCREMENT", Good = "2",
            Source = site.Current.Source with { Id = Guid.NewGuid() }, StableOccurrenceId = Guid.NewGuid(),
            Parts = [new("0", "2", "GOOD")], ExpectedRevision = "1" };
        var report = new ProductionExecutionCommandV1(Guid.NewGuid(), Assert.Single((await service.ContextAsync(original.WorkOrderNo)).Operations).Intent!);
        await release.SuspendAsync(new(Guid.NewGuid(), snapshot.RootId, request.OperationId), default);
        Assert.Null(Assert.Single((await service.ContextAsync(original.WorkOrderNo)).Operations).Intent);
        Assert.Equal("WORK_ORDER_EXECUTION_SUSPENDED", await Denied(() => service.RecordAsync(report), 409));
        Assert.Equal(start.OperationId, (await service.OriginalAsync(snapshot.RootId, start.OperationId)).OperationId);
        var legacy = new ProductionResultService(h.Db, new MesSequenceService(h.Db), orders, null!, null!, owner: authority);
        Assert.Equal("EXEC_CURRENT_BASIS_REQUIRED", await Denied(() => legacy.StartAsync(
            new() { WorkOrderNo = original.WorkOrderNo, ProcessCd = operation.Operation.ProcessCode, TaskCd = "1" }, null), 409));
    }
}
