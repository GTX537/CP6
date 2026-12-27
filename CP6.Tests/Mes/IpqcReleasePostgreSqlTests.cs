using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 现场采集、设备准入输入和上游工单质量映射由测试夹具提供。工单下达、产出、检验策略和建单均走实际入口。
    [CurrentPermissionPostgresFact(Timeout = 18_000_000)]
    public async Task Wp0905_real_release_two_sources_independent_frozen_tasks()
    {
        // 真实下达和两次策略审批可能跨越数小时。两组策略同时覆盖现场发生和真实提交时点。
        var fault = new IpqcTaskFault();
        var lost = new WorkOrderIntakeLostCommit();
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(), [new ReleasePlans(), fault, lost]);
        foreach (var action in new[] { "query", "start", "report", "complete" })
            await EngineeringAction(h, OperationsOwnerV1.Production, action);
        foreach (var action in new[] { "ipqc.resolve", "ipqc.bind" })
            await EngineeringAction(h, OperationsOwnerV1.Quality, action);
        await OutputActions(h);
        var (f, orders, original, _) = await CreateFirstReleaseOrder(h, _ => Task.CompletedTask, TimeSpan.FromHours(36),
            engineeringPolicyValidity: TimeSpan.FromDays(3));
        var snapshot = await orders.ReadManufacturingSnapshotAsync(original.WorkOrderId, original.SnapshotId, default);
        var operation = Assert.Single(snapshot.Operations);
        var id = operation.Operation.OccurrenceId;
        var root = new WorkOrderReleaseRootV1(snapshot.RootId, snapshot.Id, original.SnapshotDigest, []);
        var (upstream, control, woSource) = await RegisterWorkOrderQuality(h, f, root, snapshot, operation,
            verifyCreateReplay: false, usePermitWindow: true);
        var (resources, scope) = await ActivateReleaseResources(h, f, snapshot, operation);
        var authority = ExecutionAuthority(h);
        var resource = new SimulatedWorkOrderResourceEvidence(h, new("SIMULATED-WP09-05", Guid.NewGuid(), "1", new string('a',64)));
        var release = new WorkOrderReleaseOwnerV1(h.Db, authority, orders, ScopeFence(h), upstream, resources,
            Documents(h, f.Files), [], [resource]);
        var digest = await release.PrepareQualityAsync(new(root.RootId, root.SnapshotId, root.SnapshotDigest, id, control), default);
        var now = DateTimeOffset.FromUnixTimeSeconds(f.Clock.GetUtcNow().ToUnixTimeSeconds() + 1);
        f.Clock.Current = now;
        var candidate = new WorkOrderResourceCandidateV1(root.RootId, root.SnapshotId, root.SnapshotDigest,
            id, scope.Id, scope.Version, now, now.AddMinutes(20), now.AddMinutes(8));
        var preflight = await release.PrepareResourceAsync(candidate, default);
        var claim = await release.ClaimResourceAsync(new(Guid.NewGuid(), preflight.Id, candidate), default);
        var request = new WorkOrderReleaseCommandV1(Guid.NewGuid(), [root with { Occurrences = [new(id,digest,claim.CommandId)] }]);
        await release.ReleaseAsync(request, default);
        var site = new SimulatedSite();
        var service = new ProductionExecutionOwnerV1(h.Db, authority, ScopeFence(h), new("DEMO"), orders, release, resources, upstream, [site]);
        await service.ContextAsync(original.WorkOrderNo);
        var binding = site.Scopes[id];
        var time = now.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var measures = snapshot.Reservation.Shares.Select(s =>
            new ProductionMeterV1(s.Limit, s.Limit.Profile == "REL-OPERATION-OCCURRENCE-v1" ? "1" : s.Granted)).ToArray();
        var mapping = SiteMapping() with { Unit = binding.Unit, UnitRef = woSource.Source!.SourceCut.Population.Binding.Scope.PopulationUnit,
            Portions = [new("A", "0", "1"), new("B", "1", "2")] };
        site.Current = new(binding, new("MES_SITE", Guid.NewGuid(), "1", MaterialValuesV1.Digest(time)),
            new("MES_WO", binding.Reservation.Id, "1", binding.Reservation.InputDigest),
            new("MES_SITE", h.User, "1", MaterialValuesV1.Digest(h.User)), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "0", "2", "0", "START", "NONE", "0", "0", new(time, time, "UTC"), [], measures, [], []) { ScopeMapping = mapping };
        ProductionExecutionReceiptV1? prior = null;
        foreach (var action in new[] { "START", "REPORT", "COMPLETE" })
        {
            var value = site.Current!;
            site.Current = value with
            {
                Action = action, ExpectedRevision = prior?.Revision ?? "0",
                Mode = action == "REPORT" ? "INCREMENT" : "NONE",
                Good = action == "REPORT" ? "2" : "0", Parts = action == "REPORT" ? [new("0", "2", "GOOD")] : [],
                Source = value.Source with { Id = Guid.NewGuid(), Digest = MaterialValuesV1.Digest(new { time, action }) }
            };
            var intent = Assert.Single((await service.ContextAsync(original.WorkOrderNo)).Operations).Intent!;
            prior = await service.RecordAsync(new(Guid.NewGuid(), intent));
            var delivery = await service.WorkOrderDeliveryAsync(root.RootId, prior.OperationId,
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default);
            Assert.Equal("APPLIED", (await service.WorkOrderFacts.AdoptAsync(Bytes(delivery))).State);
        }
        var outputSource = await service.RunWorkOrder(false, (a, ct) => service.OutputSource(a, root.RootId, prior!.OperationId, ct), default);
        var active = await ActivateIpqcOutputPolicy(h, f, snapshot, operation, outputSource.Technical!.UnitRef!);
        var fence = ScopeFence(h);
        var participant = new IpqcParticipantV1(h.Db);
        var baseline = Baselines(h, f.Files);
        var quality = new QualityPolicyOwnerV1(h.Db, authority, fence, new("DEMO"), Specifications(h, f.Files),
            baseline, new(h.Db,authority,fence,baseline,new("DEMO")), Documents(h,f.Files),
            populationSources:[participant], familySources:[participant],
            evidenceSources:[participant,new IpqcSnapshotReaderV1(h.Db, authority, fence, new("DEMO"))],
            consumerResults:[participant]);
        var output = new FinalOutputOwnerV1(h.Db, service, [new IpqcOutputPolicyV1(h.Db, authority, fence, new("DEMO"), quality)]);
        var plan = await output.PrepareAsync(new(Guid.NewGuid(), root.RootId, prior!.OperationId));
        var final = (await output.DeclareAsync(new(Guid.NewGuid(), root.RootId, plan.OperationId,
            plan.Plan!.Digest, [new("A", "0", "1"), new("B", "1", "2")]))).Output;
        Assert.NotNull(final.Quality.Policy);
        Assert.Equal(QualityPolicyOwnerV1.IpqcReference("QA-POL", active.Reference), final.Quality.Policy.Policy);
        Assert.Equal(Bytes(final), Bytes(await output.ReadAsync(root.RootId, final.Id)));
        var ipqc = new IpqcOwnerV1(h.Db, authority, fence, new("DEMO"), service, quality, participant);
        var results = new List<Guid>();
        foreach (var key in new[] { new IpqcSourceKeyV1(root.RootId, "EXEC", site.Current.Generation, "2"),
            new IpqcSourceKeyV1(root.RootId, "OUTPUT", final.Id, "1") })
        {
            var resolve = new IpqcResolveV1(Guid.NewGuid(), key);
            var resolved = await ipqc.ResolveAsync(resolve);
            Assert.NotNull(resolved.PlanInstance);
            Assert.Equal("QAP-PLAN-INSTANCE-1", resolved.PlanInstance.Schema);
            Assert.Equal("QA-IPQC", resolved.PlanInstance.TaskOwner);
            Assert.Equal(resolved.Resolution.Policy!.Digest, resolved.PlanInstance.PolicyRef.Digest);
            Assert.Equal(resolved.Resolution.Plan!.Digest, resolved.PlanInstance.PlanRef.Digest);
            Assert.True(resolved.PlanInstance.Population.Complete);
            Assert.Equal("2", resolved.PlanInstance.Population.PopulationQuantity);
            Assert.False(Assert.Single(resolved.PlanInstance.Instructions).DecisionPresent);
            if (key.Kind == "EXEC")
                Assert.Equal(Bytes(resolved), Bytes(await ipqc.ResolveAsync(resolve)));
            var command = new IpqcBindV1(Guid.NewGuid(), key, resolve.OperationId, resolved.Digest);
            IpqcTaskV1 task;
            if (key.Kind == "EXEC")
            {
                var uses = await h.Db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM cp6_quality_policy_v1.effect_uses WHERE tenant_id={h.Tenant}
                    """).SingleAsync();
                fault.BeforeSlots = () => site.Visible = false;
                await Denied(() => ipqc.BindAsync(command), 404);
                site.Visible = true;
                Assert.Equal(1, fault.Attempts);
                Assert.True(await h.Db.Database.SqlQuery<bool>($"""
                    SELECT NOT EXISTS (SELECT FROM cp6_ipqc_v1.tasks WHERE tenant_id={h.Tenant})
                       AND NOT EXISTS (SELECT FROM cp6_ipqc_v1.slots WHERE tenant_id={h.Tenant})
                       AND NOT EXISTS (SELECT FROM cp6_ipqc_v1.commands WHERE tenant_id={h.Tenant} AND action='I05')
                       AND NOT EXISTS (SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                                       AND operation_id={command.OperationId})
                       AND (SELECT count(*) FROM cp6_quality_policy_v1.effect_uses WHERE tenant_id={h.Tenant})={uses}
                       AS "Value"
                    """).SingleAsync());
                fault.Abort = true;
                fault.Attempts = 0;
                task = await ipqc.BindAsync(command);
                Assert.Equal(2, fault.Attempts);
                Assert.Null(task.Source.Execution!.PreviousRevision);
                Assert.Equal("2", task.Source.Execution.Quantity.Value);
            }
            else
            {
                lost.Armed = true;
                Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", await Denied(() => ipqc.BindAsync(command), 503));
                Assert.False(lost.Armed);
                task = await ipqc.OriginalAsync(root.RootId, command.OperationId);
                var selected = Assert.Single(active.Original.Input.Bindings, b => b.DispatchId == snapshot.Source.DispatchId);
                Assert.Equal(Bytes(selected), Bytes(task.Population.Binding));
                Assert.Equal(selected.Specification, Assert.Single(task.Plan.Instructions).SpecificationRef);
                Assert.Equal(final.Quality.Policy.Plan, task.Plan.PlanRef);
                Assert.Equal(final.Quality.SourceKey, task.Source.Output!.SourceKey);
                Assert.Empty(task.Source.Output.ReceiptMappings);
                var alias = command with { OperationId = Guid.NewGuid(), Source = key with { SourceId = final.Quality.SourceKey } };
                Assert.Equal(task.Id, (await ipqc.BindAsync(alias)).Id);
            }
            Assert.Equal("OPEN", task.State);
            Assert.Equal(Bytes(resolved.PlanInstance), Bytes(task.Plan));
            Assert.Equal(2, task.Population.Members.Length);
            Assert.Equal(2, Assert.Single(task.Roster).Members.Length);
            Assert.Equal(2, task.Slots.Length);
            if (key.Kind == "EXEC")
            {
                Assert.Equal(Bytes(task), Bytes(await ipqc.BindAsync(command)));
                Assert.Equal(task.Id, (await ipqc.BindAsync(command with { OperationId = Guid.NewGuid() })).Id);
                Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", await Denied(() =>
                    ipqc.BindAsync(command with { ResolutionDigest = new string('0', 64) }), 409));
                Assert.Equal(Bytes(task), Bytes(await ipqc.ReadAsync(root.RootId, task.Id, "1")));
                Assert.Equal(Bytes(task), Bytes(await ipqc.OriginalAsync(root.RootId, command.OperationId)));
                Assert.Equal("RESOURCE_NOT_FOUND", await Denied(() => ipqc.ReadAsync(root.RootId, task.Id, "2"), 404));
                site.Visible = false;
                await Denied(() => ipqc.ReadAsync(root.RootId, task.Id, "1"), 404);
                await Denied(() => ipqc.OriginalAsync(root.RootId, command.OperationId), 404);
                site.Visible = true;
                Assert.Equal(Bytes(task), Bytes(await ipqc.OriginalAsync(root.RootId, command.OperationId)));
            }
            results.Add(task.Id);
        }
        Assert.Equal(2, results.Count);
        Assert.NotEqual(results[0], results[1]);
        var current = await quality.ReadAsync(active.Reference.Id, active.Reference.Version, null, default);
        Assert.Equal("SUSPENDED", (await PolicyStep(quality, current, "SUSPEND")).Original.State);
        Assert.Equal(Bytes(final), Bytes(await output.ReadAsync(root.RootId, final.Id)));
        Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_ipqc_v1.tasks WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Equal(4, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_ipqc_v1.slots WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    private sealed class IpqcTaskFault : DbCommandInterceptor
    {
        internal Action? BeforeSlots;
        internal bool Abort;
        internal int Attempts;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_ipqc_v1.slots")) return result;
            Attempts++;
            BeforeSlots?.Invoke();
            BeforeSlots = null;
            if (!Abort) return result;
            Abort = false;
            await using var abort = command.Connection!.CreateCommand();
            abort.Transaction = command.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001' USING MESSAGE='模拟任务写入重试'; END $$";
            await abort.ExecuteNonQueryAsync(ct);
            return result;
        }
    }

    private async Task<QualityPolicyViewV1> ActivateIpqcOutputPolicy(Harness h, ReservationFixture f, WorkOrderManufacturingSnapshotV1 snapshot,
        WorkOrderOperationOccurrenceV1 operation, UomProfileRefV1 unit)
    {
        var b = JsonSerializer.Deserialize<EngineeringBaselineOriginalV1>(snapshot.BaselineOriginal, EngineeringProductStoreV1.Json)!;
        var pin = Assert.Single(b.Check.Sources.Where(p => p.NativeSchema == "cp6_quality_specification_v1").DistinctBy(p => p.Reference));
        var doc = await Documents(h, f.Files).ReadAsync(operation.FrozenUse.Document.Id);
        var template = await Specifications(h, f.Files).ReadAsync(pin.Reference.Id);
        var reviewers = template.Votes.Where(v => v.Body.Approved).Select(v => v.Body.ActorId).Distinct().ToArray();
        var create = new QualitySpecificationCommandV1(Guid.NewGuid(), Guid.NewGuid(), "CREATE", null, "试制最终检验",
            template.Version.Body with { Name = "最终检验", Stage = "TRIAL_INSPECTION", Purposes = [snapshot.Source.Purpose] });
        var professional = new QualityFixture(f.Files, reviewers[0], reviewers[1], doc, create);
        var spec = await QualityApprove(h, professional);
        var scope = new QualityPolicyScopeV1(spec.Version.Body.Product, snapshot.Source.Site, "TRIAL_INSPECTION", "TRIAL_OUTPUT",
            snapshot.Source.Purpose, unit, "1", "2", f.Clock.Current, f.Scope.Until, null, doc.Reference,
            snapshot.Configuration, null, null);
        var binding = new QualityTechnicalBindingV1(scope, spec.Version.Reference, spec.ControlReference, snapshot.Source.Baseline,
            null, snapshot.Source.DispatchId, snapshot.Reservation.Authorization);
        var term = new QualityCharacteristicV1(spec.Version.Body.Requirements.Single().Id, "FULL_COUNT", doc.Reference, "ALL", [], null);
        var original = new QualitySourceOriginalV1(scope.Product, scope.Site, scope.Stage, scope.SourceKind, scope.Purpose,
            scope.From, scope.Until, [doc.Reference], doc.Reference, doc.Reference, "NONCONSUMPTIVE", [term], null, scope);
        var terms = await PublishedQualitySource(h, "QUALITY", "QAP-STANDARD-1", original);
        // 通用条目故意放在前面，专用条目必须凭本次派发和许可选出。
        var general = binding with { DispatchId = null, UseAuthorization = null };
        var input = new QualityPolicyInputV1("试制产出全检", "REQUIRED", [general, binding], terms, [term], null, null, null);
        var fixture = new PolicyFixture(professional, input, original, Policies(h, f.Files),
            Policies(DecisionActor(h, f.Signed.Snapshot!.PolicyActor!.Value), f.Files));
        var plan = await PolicyStep(fixture.Author, await PolicyApproved(fixture, "PLAN", input, verifyCreateReplay: false), "FREEZE");
        return await PolicyStep(fixture.Author, await PolicyApproved(fixture, "POLICY",
            input with { ProfessionalTerms = null, Characteristics = null, Plan = plan.Reference }, verifyCreateReplay: false), "ACTIVATE");
    }
}
