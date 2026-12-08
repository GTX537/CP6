using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Space;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static SpaceTargetDefinitionService SpaceTargets(Harness h) =>
        new(h.Db, LocationDraftAuthority(h), LocationDrafts(h));

    private static async Task<Guid[]> TargetSources(Harness h, Guid warehouse, int count = 1, Guid? knownSite = null)
    {
        var site = knownSite ?? (await LocationDrafts(h).ContextAsync(warehouse)).SiteRef.Id;
        var floor = new Space_Floor { SiteId = site, FloorCode = "SIMULATED", FloorName = "隔离验收楼层" };
        h.Db.Space_Floors.Add(floor);
        await h.Db.SaveChangesAsync();
        var rows = Enumerable.Range(1, count).Select(i => new Space_Location
            { Id = Guid.NewGuid(), FloorId = floor.Id, LocationCode = $"SIMULATED-S{i}", Version = 3 }).ToArray();
        h.Db.Space_Locations.AddRange(rows);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        return rows.Select(row => row.Id).ToArray();
    }

    private static SpaceTargetMappingV1 Planned(Guid source, string code) =>
        new(source, source, "CREATE", null, new(code, 1, null, null));

    private sealed class SpacePointerProbe : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public int Observed { get; private set; }

        private void Check(DbCommand command)
        {
            if (!Armed) return;
            Observed++;
            Assert.DoesNotMatch(@"(?i)(space[_.""]*\w*(publication|layout)|current[_]*publication|current[_]*layout)", command.CommandText);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return new(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return new(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_reuse_and_stop_expose_exact_original_anchor_and_preserve_control()
    {
        await using var h = await Seed();
        await GrantMaster(h);
        await EngineeringAction(h, "space-site", "query");
        var warehouse = new Warehouse { WarehouseCd = "LEGACY", WarehouseName = "隔离验收既有仓" };
        var site = new Space_Site { SiteCode = "S-LEGACY", SiteName = "隔离验收站点", WarehouseCd = warehouse.WarehouseCd };
        h.Db.Warehouses.Add(warehouse);
        h.Db.Space_Sites.Add(site);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var source = Assert.Single(await TargetSources(h, warehouse.Id, knownSite: site.Id));
        var location = new Location { WarehouseCd = warehouse.WarehouseCd, LocationCd = "OLD-L", CapacityQty = 15m,
            ReservedCapacityQty = 12.315m, IsBlocked = true, IsPickable = false };
        h.Db.Locations.Add(location);
        h.Db.WmsBins.Add(new WmsBin { Id = source, WarehouseCd = warehouse.WarehouseCd, LocationCode = "ORIGINAL-B", Version = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await EngineeringAction(h, "wms-location", "block");
        var local = Controls(h);
        var block = await local.BlockAsync(location.Id, (await local.ReadAsync(location.Id)).Etag, Block());

        var service = SpaceTargets(h);
        var target = Guid.NewGuid();
        var mapping = new SpaceTargetMappingV1(source, source, "REUSE_EXISTING", location.Id, null);
        var definition = await service.PublishAsync(warehouse.Id, target, new(Guid.NewGuid(), null, [source], [mapping]));
        var stop = await service.CheckAsync(warehouse.Id, target, new(Guid.NewGuid(), definition.Definition, "STOP", [source]));
        Assert.Equal("READY", stop.State);
        var stopEvidence = Assert.Single(stop.Members);
        Assert.Equal(source, stopEvidence.BinId);
        Assert.Equal("3", stopEvidence.BinVersion);
        Assert.True(stopEvidence.OperationalPredecessor!.IsBlocked);
        Assert.Equal(block.ControlRevision, stopEvidence.OperationalPredecessor.LocalControlRevision);
        Assert.Null(stopEvidence.OperationalPredecessor.BusinessRevision);
        Assert.False(stop.AdmissionGrant);

        var adopt = await service.CheckAsync(warehouse.Id, target, new(Guid.NewGuid(), definition.Definition, "ADOPT", [source]));
        var evidence = Assert.Single(adopt.Members);
        var decision = evidence.MappingDecision!;
        async Task<string> NativeSnapshot() => await h.Db.Database.SqlQuery<string>($"""
            SELECT to_jsonb(l)::text AS "Value" FROM public."T_Location" l
            WHERE "TenantId"={h.Tenant} AND "Id"={location.Id}
            """).SingleAsync();
        var before = await NativeSnapshot();
        var result = await LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.Location, "query", true,
            (access, ct) => LocationDrafts(h).EnlistSpaceAsync(access, decision.Id, decision, service, ct));
        Assert.Equal("REUSED_EXISTING", result.Effect);
        Assert.Equal(location.Id, result.LocationId);
        Assert.Equal(before, await NativeSnapshot());
        Assert.Equal("READY", (await service.CurrentPrecheckAsync(warehouse.Id, target, stop.OperationId)).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_create_enlists_real_shared_initializer_and_excludes_uncommitted_native_facts()
    {
        await using var h = await Seed();
        var setup = await LocationDraftSetup(h);
        var source = Assert.Single(await TargetSources(h, setup.Warehouse));
        var service = SpaceTargets(h);
        var target = Guid.NewGuid();
        var definition = await service.PublishAsync(setup.Warehouse, target,
            new(Guid.NewGuid(), null, [source], [Planned(source, "SHARED-INIT")]));
        var original = await service.CheckAsync(setup.Warehouse, target, new(Guid.NewGuid(), definition.Definition, "ADOPT", [source]));
        var member = Assert.Single(original.Members);
        var reference = member.MappingDecision!;
        var authority = LocationDraftAuthority(h);
        var decisions = (ILocationAdoptionDecisionsV1)service;
        var rollback = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => authority.ExecuteAsync<object?>(OperationsOwnerV1.Location, "query", true,
            async (access, ct) =>
            {
                await h.Db.Database.CurrentTransaction!.CreateSavepointAsync("source_probe", ct);
                await h.Db.Space_Locations.Where(row => row.Id == source).ExecuteUpdateAsync(
                    change => change.SetProperty(row => row.Version, row => row.Version + 1), ct);
                Assert.NotNull(await decisions.ReadOwnedAsync(access, reference, false, ct));
                Assert.Null(await decisions.ReadOwnedAsync(access, reference, true, ct));
                throw new OrderPriceCorrectionException("SIMULATED_OUTER_ROLLBACK", 409);
            }));
        Assert.Equal("SIMULATED_OUTER_ROLLBACK", rollback.Message);
        Assert.Equal("READY", (await service.CurrentPrecheckAsync(setup.Warehouse, target, original.OperationId)).State);

        var result = await authority.ExecuteAsync(OperationsOwnerV1.Location, "query", true,
            (access, ct) => LocationDrafts(h).EnlistSpaceAsync(access, reference.Id, reference, service, ct));
        var draft = await LocationDrafts(h).ReadAsync(setup.Warehouse, result.LocationId);
        Assert.Equal(member.OperationalLocationId, draft.Id);
        Assert.Equal(LocationDraftOwnerV1.Capability, member.InitializationCapability);
        Assert.Equal("SPACE_ADOPTION", draft.InitializationProvenance);
        Assert.Equal("QUARANTINED", draft.InitializationState);
        Assert.Equal("UNKNOWN", draft.CapacityKnowledge);
        Assert.Equal("STALE", (await service.CurrentPrecheckAsync(setup.Warehouse, target, original.OperationId)).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_rejects_subsets_and_ambiguous_mapping_without_creating_effects()
    {
        await using var h = await Seed();
        var setup = await LocationDraftSetup(h);
        var sources = await TargetSources(h, setup.Warehouse, 2);
        var service = SpaceTargets(h);
        var target = Guid.NewGuid();
        var definition = await service.PublishAsync(setup.Warehouse, target,
            new(Guid.NewGuid(), null, sources, [Planned(sources[0], "ZONE-A"), Planned(sources[0], "ZONE-B")]));
        var subset = await service.CheckAsync(setup.Warehouse, target,
            new(Guid.NewGuid(), definition.Definition, "ADOPT", [sources[0]]));
        var full = await service.CheckAsync(setup.Warehouse, target,
            new(Guid.NewGuid(), definition.Definition, "ADOPT", sources));
        foreach (var result in new[] { subset, full })
        {
            Assert.Equal("UNKNOWN", result.State);
            Assert.Null(result.CutDigest);
            Assert.Empty(result.Members);
        }
        Assert.Empty(await h.Db.Locations.ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_catalogue_works_without_any_source_publication_or_current_pointer()
    {
        var hooks = new SpacePointerProbe();
        await using var h = await Seed(hooks);
        var setup = await LocationDraftSetup(h);
        var source = Guid.NewGuid();
        var target = Guid.NewGuid();
        var service = SpaceTargets(h);
        hooks.Armed = true;
        var definition = await service.PublishAsync(setup.Warehouse, target,
            new(Guid.NewGuid(), null, [source], [Planned(source, "DIRECTORY")]));
        Assert.Equal(definition.Definition, Assert.Single(await service.ListAsync(setup.Warehouse)).Definition);
        Assert.Equal(source, Assert.Single((await service.ReadAsync(setup.Warehouse, target)).MemberIds));
        var result = await service.CheckAsync(setup.Warehouse, target, new(Guid.NewGuid(), definition.Definition, "ADOPT", [source]));
        Assert.Equal("UNKNOWN", result.State);
        Assert.Empty(result.Members);
        Assert.True(hooks.Observed > 0);

        var otherSource = Guid.NewGuid();
        var otherTarget = Guid.NewGuid();
        var otherMappings = new[] { Planned(otherSource, "OTHER-DIRECTORY") };
        var other = await service.PublishAsync(setup.Warehouse, otherTarget,
            new(Guid.NewGuid(), null, [otherSource], otherMappings));
        Assert.Equal(definition.Definition.Version, other.Definition.Version);
        var wrongTarget = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.PublishAsync(
            setup.Warehouse, otherTarget, new(Guid.NewGuid(), definition.Definition, [otherSource], otherMappings)));
        Assert.Equal((400, "SPACE_TARGET_INPUT_INVALID"), (wrongTarget.Status, wrongTarget.Message));
        Assert.Equal(other.Definition, (await service.ReadAsync(setup.Warehouse, otherTarget)).Definition);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_requires_explicit_legacy_site_binding_and_never_uses_same_code_alias()
    {
        await using var h = await Seed();
        await GrantMaster(h);
        await EngineeringAction(h, "space-site", "query");
        var legacy = await SeedMaster(h, locations: 1);
        var site = new Space_Site { SiteCode = legacy.code, SiteName = "隔离验收站点" };
        h.Db.Space_Sites.Add(site);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var source = Assert.Single(await TargetSources(h, legacy.warehouse, knownSite: site.Id));
        var service = SpaceTargets(h);
        var target = Guid.NewGuid();
        var mapping = new SpaceTargetMappingV1(source, source, "REUSE_EXISTING", legacy.location, null);
        var request = new SpaceTargetPublishV1(Guid.NewGuid(), null, [source], [mapping]);
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.PublishAsync(legacy.warehouse, target, request));
        Assert.Equal(404, hidden.Status);
        await h.Db.Space_Sites.Where(row => row.Id == site.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.WarehouseCd, legacy.code));
        var definition = await service.PublishAsync(legacy.warehouse, target, request);
        Assert.Equal(site.Id, definition.SiteId);
        var evidence = await service.CheckAsync(legacy.warehouse, target,
            new(Guid.NewGuid(), definition.Definition, "ADOPT", [source]));
        Assert.Equal("READY", evidence.State);
        Assert.Equal(legacy.location, Assert.Single(evidence.Members).OperationalLocationId);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_shared_initializer_locks_each_root_once_and_reacquires_after_savepoint_rollback()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var setup = await LocationDraftSetup(h);
        var sources = await TargetSources(h, setup.Warehouse, 2);
        var target = Guid.NewGuid();
        var service = SpaceTargets(h);
        var initialized = await LocationDrafts(h).CreateAsync(setup.Warehouse, setup.Command);
        var before = await LocationDrafts(h).ReadAsync(setup.Warehouse, initialized.LocationId);
        var reused = new SpaceTargetMappingV1(sources[0], sources[0], "REUSE_EXISTING", initialized.LocationId, null);
        var definition = await service.PublishAsync(setup.Warehouse, target,
            new(Guid.NewGuid(), null, sources, [reused, Planned(sources[1], "SIMULATED-ROOT-CREATE")]));
        var cut = await service.CheckAsync(setup.Warehouse, target, new(Guid.NewGuid(), definition.Definition, "ADOPT", sources));
        Assert.Equal("READY", cut.State);
        var oldMember = Assert.Single(cut.Members.Where(member => member.Mode == "REUSE_EXISTING"));
        var newMember = Assert.Single(cut.Members.Where(member => member.Mode == "CREATE"));
        Assert.Equal(before.Etag, oldMember.OperationalPredecessor!.LocationEtag);
        Assert.Equal(LocationDraftOwnerV1.Capability, newMember.InitializationCapability);

        var evidenceLocks = 0;
        var targetReceipts = 0;
        var siteModes = new List<string>();
        var hierarchyModes = new List<string>();
        hook.Before = command =>
        {
            var sql = command.CommandText;
            if (sql.Contains("LOCK TABLE public.\"Space_Floor\"", StringComparison.Ordinal)) evidenceLocks++;
            const string site = "LOCK TABLE public.\"Space_Site\",cp6_physical_site_identity_v1.heads,cp6_physical_site_identity_v1.versions IN ";
            if (sql.StartsWith(site, StringComparison.Ordinal)) siteModes.Add(sql[site.Length..].Trim());
            const string hierarchy = "LOCK TABLE cp6_location_hierarchy_v1.heads,cp6_location_hierarchy_v1.versions IN ";
            if (sql.StartsWith(hierarchy, StringComparison.Ordinal)) hierarchyModes.Add(sql[hierarchy.Length..].Trim());
            if (sql.Contains("pg_catalog.set_config", StringComparison.Ordinal)
                && command.Parameters.Cast<DbParameter>().Any(value => Equals(value.Value, "cp6.wms_space_target_v1_tenant")))
                targetReceipts++;
            return Task.CompletedTask;
        };
        var beforeRollback = (Site: 0, Hierarchy: 0);
        try
        {
            await LocationDraftAuthority(h).ExecuteAsync(OperationsOwnerV1.Location, "query", true, async (access, ct) =>
            {
                var transaction = h.Db.Database.CurrentTransaction!;
                Task<ILocationAdoptionDecisionsV1> Pin() =>
                    service.PinAdoptionOwnedAsync(access, setup.Warehouse, target, cut.OperationId, cut.CutDigest!, ct);
                await transaction.CreateSavepointAsync("wms_roots", ct);
                var discarded = await Pin();
                await Pin();
                Assert.Equal((1, 1), (evidenceLocks, targetReceipts));
                beforeRollback = (siteModes.Count, hierarchyModes.Count);
                await transaction.RollbackToSavepointAsync("wms_roots", ct);
                Assert.Null(await discarded.ReadOwnedAsync(access, oldMember.MappingDecision!, true, ct));
                await transaction.ReleaseSavepointAsync("wms_roots", ct);

                var plan = await Pin();
                var oldRef = oldMember.MappingDecision!;
                var newRef = newMember.MappingDecision!;
                var oldResult = await LocationDrafts(h).EnlistSpaceAsync(access, oldRef.Id, oldRef, plan, ct);
                var newResult = await LocationDrafts(h).EnlistSpaceAsync(access, newRef.Id, newRef, plan, ct);
                Assert.Equal("REUSED_EXISTING", oldResult.Effect);
                Assert.Equal("CREATED_QUARANTINED_DRAFT", newResult.Effect);
                Assert.Equal((2, 2), (evidenceLocks, targetReceipts));
                return newResult;
            });
        }
        finally
        {
            hook.Before = null;
        }

        var after = await LocationDrafts(h).ReadAsync(setup.Warehouse, initialized.LocationId);
        var created = await LocationDrafts(h).ReadAsync(setup.Warehouse, newMember.OperationalLocationId);
        Assert.Equal(before.Etag, after.Etag);
        Assert.Equal(before.BusinessRevision, after.BusinessRevision);
        Assert.Equal(before.ControlRevision, after.ControlRevision);
        Assert.Equal("SPACE_ADOPTION", created.InitializationProvenance);
        Assert.Equal("QUARANTINED", created.InitializationState);
        var afterRollback = (Site: siteModes.Count - beforeRollback.Site, Hierarchy: hierarchyModes.Count - beforeRollback.Hierarchy);
        var counts = $"保存点内锁定两次：Site={beforeRollback.Site}，层级={beforeRollback.Hierarchy}。"
            + $"回滚后锁定并执行 REUSE、CREATE 到提交：Site={afterRollback.Site}，层级={afterRollback.Hierarchy}。"
            + $"Site 模式：{string.Join(", ", siteModes)}。层级模式：{string.Join(", ", hierarchyModes)}。";
        output.WriteLine(counts);
        Assert.True(beforeRollback == (1, 1) && afterRollback == (1, 1), counts);
        Assert.All(siteModes, mode => Assert.Equal("SHARE MODE", mode));
        Assert.All(hierarchyModes, mode => Assert.Equal("SHARE ROW EXCLUSIVE MODE", mode));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_committed_cut_excludes_same_transaction_definition_and_precheck()
    {
        await using var h = await Seed();
        var setup = await LocationDraftSetup(h);
        var source = Assert.Single(await TargetSources(h, setup.Warehouse));
        var target = Guid.NewGuid();
        var service = SpaceTargets(h);
        var definition = await service.PublishAsync(setup.Warehouse, target,
            new(Guid.NewGuid(), null, [source], [Planned(source, "SIMULATED-COMMITTED-CUT")]));
        var cut = await service.CheckAsync(setup.Warehouse, target,
            new(Guid.NewGuid(), definition.Definition, "ADOPT", [source]));
        Assert.Equal("READY", cut.State);
        var stagedOperation = Guid.NewGuid();
        var authority = LocationDraftAuthority(h);

        var rolledBack = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => authority.ExecuteAsync<object?>(
            OperationsOwnerV1.Location, "query", true, async (access, ct) =>
            {
                var store = new SpaceTargetDefinitionStoreV1(h.Db);
                var staged = await store.Append(Guid.NewGuid(), 2,
                    new(setup.Warehouse, definition.Site, target, definition.Definition, [source], definition.Mappings), ct);
                await store.Store(cut with { OperationId = stagedOperation, Definition = staged.Definition }, ct);
                Assert.Equal(definition.Definition, (await store.Definition(target, null, ct))!.Definition);
                Assert.Null(await store.Precheck(stagedOperation, null, ct));

                await using var observer = new NpgsqlConnection(h.Db.Database.GetConnectionString());
                await observer.OpenAsync(ct);
                await using var observed = new NpgsqlCommand("""
                    SELECT count(*) FROM cp6_wms_space_target_v1.definitions
                    WHERE tenant_id=@tenant AND target_id=@target AND revision=2
                    """, observer);
                observed.Parameters.AddWithValue("tenant", h.Tenant);
                observed.Parameters.AddWithValue("target", target);
                Assert.Equal(0L, Assert.IsType<long>(await observed.ExecuteScalarAsync(ct)));

                var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    service.PinAdoptionOwnedAsync(access, setup.Warehouse, target, stagedOperation, cut.CutDigest!, ct));
                Assert.Equal(404, hidden.Status);
                throw new OrderPriceCorrectionException("SIMULATED_OUTER_ROLLBACK", 409);
            }));
        Assert.Equal("SIMULATED_OUTER_ROLLBACK", rolledBack.Message);
        Assert.Equal("READY", (await service.CurrentPrecheckAsync(setup.Warehouse, target, cut.OperationId)).State);

        var added = Guid.NewGuid();
        var next = await service.PublishAsync(setup.Warehouse, target,
            new(Guid.NewGuid(), definition.Definition, [source, added], [Planned(source, "SIMULATED-COMMITTED-CUT")]));
        Assert.Equal(definition.Definition, next.Predecessor);
        var former = await service.CurrentPrecheckAsync(setup.Warehouse, target, cut.OperationId);
        Assert.Equal("STALE", former.State);
        Assert.Equal(cut.CutDigest, former.CutDigest);
    }

    [CurrentPermissionPostgresFact]
    public async Task LocationDraft_manual_creation_keeps_site_and_hierarchy_lock_requests()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var setup = await LocationDraftSetup(h);
        var siteLocks = 0;
        var hierarchyModes = new List<string>();
        hook.Before = command =>
        {
            var sql = command.CommandText;
            if (sql.Contains("LOCK TABLE public.\"Space_Site\"", StringComparison.Ordinal)) siteLocks++;
            const string hierarchy = "LOCK TABLE cp6_location_hierarchy_v1.heads,cp6_location_hierarchy_v1.versions IN ";
            if (sql.StartsWith(hierarchy, StringComparison.Ordinal)) hierarchyModes.Add(sql[hierarchy.Length..].Trim());
            return Task.CompletedTask;
        };
        try
        {
            await LocationDrafts(h).CreateAsync(setup.Warehouse, setup.Command);
        }
        finally
        {
            hook.Before = null;
        }
        output.WriteLine($"旧手工路径 Site={siteLocks}，层级模式：{string.Join(", ", hierarchyModes)}。");
        Assert.Equal(4, siteLocks);
        Assert.Equal(new[] { "SHARE ROW EXCLUSIVE MODE", "SHARE MODE" }, hierarchyModes);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_pins_ordered_complete_plan_for_one_outer_commit_and_rolls_back_second_member_failure()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var setup = await LocationDraftSetup(h);
        var sources = await TargetSources(h, setup.Warehouse, 2);
        var service = SpaceTargets(h);
        var target = Guid.NewGuid();
        var mappings = new SpaceTargetMappingV1[]
        {
            Planned(sources[1], "PLANNED-PARENT"),
            new(sources[0], sources[0], "CREATE", null, new("PLANNED-CHILD", 2, null, null)
                { ParentSourceLocationId = sources[1] })
        };
        var definition = await service.PublishAsync(setup.Warehouse, target, new(Guid.NewGuid(), null, sources, mappings));
        var check = new SpaceTargetPrecheckCommandV1(Guid.NewGuid(), definition.Definition, "ADOPT", sources);
        var precheck = await service.CheckAsync(setup.Warehouse, target, check);
        var again = await service.CheckAsync(setup.Warehouse, target,
            check with { OperationId = Guid.NewGuid(), MemberIds = sources.Reverse().ToArray() });
        Assert.Equal("READY", precheck.State);
        Assert.Equal(precheck.CutDigest, again.CutDigest);
        Assert.Equal(precheck.Members.Select(m => m.MappingDecision), again.Members.Select(m => m.MappingDecision));
        Assert.Equal(new[] { sources[1], sources[0] }, precheck.Members.Select(m => m.SourceLocationId));

        async Task<LocationAdoptionResultV1> Batch(bool conflict) => await LocationDraftAuthority(h).ExecuteAsync(
            OperationsOwnerV1.Location, "query", true, async (access, ct) =>
            {
                var transaction = h.Db.Database.CurrentTransaction!;
                var first = precheck.Members[0].MappingDecision!;
                await transaction.CreateSavepointAsync("wms_target_pin", ct);
                var discarded = await service.PinAdoptionOwnedAsync(access, setup.Warehouse, target,
                    precheck.OperationId, precheck.CutDigest!, ct);
                await transaction.RollbackToSavepointAsync("wms_target_pin", ct);
                Assert.Null(await discarded.ReadOwnedAsync(access, first, true, ct));
                await transaction.ReleaseSavepointAsync("wms_target_pin", ct);

                var pin = await service.PinAdoptionOwnedAsync(access, setup.Warehouse, target,
                    precheck.OperationId, precheck.CutDigest!, ct);
                await LocationDrafts(h).EnlistSpaceAsync(access, first.Id, first, pin, ct);
                if (conflict)
                {
                    hook.Before = command => command.CommandText.Contains("INSERT INTO cp6_location_draft_v1.locations")
                        ? throw new OrderPriceCorrectionException("SIMULATED_SECOND_DRAFT_WRITE_REJECTED", 409)
                        : Task.CompletedTask;
                }
                var second = precheck.Members[1].MappingDecision!;
                try { return await LocationDrafts(h).EnlistSpaceAsync(access, second.Id, second, pin, ct); }
                finally { hook.Before = null; }
            });

        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Batch(conflict: true));
        Assert.True(rejected.Message == "SIMULATED_SECOND_DRAFT_WRITE_REJECTED", rejected.ToString());
        Assert.Empty(await LocationDrafts(h).ListAsync(setup.Warehouse));
        Assert.False(await h.Db.Locations.IgnoreQueryFilters().AnyAsync(l => l.TenantId == h.Tenant));
        var result = await Batch(conflict: false);
        var child = await LocationDrafts(h).ReadAsync(setup.Warehouse, result.LocationId);
        Assert.Equal(precheck.Members[0].OperationalLocationId, child.ParentId);
        Assert.Equal("QUARANTINED", child.InitializationState);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_replays_same_original_after_40001_and_lost_commit_response()
    {
        var fault = new CommitFault();
        var hook = new StartWriteHook();
        await using var h = await Seed(fault, hook);
        var setup = await LocationDraftSetup(h);
        var source = Assert.Single(await TargetSources(h, setup.Warehouse));
        var service = SpaceTargets(h);
        var target = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var request = new SpaceTargetPublishV1(operation, null, [source], [Planned(source, "ORIGINAL")]);
        var attempts = 0;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_wms_space_target_v1.definitions")) return;
            if (++attempts == 1)
            {
                await using var fail = new NpgsqlCommand("DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                    (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
                await fail.ExecuteNonQueryAsync();
            }
            fault.Armed = true;
        };
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.PublishAsync(setup.Warehouse, target, request));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", error.Message);
        Assert.Equal(2, attempts);
        hook.Before = null;
        var original = await service.OperationAsync(setup.Warehouse, operation);
        var replay = await service.PublishAsync(setup.Warehouse, target, request);
        Assert.Equal(JsonSerializer.Serialize(original.Definition), JsonSerializer.Serialize(replay));
        Assert.Equal("1", replay.Definition.Version);
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.PublishAsync(setup.Warehouse, target, request with { Mappings = [Planned(source, "ALTERED")] }));
        Assert.Equal(409, conflict.Status);
    }
}
