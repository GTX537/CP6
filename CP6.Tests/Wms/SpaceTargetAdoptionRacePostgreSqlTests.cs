using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Space;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1050_partition_must_be_approved_and_disjoint_including_runtime_dependencies()
    {
        await using var h = await Seed();
        var setup = await LocationDraftSetup(h);
        var w = setup.Warehouse;
        var locations = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var command = setup.Command with { OperationId = Guid.NewGuid(), LocationCode = "PLAN-" + i,
                ExpectedHierarchyRevision = (i + 1).ToString() };
            locations.Add((await LocationDrafts(h).CreateAsync(w, command)).LocationId);
        }
        var ids = await TargetSources(h, w, 4);
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var service = Adoptions(h, source);
        var publication = Guid.NewGuid();
        var partition = new EngineeringSourceRefV1("SPACE-PUB-01", Guid.NewGuid(), "1", new string('1', 64));
        var accepted = new List<SpaceAdoptionViewV1>();
        for (var i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            var p = await DirectoryPlan(h, w, [id], [new(id, id, "REUSE_EXISTING", locations[i], null)]);
            var pub = Publication(p) with { SourceId = publication, PublicationRef = "SIMULATED-SHARED",
                Dependencies = [i == 1 ? "RUNTIME-0" : "RUNTIME-" + i], Partition = i == 2 ? null : partition };
            accepted.Add(await service.ReceiveAsync(w, Delivery(source, pub, p.Cut.OperationId)));
        }
        Assert.Equal("APPLIED", (await service.CommandAsync(w, AdoptionCommand(accepted[0]))).State);
        foreach (var i in new[] { 1, 2 })
            await AssertUnregisteredOverlap(service, w, AdoptionCommand(accepted[i]));
        Assert.Equal("APPLIED", (await service.CommandAsync(w, AdoptionCommand(accepted[3]))).State);
        Assert.Equal("SEALED_NO_EFFECT", (await service.CommandAsync(w, AdoptionCommand(
            await service.PrecheckAsync(w, accepted[2].Plan.CanonicalId), abandon: true))).State);
        Assert.Equal(2, await h.Db.WmsBins.CountAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_protection_unknown_and_delayed_guard_use_the_same_prepare_key()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var w = p.Cut.WarehouseId;
        var source = new SimulatedSpacePublisher { Lost = true };
        var service = Adoptions(h, source);
        var v = await service.ReceiveAsync(w, Delivery(source, Publication(p), p.Cut.OperationId));
        var waiting = await service.CommandAsync(w, AdoptionCommand(v));
        var request = Assert.Single(source.Guards).Key;
        source.Lost = false;
        var recovered = await Adoptions(h, source).CommandAsync(w, AdoptionCommand(waiting));
        Assert.Equal("APPLIED", recovered.State);
        Assert.Equal(request, Assert.Single(source.Guards).Key);
        Assert.Equal(source.Calls[0], source.Calls[1]);
        Assert.Equal(2, recovered.Receipt!.WriteSet.Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_two_actors_distinct_prechecks_converge_during_prepare_and_keep_one_parent_child_result()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        await using var second = await SecondDefinitionAuthor(h);
        var source = new SimulatedSpacePublisher();
        var w = p.Cut.WarehouseId;
        var one = Adoptions(h, source);
        var two = Adoptions(second, source);
        var pub = Publication(p);
        var check = await SpaceTargets(second).CheckAsync(w, p.Cut.TargetId,
            new(Guid.NewGuid(), p.Cut.Definition, "ADOPT", pub.Members));
        var d = Delivery(source, pub, p.Cut.OperationId);
        var left = await one.ReceiveAsync(w, d);
        var right = await two.ReceiveAsync(w, d with { OperationId = Guid.NewGuid(), PrecheckId = check.OperationId, Alias = "SIMULATED-B" });
        Assert.Equal(left.Plan.SemanticDigest, right.Plan.SemanticDigest);
        var other = AdoptionCommand(right);
        source.BeforeReply = async () =>
        {
            Assert.Null(h.Db.Database.CurrentTransaction);
            Assert.Equal("PREPARING", (await two.CommandAsync(w, other)).State);
            await NoDirectoryEffects(second);
        };
        var applied = await one.CommandAsync(w, AdoptionCommand(left));
        var same = await two.OperationAsync(w, other.OperationId);
        Assert.Equal(Encode(applied.Receipt), Encode(same.Receipt));
        Assert.Equal(2, same.Receipt!.WriteSet.Length);
        Assert.Single(source.Calls);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => one.OperationAsync(w, other.OperationId))).Status);
        await RevokeTransferAction(h, "wms-warehouse", "space-adopt");
        Assert.Equal(Encode(applied.Receipt), Encode((await one.CommandAsync(w, applied.Command!)).Receipt));
        await RevokeTransferAction(h, "wms-location", "query");
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => one.CommandAsync(w, applied.Command!))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_R1_late_protection_after_seal_before_release_returns_original_without_writes()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        await using var second = await SecondDefinitionAuthor(h);
        var source = new SimulatedSpacePublisher();
        var w = p.Cut.WarehouseId;
        var one = Adoptions(h, source);
        var two = Adoptions(second, source);
        var received = await one.ReceiveAsync(w, Delivery(source, Publication(p), p.Cut.OperationId));
        var first = AdoptionCommand(received);
        SpaceAdoptionViewV1? sealedView = null;
        async Task<int> CountOriginals() => await second.Db.Database.SqlQuery<int>($"""
            SELECT ((SELECT count(*) FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}) +
                    (SELECT count(*) FROM cp6_wms_adoption_v1.decisions WHERE tenant_id={h.Tenant}) +
                    (SELECT count(*) FROM cp6_wms_adoption_v1.mappings WHERE tenant_id={h.Tenant}))::int AS "Value"
            """).SingleAsync();
        var before = 0;
        source.BeforeReply = async () =>
        {
            source.BeforeReply = null;
            var waiting = await two.PrecheckAsync(w, first.CanonicalId);
            sealedView = await two.CommandAsync(w, AdoptionCommand(waiting, abandon: true));
            Assert.Equal("RELEASE_PENDING", sealedView.PostCommit);
            before = await CountOriginals();
        };
        var late = await one.CommandAsync(w, first);
        Assert.Single(source.Guards);
        Assert.Empty(source.Closed);
        Assert.Equal("SEALED_NO_EFFECT", late.State);
        Assert.Equal("RELEASE_PENDING", late.PostCommit);
        Assert.Equal(first, late.Command);
        Assert.Equal(sealedView!.Closure, late.Closure);
        Assert.Null(late.Receipt);
        Assert.Equal(Encode(late), Encode(await one.OperationAsync(w, first.OperationId)));
        Assert.Equal(Encode(late), Encode(await one.CommandAsync(w, first)));
        if (Environment.GetEnvironmentVariable("CP6_WP1050_SAMPLE") is { } folder && Path.IsPathFullyQualified(folder))
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "late-preview.json"),
                JsonSerializer.SerializeToUtf8Bytes(new { code = 0, data = received }, JsonSerializerOptions.Web));
            await File.WriteAllBytesAsync(Path.Combine(folder, "late-result.json"),
                JsonSerializer.SerializeToUtf8Bytes(new { code = 0, data = late }, JsonSerializerOptions.Web));
        }
        Assert.Single(source.Calls);
        Assert.Equal(before, await CountOriginals());
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_wms_adoption_v1.mappings WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
        await NoDirectoryEffects(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_R1_registered_step_rejection_requires_lookup_and_pre_registration_stale_is_distinct()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var w = p.Cut.WarehouseId;
        var service = Adoptions(h, source);
        var received = await service.ReceiveAsync(w, Delivery(source, Publication(p), p.Cut.OperationId));
        var first = AdoptionCommand(received);
        source.BeforeReply = () => throw SpaceAdoptionWireV1.StaleAction();
        var after = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CommandAsync(w, first));
        Assert.Equal((409, "SPACE_ADOPTION_LOOKUP_REQUIRED"), (after.Status, after.Message));
        Assert.Equal(first, (await service.OperationAsync(w, first.OperationId)).Command);
        var stale = AdoptionCommand(received, abandon: true);
        var before = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CommandAsync(w, stale));
        Assert.Equal((412, "RECOVERY_VERSION_STALE"), (before.Status, before.Message));
        var rejection = await service.ResolveAsync(w, stale, new(stale.CanonicalId, stale.OperationId, stale.Etag));
        Assert.Equal("REJECTED_BEFORE_REGISTRATION", rejection.Registration);
        Assert.Equal(before.Message, rejection.Reason);
        Assert.Equal(stale, rejection.Command);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => service.OperationAsync(w, stale.OperationId))).Status);
        Assert.Single(source.Calls);
        await NoDirectoryEffects(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_seal_wins_while_first_prepare_is_in_flight_release_marks_tombstone_before_delivery()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var w = p.Cut.WarehouseId;
        var service = Adoptions(h, source);
        var v = await service.ReceiveAsync(w, Delivery(source, Publication(p), p.Cut.OperationId));
        source.BeforeReply = async () =>
        {
            source.BeforeReply = null;
            var pending = await service.PrecheckAsync(w, v.Plan.CanonicalId);
            var closed = await service.CommandAsync(w, AdoptionCommand(pending, true));
            Assert.Equal("RELEASE_PENDING", closed.PostCommit);
            Assert.Equal("RELEASED", (await service.CommandAsync(w, AdoptionCommand(closed))).PostCommit);
        };
        var late = await service.CommandAsync(w, AdoptionCommand(v));
        Assert.Equal("SEALED_NO_EFFECT", late.State);
        Assert.Empty(source.Guards);
        Assert.Single(source.Closed);
        await NoDirectoryEffects(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1050_legacy_partial_and_long_code_remain_visible_without_replay_or_quantity_change()
    {
        await using var h = await Seed();
        await GrantMaster(h);
        await EngineeringAction(h, "space-site", "query");
        var warehouse = new Warehouse { WarehouseCd = "OLD", WarehouseName = "模拟旧仓" };
        var site = new Space_Site { SiteCode = "OLD", SiteName = "模拟旧站点", WarehouseCd = "OLD" };
        h.Db.Warehouses.Add(warehouse);
        h.Db.Space_Sites.Add(site);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var ids = await TargetSources(h, warehouse.Id, 2, site.Id);
        var longCode = new string('S', 31);
        await h.Db.Space_Locations.Where(s => s.Id == ids[0]).ExecuteUpdateAsync(s => s.SetProperty(x => x.LocationCode, longCode));
        var locations = ids.Select((_, index) => new Location { WarehouseCd = "OLD", LocationCd = "OLD-" + index,
            CapacityQty = 15m, ReservedCapacityQty = 12.315m, IsBlocked = true, IsPickable = false }).ToArray();
        h.Db.Locations.AddRange(locations);
        h.Db.WmsBins.Add(new WmsBin { Id = ids[0], WarehouseCd = "OLD", LocationCode = longCode, Version = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var p = await DirectoryPlan(h, warehouse.Id, ids, ids.Select((x, i) =>
            new SpaceTargetMappingV1(x, x, "REUSE_EXISTING", locations[i].Id, null)).ToArray());
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var service = Adoptions(h, source);
        var view = await service.ReceiveAsync(warehouse.Id, Delivery(source, Publication(p), p.Cut.OperationId));
        Assert.Equal("PARTIAL_LEGACY", view.Check);
        Assert.Null(view.Next);
        Assert.Null(view.Receipt);
        Assert.Contains(view.Plan.Members, x => x.Code == longCode && x.Change == "LEGACY");
        Assert.Single(await h.Db.WmsBins.AsNoTracking().ToArrayAsync());
        Assert.All(await h.Db.Locations.AsNoTracking().ToArrayAsync(), l =>
        {
            Assert.Equal(12.315m, l.ReservedCapacityQty);
            Assert.True(l.IsBlocked && !l.IsPickable);
        });
        Assert.Empty(source.Calls);
    }
}
