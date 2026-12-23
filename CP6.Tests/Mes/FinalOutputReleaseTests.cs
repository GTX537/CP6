using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact(Timeout = 5_350_000)]
    public async Task Wp0808_real_release_signed_snapshot_execution_adoption_and_final_output()
    {
        var phaseLog = Path.Combine(Environment.GetEnvironmentVariable(CurrentPermissionPostgresFactAttribute.RootVariable)!,
            "wp0808-phases.tsv");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // 进入下一步前落盘，进程超时仍可从末行定位。各列为 UTC、累计毫秒、即将执行的步骤。
        void Phase(string stage) => File.AppendAllText(phaseLog, $"{DateTimeOffset.UtcNow:O}\t{clock.ElapsedMilliseconds}\t{stage}\n");

        Phase("seed");
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [new ReleasePlans()]);
        Phase("actions");
        foreach (var action in new[] { "query", "start", "report", "complete" })
            await EngineeringAction(h, OperationsOwnerV1.Production, action);
        await OutputActions(h);
        Phase("createFirstReleaseOrder");
        var (f, orders, original, _) = await CreateFirstReleaseOrder(h, stage => { Phase(stage); return Task.CompletedTask; });
        Phase("readSnapshot");
        var snapshot = await orders.ReadManufacturingSnapshotAsync(original.WorkOrderId, original.SnapshotId, default);
        var operation = Assert.Single(snapshot.Operations);
        var id = operation.Operation.OccurrenceId;
        var root = new WorkOrderReleaseRootV1(snapshot.RootId, snapshot.Id, original.SnapshotDigest, []);
        Phase("registerQuality");
        var (quality, control, _) = await RegisterWorkOrderQuality(h, f, root, snapshot, operation, verifyCreateReplay: false);
        Phase("activateResources");
        var (resources, scope) = await ActivateReleaseResources(h, f, snapshot, operation);
        var authority = ExecutionAuthority(h);
        var evidence = new SimulatedWorkOrderResourceEvidence(h, new("SIMULATED-WP08-08", Guid.NewGuid(), "1", new string('a',64)));
        var release = new WorkOrderReleaseOwnerV1(h.Db, authority, orders, ScopeFence(h), quality, resources,
            Documents(h, f.Files), [], [evidence]);
        Phase("prepareQuality");
        var digest = await release.PrepareQualityAsync(new(root.RootId, root.SnapshotId, root.SnapshotDigest, id, control), default);
        var now = DateTimeOffset.FromUnixTimeSeconds(f.Clock.GetUtcNow().ToUnixTimeSeconds() + 1);
        f.Clock.Current = now;
        var candidate = new WorkOrderResourceCandidateV1(root.RootId, root.SnapshotId, root.SnapshotDigest,
            id, scope.Id, scope.Version, now, now.AddMinutes(20), now.AddMinutes(8));
        Phase("prepareResource");
        var preflight = await release.PrepareResourceAsync(candidate, default);
        Phase("claim");
        var claim = await release.ClaimResourceAsync(new(Guid.NewGuid(), preflight.Id, candidate), default);
        var request = new WorkOrderReleaseCommandV1(Guid.NewGuid(), [root with { Occurrences = [new(id,digest,claim.CommandId)] }]);
        Phase("release");
        await release.ReleaseAsync(request, default);
        var site = new SimulatedSite();
        var service = new ProductionExecutionOwnerV1(h.Db, authority, ScopeFence(h), new("DEMO"), orders, release, resources, quality, [site]);
        Phase("context");
        await service.ContextAsync(original.WorkOrderNo);
        Phase("siteEvidence");
        var binding = site.Scopes[id];
        var time = now.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var measures = snapshot.Reservation.Shares.Select(s =>
            new ProductionMeterV1(s.Limit, s.Limit.Profile == "REL-OPERATION-OCCURRENCE-v1" ? "1" : s.Granted)).ToArray();
        site.Current = new(binding, new("MES_SITE", Guid.NewGuid(), "1", MaterialValuesV1.Digest(time)),
            new("MES_WO", binding.Reservation.Id, "1", binding.Reservation.InputDigest),
            new("MES_SITE", h.User, "1", MaterialValuesV1.Digest(h.User)), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "0", "2", "0", "START", "NONE", "0", "0", new(time, time, "UTC"), [], measures, [], []);
        ProductionExecutionReceiptV1? prior = null;
        foreach (var action in new[] { "START", "REPORT", "COMPLETE" })
        {
            Phase(action + "-intent");
            var value = site.Current!;
            site.Current = value with
            {
                Action = action, ExpectedRevision = prior?.Revision ?? "0",
                Mode = action == "REPORT" ? "INCREMENT" : "NONE",
                Good = action == "REPORT" ? "2" : "0", Parts = action == "REPORT" ? [new("0", "2", "GOOD")] : [],
                Source = value.Source with { Id = Guid.NewGuid(), Digest = MaterialValuesV1.Digest(new { time, action }) }
            };
            var intent = action == "COMPLETE"
                ? Assert.Single((await service.ContextAsync(original.WorkOrderNo)).Operations).Intent!
                : ProductionExecutionDecisionV1.Intent(binding, site.Current, prior);
            Phase(action + "-record");
            prior = await service.RecordAsync(new(Guid.NewGuid(), intent));
            Phase(action + "-delivery");
            var delivery = await service.WorkOrderDeliveryAsync(root.RootId, prior.OperationId,
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default);
            Phase(action + "-adopt");
            var result = await service.WorkOrderFacts.AdoptAsync(Bytes(delivery));
            Assert.Equal("APPLIED", result.State);
            Assert.False(result.Proof!.Restricted);
        }
        Phase("prepare-output");
        var output = new FinalOutputOwnerV1(h.Db, service, []);
        var plan = await output.PrepareAsync(new(Guid.NewGuid(), root.RootId, prior!.OperationId));
        Assert.Equal("READY", plan.State);
        Phase("declare-output");
        var final = (await output.DeclareAsync(new(Guid.NewGuid(), root.RootId, plan.OperationId,
            plan.Plan!.Digest, [new("A", "0", "1"), new("B", "1", "2")]))).Output;
        Assert.Equal("2.00000000", final.Quantity);
        Assert.Equal(binding, final.Fact.Scope);
        Assert.Equal(Assert.Single(prior.Outputs), final.Candidate);
        Assert.Equal(snapshot.Source.Baseline, final.Quality.Binding.Baseline);
        Assert.Null(final.Quality.Policy);
        Assert.Equal(1, await OutputCount(h));
        Phase("finished");
    }
}
