using CP6.Core.Services.Erp;
using CP6.Core.Services.Space;
using System.Net;
using Npgsql;
using CP6.Entity.DTOs.Space;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_draft_successor_is_not_committed_at_any_savepoint()
    {
        await using var h = await Seed();
        var (_, _, prior) = await RegisteredRack(h);
        var site = prior.Site.Id;
        var id = prior.SourceLocationId;
        var directory = Identities(h);
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => LocationDraftAuthority(h).ExecuteAsync<int>(
            CP6.Core.Services.Integration.OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await h.Db.Database.ExecuteSqlRawAsync("""
                    LOCK TABLE public."Space_Site", public."Space_Floor" IN SHARE MODE;
                    LOCK TABLE public."Space_Location" IN SHARE ROW EXCLUSIVE MODE
                    """, ct);
                await tx.CreateSavepointAsync("before_edit", ct);
                var edit = await SpaceSourceIdentityService.CaptureDraftAsync(h.Db, prior.FloorId, [id], ct);
                await tx.CreateSavepointAsync("editing", ct);
                await h.Db.Space_Locations.Where(x => x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.AbsX, 67), ct);
                await SpaceSourceIdentityService.RecordDraftSuccessorsAsync(h.Db, edit!, h.User, ct);
                Assert.Null(await directory.ReadCommittedAsync(access, site, id, 8, ct));
                await tx.ReleaseSavepointAsync("editing", ct);
                Assert.Null(await directory.ReadCommittedAsync(access, site, id, 8, ct));
                await tx.RollbackToSavepointAsync("before_edit", ct);
                Assert.Null(await directory.ReadCommittedAsync(access, site, id, 8, ct));
                Assert.Equal(prior, await directory.ReadCommittedAsync(access, site, id, 7, ct));
                throw new InvalidOperationException("模拟外层回滚");
            }, default));
        Assert.Equal("模拟外层回滚", rejected.Message);
        Assert.Equal(prior, await directory.RevisionAsync(site, id, "7"));
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => directory.RevisionAsync(site, id, "8"))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_legacy_rebuild_rejects_history_and_real_frozen_root()
    {
        await using var h = await SpaceCodeSeed();
        await GrantSpaceDesignActions(h, "model:read", "model:publish");
        await EngineeringAction(h, "space-site", "query");
        var site = await h.Db.Space_Sites.AsNoTracking().SingleAsync();
        var floor = await h.Db.Space_Floors.AsNoTracking().SingleAsync();
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (version, _, _) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site.Id);
        var codes = new CodeEngineService(h.Db, (await MappingAdmin(h)).Authority, PrivacySession(h), default);
        var id = await h.Db.Space_Locations.Where(l => l.Col == 1).Select(l => l.Id).SingleAsync();
        await h.Db.Space_Locations.Where(l => l.Id == id).ExecuteUpdateAsync(x => x.SetProperty(l => l.Version, 1L));
        var before = await SpaceCodes(h);
        var stock = await PalletStockRows(h);
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => codes.GenerateAsync(floor.Id, "rebuild", null));
        Assert.Equal("SPACE_LOCATION_REFERENCED", denied.Message);
        Assert.Equal(before, await SpaceCodes(h));
        var ready = await ReadyInput(h, space, site.Id, version.Id);
        await Freezer(h).FreezeAsync(ready);
        var frozen = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => codes.GenerateAsync(floor.Id, "fill-empty", null));
        Assert.Equal((409, "SOURCE_VERSION_FROZEN"), (frozen.Status, frozen.Message));
        Assert.Equal(before, await SpaceCodes(h));
        Assert.Equal(stock, await PalletStockRows(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_registered_edit_lost_commit_ack_stays_one_revision()
    {
        var fault = new CommitFault();
        var hook = new StartWriteHook();
        await using var h = await Seed(fault, hook);
        var (master, rack, prior) = await RegisteredRack(h);
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), prior.Site.Id);
        hook.Before = command =>
        {
            if (command.CommandText.Contains("INSERT INTO cp6_space_source_v1.observations")) fault.Armed = true;
            return Task.CompletedTask;
        };
        rack.X = 89;
        var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            master.UpdateRackAsync(rack.Id!.Value, rack, "模拟确认丢失"));
        Assert.Equal("SPACE_TOPOLOGY_OUTCOME_UNKNOWN", unknown.Message);
        hook.Before = null;
        var operation = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT operation_id AS "Value" FROM cp6_space_source_v1.observations
            WHERE tenant_id={h.Tenant} AND site_id={prior.Site.Id} AND source_id={prior.SourceLocationId} AND source_revision=8
            """).SingleAsync();
        var result = await Identities(h).OriginalAsync(prior.Site.Id, prior.SourceLocationId, operation);
        Assert.Equal(prior.ItemDigest, result.PreviousDigest);
        Assert.Equal(result, await Identities(h).RevisionAsync(prior.Site.Id, prior.SourceLocationId, "8"));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_same_predecessor_two_editors_allow_one_and_block_legacy_delete()
    {
        await using var h = await Seed();
        var (master, rack, before) = await RegisteredRack(h);
        var connection = h.Db.Database.GetConnectionString()!;
        await using var space = SpaceDesignContext(connection, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), before.Site.Id);
        await using var host = await AuthenticationApiProcess.Start(connection);
        var actor = await Login(host, h);
        var other = Assert.Single(await master.ListRacksAsync(rack.ZoneId));
        async Task<HttpStatusCode> Edit(RackDto command, int x)
        {
            command.X = x;
            using var result = await host.Send(OperationsRequest(actor, HttpMethod.Put, $"api/space/rack/{rack.Id:D}", command));
            return result.StatusCode;
        }
        var results = await Task.WhenAll(Edit(rack, 11), Edit(other, 23));
        Assert.Single(results, x => x == HttpStatusCode.OK);
        Assert.Single(results, x => x == HttpStatusCode.Conflict);
        var after = await Identities(h).RevisionAsync(before.Site.Id, before.SourceLocationId, "8");
        Assert.Equal(before.ItemDigest, after.PreviousDigest);
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => master.DeleteRackAsync(rack.Id!.Value));
        Assert.Equal("SPACE_LOCATION_REFERENCED", denied.Message);
        Assert.Equal(2, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_space_source_v1.observations
            WHERE tenant_id={h.Tenant} AND source_id={before.SourceLocationId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_second_location_failure_rolls_back_and_40001_restarts_whole_edit()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var (master, rack, first) = await RegisteredRack(h);
        var id = Guid.NewGuid();
        h.Db.Space_Locations.Add(new() { Id = id, FloorId = first.FloorId, RackId = rack.Id, Placed = true,
            Col = 2, Level = 1, Depth = 1, AbsX = 150, AbsY = 50, AbsZ = 50 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var directory = Identities(h);
        var second = (await directory.ListAsync(first.Site.Id)).Items.Single(x => x.SourceLocationId == id);
        await directory.RecordAsync(new(Guid.NewGuid(), h.Tenant, first.Site.Id, id, first.FloorId, second.NativeEtag,
            second.ItemDigest, "SIMULATED/second", "1", "1", null, null, null));
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), first.Site.Id);
        rack.X = 100;
        var writes = 0;
        var retry = false;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_space_source_v1.observations") || ++writes != 2) return;
            if (!retry) throw new InvalidOperationException("模拟第二项登记失败");
            await using var failure = new NpgsqlCommand("DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$",
                (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
            await failure.ExecuteNonQueryAsync();
        };
        Task Edit() => master.UpdateRackAsync(rack.Id!.Value, rack, "模拟编辑");
        await Assert.ThrowsAsync<InvalidOperationException>(Edit);
        Assert.Equal(2, writes);
        Assert.Equal(0, Assert.Single(await master.ListRacksAsync(rack.ZoneId)).X);
        Assert.Equal(new[] { "1", "7" }, (await directory.ListAsync(first.Site.Id)).Items.Select(x => x.SourceLocationRevision).Order());
        writes = 0;
        retry = true;
        await Edit();
        Assert.Equal(4, writes);
        Assert.Equal(new[] { "2", "8" }, (await directory.ListAsync(first.Site.Id)).Items.Select(x => x.SourceLocationRevision).Order());
    }

    private static async Task<(SpaceMasterService Master, RackDto Rack, SpaceSourceItemV1 Source)> RegisteredRack(
        Harness h, string revision = "7", bool published = false, Action<SceneService>? scene = null, bool register = true)
    {
        var (site, _, id, original) = await SourceOriginal(h, revision);
        await EngineeringAction(h, "space-floor", "edit");
        var iam = (await MappingAdmin(h)).Authority;
        var zone = Guid.NewGuid();
        var rack = Guid.NewGuid();
        h.Db.Space_Zones.Add(new() { Id = zone, FloorId = original.FloorId, ZoneCode = "Z", ZoneName = "模拟分区" });
        h.Db.Space_Racks.Add(new() { Id = rack, ZoneId = zone, FloorId = original.FloorId, RackCode = "R",
            Cols = 2, Levels = 1, DepthCount = 1, CellW = 100, CellH = 100, CellD = 100 });
        var location = await h.Db.Space_Locations.SingleAsync(x => x.Id == id);
        location.RackId = rack;
        if (published) location.Status = 1;
        location.Placed = true;
        location.Col = location.Level = location.Depth = 1;
        location.AbsX = location.AbsY = location.AbsZ = 50;
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var directory = Identities(h);
        var row = Assert.Single((await directory.ListAsync(site)).Items);
        var registered = register ? await directory.RecordAsync(original with { NativeEtag = row.NativeEtag, ItemDigest = row.ItemDigest }) : row;
        var master = new SpaceMasterService(h.Db, new LocationGeometryService(h.Db),
            (ILocationPublishService)null!, iam, PrivacySession(h), default);
        scene?.Invoke(new SceneService(h.Db, new LocationGeometryService(h.Db), null!,
            new SceneGeometryAuthorityV1(h.Db, iam, PrivacySession(h))));
        return (master, Assert.Single(await master.ListRacksAsync(zone)), registered);
    }

    [TenantManagementPostgresTheory]
    [InlineData("7")]
    [InlineData("9223372036854775807")]
    public async Task SpaceMasterProposal_registered_drag_uses_exact_revision_or_rolls_back(string revision)
    {
        await using var h = await Seed();
        var (master, rack, before) = await RegisteredRack(h, revision);
        var site = before.Site.Id;
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (draft, _, _) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        var service = Identities(h);
        var source = before.SourceLocationId;
        rack.X = 10;
        Task Move() => master.UpdateRackAsync(rack.Id!.Value, rack, "模拟编辑");
        if (revision == "7")
        {
            await Move();
            var after = await service.RevisionAsync(site, source, "8");
            Assert.Equal(("7", before.ItemDigest), (after.PreviousRevision, after.PreviousDigest));
            Assert.NotEqual(before.ItemDigest, after.ItemDigest);
            Assert.Equal(after, Assert.Single((await service.ListAsync(site)).Items));
            Assert.Equal("STALE", (await service.RevisionAsync(site, source, revision)).MappingState);
            Assert.False(after.PublicationEligible);
            Assert.Null(after.Mapping);
            var unchanged = Assert.Single(await master.ListRacksAsync(rack.ZoneId));
            await master.UpdateRackAsync(rack.Id!.Value, unchanged, "模拟原位保存");
            Assert.Equal("8", Assert.Single((await service.ListAsync(site)).Items).SourceLocationRevision);
        }
        else
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(Move);
            Assert.Equal("SPACE_SOURCE_REVISION_EXHAUSTED", error.Message);
            Assert.Equal(0, Assert.Single(await master.ListRacksAsync(rack.ZoneId)).X);
        }
        Assert.Equal(revision == "7" ? 60 : 50, (await h.Db.Space_Locations.AsNoTracking().SingleAsync(x => x.Id == source)).AbsX);
        Assert.Equal(draft.ContentRevision + (revision == "7" ? 1 : 0),
            (await space.Versions.AsNoTracking().SingleAsync(x => x.Id == draft.Id)).ContentRevision);
        Assert.Equal(before.ItemDigest, (await service.RevisionAsync(site, source, revision)).ItemDigest);
        Assert.Empty(await h.Db.WmsBins.ToArrayAsync());
        Assert.Empty(await h.Db.Locations.IgnoreQueryFilters().Where(x => x.TenantId == h.Tenant).ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_scene_echo_reuses_exact_original_then_move_and_shrink_keep_identity()
    {
        await using var h = await Seed();
        SceneService? scene = null;
        var (master, rack, original) = await RegisteredRack(h, scene: service => scene = service);
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), original.Site.Id);
        var directory = Identities(h);
        var input = new SceneLocationSaveDto { Id = original.SourceLocationId, RackId = rack.Id!.Value,
            Col = 1, Level = 1, Depth = 1, Placed = true };
        Task Save() => scene!.SaveSceneAsync(original.FloorId, new SceneSaveDto { Locations = [input] }, "模拟回显");
        await Save();
        Assert.Equal(original, Assert.Single((await directory.ListAsync(original.Site.Id)).Items));
        input.Col = 2;
        await Save();
        var moved = await directory.RevisionAsync(original.Site.Id, original.SourceLocationId, "8");
        Assert.Equal(original.ItemDigest, moved.PreviousDigest);
        Assert.Equal(150, (await h.Db.Space_Locations.AsNoTracking().SingleAsync(x => x.Id == input.Id)).AbsX);
        rack.Cols = 1;
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            master.UpdateRackAsync(rack.Id.Value, rack, "模拟缩格"));
        Assert.Equal("SPACE_LOCATION_REFERENCED", denied.Message);
        Assert.Equal(2, Assert.Single(await master.ListRacksAsync(rack.ZoneId)).Cols);
        Assert.Equal(moved, Assert.Single((await directory.ListAsync(original.Site.Id)).Items));
    }
}
