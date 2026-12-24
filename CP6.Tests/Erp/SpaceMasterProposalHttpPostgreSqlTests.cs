using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<(SpaceModelVersion Published, SpaceModelVersion Version, SpaceEditLease Lease)> SeedSourceDesign(
        Harness h, CP6.Space.Infrastructure.SpaceContext space, CP6.Entity.DTOs.Space.RackDto rack,
        CP6.Core.Services.Space.SpaceSourceItemV1 prior, int draftX, bool nameOnly = false)
    {
        var tenant = h.Tenant;
        var site = prior.Site.Id;
        var source = prior.SourceLocationId;
        var model = SpaceModel.Create(tenant, site);
        var published = SpaceModelVersion.CreateDraft(tenant, model.Id, 3, "模拟既有发布");
        var version = SpaceModelVersion.CreateDraft(tenant, model.Id, 4, "模拟编辑", published.Id);
        var level = Guid.NewGuid();
        space.AddRange(model, published, version);
        foreach (var snapshot in new[] { published, version })
        {
            var floor = SpaceFloorRevision.Create(tenant, snapshot.Id, prior.FloorId, site, 0, prior.FloorCode, "模拟楼层");
            var zone = SpaceZoneRevision.Create(tenant, snapshot.Id, rack.ZoneId, floor.LogicalId, "Z", 1);
            var row = SpaceRackRevision.Create(tenant, snapshot.Id, rack.Id!.Value, floor.LogicalId, zone.LogicalId, "R");
            row.ConfigureGeometry(snapshot.Id == version.Id ? draftX : 0, 0, 0, 0, 200, 100, 100);
            space.AddRange(floor, zone, row,
                SpaceRackLevelRevision.Create(tenant, snapshot.Id, level, row.LogicalId, 1, 0, 100,
                    nameOnly ? 1 : 2, 1, 100, 100, maxLoad: nameOnly ? null : 0, beamHeight: 0),
                SpaceLocationRevision.Create(tenant, snapshot.Id, source, floor.LogicalId, row.LogicalId,
                    prior.LocationCode, 1, 1, 1, 100, 100, 100));
        }
        await space.SaveChangesAsync();
        published.BeginValidation();
        published.MarkReady(SpaceDesignSampleHash, "模拟规则", SpaceDesignSampleHash);
        published.BeginPublishing();
        published.MarkPublished(h.User, DateTime.UtcNow);
        model.BeginCutover(Guid.NewGuid());
        model.MarkFrozen();
        model.MarkBootstrapping();
        model.MarkVerified(published);
        model.ActivateDesignV1();
        model.ReserveDraft(version);
        var lease = SpaceEditLease.Create(tenant, version.Id, prior.FloorId, h.User, "模拟编辑", Guid.NewGuid(),
            DateTime.UtcNow, TimeSpan.FromMinutes(4));
        space.EditLeases.Add(lease);
        await space.SaveChangesAsync();
        space.ChangeTracker.Clear();
        return (published, version, lease);
    }

    [TenantManagementPostgresTheory]
    [InlineData(20, "7", "SPACE_SOURCE_PREDECESSOR_CONFLICT")]
    [InlineData(0, "9223372036854775807", "SPACE_SOURCE_REVISION_EXHAUSTED")]
    public Task SpaceMasterProposal_source_registration_refusal(int draftX, string revision, string reason) =>
        CheckSourceMove(draftX, revision, 150, reason);

    [TenantManagementPostgresTheory]
    [InlineData("9223372036854775807", 0, false)]
    [InlineData("9223372036854775807", 0, true)]
    [InlineData(null, 150, false)]
    [InlineData("7", 150, false)]
    public Task SpaceMasterProposal_source_registration_allowed(string? revision, int targetX, bool rename) =>
        CheckSourceMove(0, revision, targetX, null, rename);

    private async Task CheckSourceMove(int draftX, string? revision, int targetX, string? reason, bool rename = false)
    {
        await using var h = await Seed();
        var (_, rack, prior) = await RegisteredRack(h, revision ?? "7", published: true, register: revision != null);
        var source = prior.SourceLocationId;
        var site = prior.Site.Id;
        h.Db.WmsBins.Add(new() { Id = source, WarehouseCd = "W1", LocationCode = prior.LocationCode!, Version = 3 });
        h.Db.Stocks.Add(new() { WarehouseCd = "W1", LocationCd = prior.LocationCode!, ProductCd = "SIM",
            LotNo = "SIM", PhysicalQty = 9.12345678m, AvailableQty = 9.12345678m, UnitPrice = 1.25m });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var connection = h.Db.Database.GetConnectionString()!;
        await using var space = SpaceDesignContext(connection, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (_, version, lease) = await SeedSourceDesign(h, space, rack, prior, draftX, nameOnly: rename);
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);
        var path = $"{SpaceDesignPath}/versions/{version.Id:D}/floors/{prior.FloorId:D}/";
        var batch = Guid.NewGuid();
        // 改名会把子库位纳入受影响集合，但不改变来源位置的业务内容。
        var move = rename
            ? new SpaceMasterCommand(null, new(1, batch, lease.ClientInstanceId, lease.LeaseId, 0, 0,
                [new(Guid.NewGuid(), "UpdateRack", rack.Id!.Value, UpdateRack: new(rack.ZoneId, null, "R",
                    "模拟改名", null, null, 0, 0, 0, 0, 200, 100, 100, [new(1, 0, 100, 1, 1, 100, 100, 0, null)]))]))
            : new SpaceMasterCommand(new(1, batch, lease.ClientInstanceId, lease.LeaseId, 0,
                [new(Guid.NewGuid(), "MoveObject", rack.Id!.Value, null, new(targetX, 0, 0))], 0), null);
        Task<HttpResponseMessage> Post(string url, object data) =>
            host.Send(OperationsRequest(actor, HttpMethod.Post, path + url, data));
        using var preview = await Post("master-commands:preview", move);
        Assert.True(preview.IsSuccessStatusCode, await OperationsFailure(preview));
        var proposal = (await preview.Content.ReadFromJsonAsync<SpaceMasterProposal>())!;
        if (rename)
        {
            Assert.Contains(proposal.Changes, x => x.LogicalId == source && x.Before == x.After);
            Assert.Equal(rack.Id!.Value, Assert.Single(proposal.Changes, x => x.Before != x.After).LogicalId);
        }
        var command = move with { ProposalHash = proposal.ProposalHash };
        async Task<long[]> Observations() => await h.Db.Database.SqlQuery<long>($"""
            SELECT source_revision AS "Value" FROM cp6_space_source_v1.observations
            WHERE tenant_id={h.Tenant} AND site_id={site} AND source_id={source} ORDER BY observation_no
            """).ToArrayAsync();
        var before = await Observations();
        if (revision == null) Assert.Empty(before);
        else Assert.Equal(long.Parse(revision), Assert.Single(before));
        async Task Unchanged()
        {
            Assert.Empty(await space.ElementCommandBatches.AsNoTracking().ToArrayAsync());
            Assert.Empty(await space.ElementCommandRecords.AsNoTracking().ToArrayAsync());
            Assert.Equal(0L, (await space.Versions.AsNoTracking().SingleAsync(x => x.Id == version.Id)).ContentRevision);
            Assert.Equal(0L, (await space.FloorRevisions.AsNoTracking().SingleAsync(x => x.ModelVersionId == version.Id)).Revision);
            Assert.Equal(draftX, (await space.RackRevisions.AsNoTracking().SingleAsync(x => x.ModelVersionId == version.Id)).X);
            Assert.Equal(before, await Observations());
        }
        using var check = await Post($"command-batches/{batch}/registration", new { master = command });
        Assert.True(check.IsSuccessStatusCode, await OperationsFailure(check));
        Assert.True(check.Headers.CacheControl?.NoStore);
        var reply = await check.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("NOT_REGISTERED", reply.GetProperty("registration").GetString());
        await Unchanged();
        using var apply = await Post("master-commands:apply", command);
        var actual = await apply.Content.ReadFromJsonAsync<JsonElement>();
        var code = actual.TryGetProperty("code", out var error) ? error.GetString() : null;
        var reported = reply.GetProperty("assessment").GetString();
        var cause = reply.TryGetProperty("reason", out var why) ? why.GetString() : null;
        await DeviceEvidence($"source-check-{draftX}-{revision ?? "none"}-{targetX}-{rename}.json",
            new { reported, cause, status = (int)apply.StatusCode, code, reason });
        if (reason != null)
        {
            Assert.Equal(HttpStatusCode.Conflict, apply.StatusCode);
            Assert.Equal(reason, code);
            await Unchanged();
            Assert.Equal(("WOULD_REJECT", reason), (reported, cause));
            return;
        }
        Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
        Assert.Equal("ALLOWED_NOW", reported);
        Assert.Null(cause);
        Assert.Equal(targetX, (await space.RackRevisions.AsNoTracking().SingleAsync(x => x.ModelVersionId == version.Id)).X);
        Assert.Equal(revision == "7" ? new long[] { 7, 8 } : before, await Observations());
        if (revision != "7") return;

        // 新批次和双前驱都合法，但其中一条命令的编号已用于本人在该楼层的上一批。
        var nextId = Guid.NewGuid();
        var repeated = move with { Elements = move.Elements! with {
            CommandBatchId = nextId, ExpectedContentRevision = 1, ExpectedFloorRevision = 1 } };
        using var planned = await Post("master-commands:preview", repeated);
        Assert.True(planned.IsSuccessStatusCode, await OperationsFailure(planned));
        repeated = repeated with { ProposalHash = (await planned.Content.ReadFromJsonAsync<SpaceMasterProposal>())!.ProposalHash };
        using var inspected = await Post($"command-batches/{nextId}/registration", new { master = repeated });
        Assert.True(inspected.IsSuccessStatusCode, await OperationsFailure(inspected));
        var assessment = await inspected.Content.ReadFromJsonAsync<JsonElement>();
        using var refused = await Post("master-commands:apply", repeated);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("SPACE_COMMAND_CONFLICT", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal("WOULD_REJECT", assessment.GetProperty("assessment").GetString());
        Assert.Equal("SPACE_COMMAND_CONFLICT", assessment.GetProperty("reason").GetString());
        Assert.Single(await space.ElementCommandBatches.AsNoTracking().ToArrayAsync());
        Assert.Equal(new long[] { 7, 8 }, await Observations());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_design_drag_preserves_legacy_snapshot_and_registers_real_draft_successors()
    {
        await using var h = await Seed();
        var (_, rack, prior) = await RegisteredRack(h, published: true);
        var source = prior.SourceLocationId;
        var site = prior.Site.Id;
        var tenant = h.Tenant;
        // 隔离模拟已关联的仓库原件，使用真实库存与库位表，确认前后逐份比对。
        h.Db.WmsBins.Add(new() { Id = source, WarehouseCd = "W1", LocationCode = prior.LocationCode!, Version = 3 });
        h.Db.Stocks.Add(new() { WarehouseCd = "W1", LocationCd = prior.LocationCode!, ProductCd = "SIM",
            LotNo = "SIM", PhysicalQty = 9.12345678m, AvailableQty = 9.12345678m, UnitPrice = 1.25m });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var stock = await PalletStockRows(h);
        var bin = JsonSerializer.Serialize(await h.Db.WmsBins.AsNoTracking().SingleAsync(x => x.Id == source));
        await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var connection = h.Db.Database.GetConnectionString()!;
        await using var space = SpaceDesignContext(connection, new(tenant, h.User));
        await space.Database.MigrateAsync();
        var (published, version, lease) = await SeedSourceDesign(h, space, rack, prior, 0);
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(tenant, site));
        var actor = await Login(host, h);
        var path = $"{SpaceDesignPath}/versions/{version.Id:D}/floors/{prior.FloorId:D}/master-commands:";
        var directory = Identities(h);
        for (var i = 0; i < 2; i++)
        {
            var move = new SpaceMasterCommand(new(1, Guid.NewGuid(), lease.ClientInstanceId, lease.LeaseId, i,
                [new(Guid.NewGuid(), "MoveObject", rack.Id!.Value, null, new(150 + i, 0, 0))], i), null);
            using var preview = await host.Send(OperationsRequest(actor, HttpMethod.Post, path + "preview", move));
            Assert.True(preview.IsSuccessStatusCode, await OperationsFailure(preview));
            var proposal = (await preview.Content.ReadFromJsonAsync<SpaceMasterProposal>())!;
            using var result = await host.Send(OperationsRequest(actor, HttpMethod.Post, path + "apply",
                move with { ProposalHash = proposal.ProposalHash }));
            Assert.True(result.IsSuccessStatusCode, await OperationsFailure(result));
            var after = await directory.RevisionAsync(site, source, (8 + i).ToString());
            Assert.Equal(prior.ItemDigest, after.PreviousDigest);
            Assert.Equal(prior.SourceLocationRevision, after.PreviousRevision);
            Assert.NotEqual(prior.ItemDigest, after.ItemDigest);
            Assert.False(after.PublicationEligible);
            Assert.Equal(50, (await h.Db.Space_Locations.AsNoTracking().SingleAsync(x => x.Id == source)).AbsX);
            Assert.Equal(0, (await space.RackRevisions.AsNoTracking().SingleAsync(x => x.ModelVersionId == published.Id)).X);
            prior = after;
        }
        var polygon = "[[500,500],[3500,500],[3500,3500],[500,3500],[500,500]]";
        var relocate = new SpaceMasterCommand(null, new(1, Guid.NewGuid(), lease.ClientInstanceId, lease.LeaseId, 2, 2,
            [new(Guid.NewGuid(), "UpdateZone", rack.ZoneId, UpdateZone: new("Z", "模拟移位", 1, polygon, null, null))]));
        using var planned = await host.Send(OperationsRequest(actor, HttpMethod.Post, path + "preview", relocate));
        Assert.True(planned.IsSuccessStatusCode, await OperationsFailure(planned));
        var zonePreview = (await planned.Content.ReadFromJsonAsync<SpaceMasterProposal>())!;
        Assert.Contains(zonePreview.Changes, x => x.LogicalId == rack.ZoneId && x.After.Contains("3500"));
        using var moved = await host.Send(OperationsRequest(actor, HttpMethod.Post, path + "apply",
            relocate with { ProposalHash = zonePreview.ProposalHash }));
        Assert.True(moved.IsSuccessStatusCode, await OperationsFailure(moved));
        var zones = await space.ZoneRevisions.AsNoTracking().Where(x => x.LogicalId == rack.ZoneId).ToArrayAsync();
        Assert.Contains("3500", zones.Single(x => x.ModelVersionId == version.Id).PolygonJson);
        Assert.Equal("[]", zones.Single(x => x.ModelVersionId == published.Id).PolygonJson);
        Assert.Equal(stock, await PalletStockRows(h));
        Assert.Equal(bin, JsonSerializer.Serialize(await h.Db.WmsBins.AsNoTracking().SingleAsync(x => x.Id == source)));
        var array = new SpaceMasterCommand(new(1, Guid.NewGuid(), lease.ClientInstanceId, lease.LeaseId, 3,
            [new(Guid.NewGuid(), "GenerateRackArray", rack.Id!.Value, null,
                GenerateRackArray: new(1, 2, 0, 0, 0, "SIM-", 1, 2))], 3), null);
        async Task<SpaceMasterProposal> ArrayPreview()
        {
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post, path + "preview", array));
            Assert.True(response.IsSuccessStatusCode, await OperationsFailure(response));
            return (await response.Content.ReadFromJsonAsync<SpaceMasterProposal>())!;
        }
        var arrayPreview = await ArrayPreview();
        Assert.Equal(arrayPreview.ProposalHash, (await ArrayPreview()).ProposalHash);
        using var copied = await host.Send(OperationsRequest(actor, HttpMethod.Post, path + "apply",
            array with { ProposalHash = arrayPreview.ProposalHash }));
        Assert.True(copied.IsSuccessStatusCode, await OperationsFailure(copied));
        var copy = (await copied.Content.ReadFromJsonAsync<ApplySpaceElementCommandBatchResponse>())!;
        Assert.Equal(arrayPreview.Changes.Select(x => x.LogicalId).Order(),
            copy.AffectedRacks!.Select(x => x.Revision.LogicalId).Concat(copy.AffectedRackLevels!.Select(x => x.Revision.LogicalId))
                .Concat(copy.AffectedLocations!.Select(x => x.Revision.LogicalId)).Order());
        Assert.Equal(stock, await PalletStockRows(h));
        Assert.Single(await h.Db.WmsBins.ToArrayAsync());
        var remove = new SpaceMasterCommand(null, new(1, Guid.NewGuid(), lease.ClientInstanceId, lease.LeaseId,
            copy.FloorRevision, copy.VersionContentRevision,
            [new(Guid.NewGuid(), "DeleteRack", rack.Id!.Value, DeleteObject: new(true))]));
        using var plannedRemoval = await host.Send(OperationsRequest(actor, HttpMethod.Post, path + "preview", remove));
        Assert.True(plannedRemoval.IsSuccessStatusCode, await OperationsFailure(plannedRemoval));
        var removal = (await plannedRemoval.Content.ReadFromJsonAsync<SpaceMasterProposal>())!;
        async Task CheckRemoval(string state)
        {
            using var check = await host.Send(OperationsRequest(actor, HttpMethod.Post,
                path.Replace("master-commands:", $"command-batches/{remove.Layout!.CommandBatchId}/registration"),
                new { master = remove with { ProposalHash = removal.ProposalHash } }));
            Assert.True(check.IsSuccessStatusCode, await OperationsFailure(check));
            Assert.True(check.Headers.CacheControl?.NoStore);
            Assert.Equal(state, (await check.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("assessment").GetString());
        }
        await CheckRemoval("ALLOWED_NOW");
        Assert.Equal(1, removal.PublishedLocationCount);
        Assert.Contains(removal.Changes, x => x.LogicalId == source && x.Published && x.Conflict == null);
        Assert.All(await space.LocationRevisions.AsNoTracking().Where(x => x.LogicalId == source).ToArrayAsync(),
            x => Assert.Equal(SpaceLifecycleState.Active, x.LifecycleState));
        using var retired = await host.Send(OperationsRequest(actor, HttpMethod.Post, path + "apply",
            remove with { ProposalHash = removal.ProposalHash }));
        Assert.True(retired.IsSuccessStatusCode, await OperationsFailure(retired));
        await CheckRemoval("MATCH");
        var pair = await space.LocationRevisions.AsNoTracking().Where(x => x.LogicalId == source).ToArrayAsync();
        Assert.Equal(SpaceLifecycleState.Active, pair.Single(x => x.ModelVersionId == published.Id).LifecycleState);
        Assert.Equal(SpaceLifecycleState.RemoveRequested, pair.Single(x => x.ModelVersionId == version.Id).LifecycleState);
        Assert.All(pair, x => Assert.Equal(prior.LocationCode, x.LocationCode));
        Assert.Equal(1, (await h.Db.Space_Locations.AsNoTracking().SingleAsync(x => x.Id == source)).Status);
        Assert.Equal(stock, await PalletStockRows(h));
        Assert.Equal(bin, JsonSerializer.Serialize(await h.Db.WmsBins.AsNoTracking().SingleAsync(x => x.Id == source)));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_drag_preview_is_read_only_and_bound_removal_requires_confirmation()
    {
        await using var h = await Seed();
        await GrantSpaceDesignActions(h, "model:edit", "model:read", "model:publish");
        await EngineeringAction(h, "space-site", "query");
        var connection = h.Db.Database.GetConnectionString()!;
        var site = Guid.NewGuid();
        await using var space = SpaceDesignContext(connection, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        var geometry = await SeedCatalogGeometry(h, space, version, floor, site, "codes");
        var location = await space.LocationRevisions.SingleAsync();
        location.BindAdoptedLocationCode("SIMULATED");
        await space.SaveChangesAsync();
        space.ChangeTracker.Clear();
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);
        var path = $"{SpaceDesignPath}/versions/{version.Id:D}/floors/{floor.LogicalId:D}";
        Task<HttpResponseMessage> Send(string action, SpaceMasterCommand command) =>
            host.Send(OperationsRequest(actor, HttpMethod.Post, path + "/master-commands:" + action, command));
        async Task<SpaceMasterProposal> Preview(SpaceMasterCommand input)
        {
            using var preview = await Send("preview", input);
            Assert.True(preview.StatusCode == HttpStatusCode.OK, await OperationsFailure(preview));
            Assert.True(preview.Headers.CacheControl?.NoStore);
            return (await preview.Content.ReadFromJsonAsync<SpaceMasterProposal>())!;
        }
        var move = new SpaceMasterCommand(new(1, Guid.NewGuid(), lease.ClientInstanceId, lease.LeaseId, floor.Revision,
            [new(Guid.NewGuid(), "MoveObject", geometry.Rack, null, new(1500, 1200, 0))], version.ContentRevision), null);
        var proposed = await Preview(move);
        var duplicate = new SpaceMasterCommand(null, new(1, Guid.NewGuid(), lease.ClientInstanceId, lease.LeaseId,
            floor.Revision, version.ContentRevision, Enumerable.Range(1, 2).Select(i =>
                new SpaceLayoutCommandDto(Guid.NewGuid(), "CreateZone", Guid.NewGuid(),
                    CreateZone: new("Z1", $"模拟重复分区{i}", 1, "[[0,0],[500,0],[500,500],[0,0]]", null, null))).ToArray()));
        var conflicts = await Preview(duplicate);
        Assert.Equal(2, conflicts.Changes.Count(x => x.Conflict == "duplicate-code"));
        using var failed = await Send("apply", duplicate with { ProposalHash = conflicts.ProposalHash });
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Equal(proposed.ProposalHash, (await Preview(move)).ProposalHash);
        Assert.Contains(proposed.Changes, x => x.LogicalId == location.LogicalId && x.Reference == "wms-bound" && x.Conflict == null);
        Assert.Equal(1000, (await space.RackRevisions.AsNoTracking().SingleAsync()).X);
        Assert.Empty(await space.ElementCommandBatches.ToListAsync());
        using var wrong = await Send("apply", move with { ProposalHash = new string('b', 64) });
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        var confirmed = move with { ProposalHash = proposed.ProposalHash };
        using var applied = await Send("apply", confirmed);
        Assert.True(applied.StatusCode == HttpStatusCode.OK, await OperationsFailure(applied));
        var result = (await applied.Content.ReadFromJsonAsync<ApplySpaceElementCommandBatchResponse>())!;
        Assert.Equal(1500, Assert.Single(result.AffectedRacks!).X);
        using var replay = await Send("apply", confirmed);
        Assert.True((await replay.Content.ReadFromJsonAsync<ApplySpaceElementCommandBatchResponse>())!.IdempotentReplay);
        var remove = new SpaceMasterCommand(null, new(1, Guid.NewGuid(), lease.ClientInstanceId, lease.LeaseId,
            result.FloorRevision, result.VersionContentRevision,
            [new(Guid.NewGuid(), "DeleteRack", geometry.Rack, DeleteObject: new(true))]));
        var removed = await Preview(remove);
        var zoneId = (await space.ZoneRevisions.AsNoTracking().SingleAsync()).LogicalId;
        var rename = remove with { Layout = remove.Layout! with { CommandBatchId = Guid.NewGuid(), Commands =
            [new(Guid.NewGuid(), "UpdateRack", geometry.Rack, UpdateRack: new(zoneId, null, "R2", "模拟改码", null, null,
                1500, 1200, 0, 0, 4000, 1100, 3400, [new(1, 0, 1200, 1, 1, 1000, 1100, 0, null)]))] } };
        var blocked = await Preview(rename);
        Assert.Contains(blocked.Changes, x => x.LogicalId == location.LogicalId && x.Conflict == "protected-location");
        using var denied = await Send("apply", rename with { ProposalHash = blocked.ProposalHash });
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Contains(removed.Changes, x => x.LogicalId == location.LogicalId && x.Reference == "wms-bound" && x.Conflict == null);
        using var legacy = await host.Send(OperationsRequest(actor, HttpMethod.Post, path + "/layout-commands", remove.Layout));
        Assert.Equal(HttpStatusCode.Conflict, legacy.StatusCode);
        Assert.Single(await space.ElementCommandBatches.ToArrayAsync());
        Assert.Equal(SpaceLifecycleState.Active, (await space.LocationRevisions.AsNoTracking().SingleAsync()).LifecycleState);
        Assert.Empty(await h.Db.Space_Locations.ToArrayAsync());
        Assert.Empty(await h.Db.WmsBins.ToArrayAsync());
        using var retired = await Send("apply", remove with { ProposalHash = removed.ProposalHash });
        Assert.True(retired.IsSuccessStatusCode, await OperationsFailure(retired));
        var marked = await space.LocationRevisions.AsNoTracking().SingleAsync();
        Assert.Equal(SpaceLifecycleState.RemoveRequested, marked.LifecycleState);
        Assert.Equal("SIMULATED", marked.LocationCode);
        Assert.Equal(location.ExternalBindingState, marked.ExternalBindingState);
        Assert.Equal(2, await space.ElementCommandBatches.CountAsync());
        var ready = await ReadyInput(h, space, site, version.Id);
        await Freezer(h).FreezeAsync(ready);
        using var frozen = await Send("apply", remove with { Layout = remove.Layout! with { CommandBatchId = Guid.NewGuid() }, ProposalHash = removed.ProposalHash });
        Assert.Equal(HttpStatusCode.Conflict, frozen.StatusCode);
        Assert.Contains("SOURCE_VERSION_FROZEN", await frozen.Content.ReadAsStringAsync());
        using var recovered = await host.Send(OperationsRequest(actor, HttpMethod.Get, path + "/command-batches/" + result.CommandBatchId));
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceMasterProposal_all_rows_before_filter_same_key_lost_response_and_hidden_lookup()
    {
        await using var h = await Seed();
        var menu = await GrantSpaceDesignActions(h, "model:edit", "model:read");
        var connection = h.Db.Database.GetConnectionString()!;
        var site = Guid.NewGuid();
        await using var space = SpaceDesignContext(connection, new(h.Tenant, h.User));
        await space.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(space, new(h.Tenant, h.User), site);
        var geometry = await SeedCatalogGeometry(h, space, version, floor, site, "codes");
        var zone = await space.ZoneRevisions.SingleAsync();
        var second = SpaceZoneRevision.Create(h.Tenant, version.Id, Guid.NewGuid(), floor.LogicalId, "Z2", 1);
        var other = SpaceRackRevision.Create(h.Tenant, version.Id, Guid.NewGuid(), floor.LogicalId, second.LogicalId, "B");
        other.ConfigureGeometry(0, 0, 0, 0, 1000, 1100, 3400);
        var reserved = SpaceLocationRevision.Create(h.Tenant, version.Id, Guid.NewGuid(), floor.LogicalId, other.LogicalId,
            "z1-201", 1, 1, 1, 1000, 1200, 1100, codeOrigin: SpaceLocationCodeOrigin.Manual);
        space.AddRange(second, other, reserved);
        for (var i = 2; i <= 202; i++)
            space.Add(SpaceLocationRevision.Create(h.Tenant, version.Id, Guid.NewGuid(), floor.LogicalId, geometry.Rack,
                i == 202 ? new string('L', 31) : null, i, 1, 1, 1000, 1200, 1100,
                codeOrigin: i == 202 ? SpaceLocationCodeOrigin.Imported : SpaceLocationCodeOrigin.Generated));
        await space.SaveChangesAsync();
        space.ChangeTracker.Clear();
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);
        var path = $"{SpaceDesignPath}/versions/{version.Id:D}/floors/{floor.LogicalId:D}";
        var previewInput = new PreviewSpaceLocationCodesRequest(1, "rebuild", zone.LogicalId, floor.Revision, version.ContentRevision);
        async Task<PreviewSpaceLocationCodesResponse> Preview()
        {
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post, path + "/location-codes:preview", previewInput));
            Assert.True(response.StatusCode == HttpStatusCode.OK, await OperationsFailure(response));
            Assert.True(response.Headers.CacheControl?.NoStore);
            return (await response.Content.ReadFromJsonAsync<PreviewSpaceLocationCodesResponse>())!;
        }
        ApplySpaceLocationCodesRequest Confirm(PreviewSpaceLocationCodesResponse proposal) =>
            new(1, Guid.NewGuid(), lease.ClientInstanceId, lease.LeaseId, proposal.Mode, zone.LogicalId,
                proposal.BaseFloorRevision, proposal.BaseContentRevision, proposal.ProposalHash);
        Task<HttpResponseMessage> Apply(ApplySpaceLocationCodesRequest input) =>
            host.Send(OperationsRequest(actor, HttpMethod.Post, path + "/location-codes:apply", input));
        async Task CheckCoding(ApplySpaceLocationCodesRequest input, string registration, string assessment, string? reason = null)
        {
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post,
                path + "/command-batches/" + input.CommandBatchId + "/registration", new { coding = input }));
            Assert.True(response.IsSuccessStatusCode, await OperationsFailure(response));
            Assert.True(response.Headers.CacheControl?.NoStore);
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(input.CommandBatchId, result.GetProperty("commandBatchId").GetGuid());
            Assert.Equal(registration, result.GetProperty("registration").GetString());
            Assert.Equal(assessment, result.GetProperty("assessment").GetString());
            Assert.Equal(reason, result.TryGetProperty("reason", out var code) ? code.GetString() : null);
        }
        var blocked = await Preview();
        await CheckCoding(Confirm(blocked), "NOT_REGISTERED", "WOULD_REJECT", "SPACE_CODING_CONFLICT");
        Assert.Equal(202, blocked.Items.Count);
        Assert.Equal("conflict", blocked.Items[200].Decision);
        Assert.Equal("protected", blocked.Items[201].Decision);
        Assert.Equal(new string('L', 31), blocked.Items[201].CurrentCode);
        using var conflict = await Apply(Confirm(blocked));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.True(conflict.Headers.CacheControl?.NoStore);
        Assert.Empty(await space.ElementCommandBatches.ToArrayAsync());
        Assert.Empty(await h.Db.WmsBins.ToArrayAsync());
        await space.LocationRevisions.Where(x => x.Id == reserved.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.LocationCode, "RESERVED"));
        var valid = await Preview();
        Assert.Equal(201, valid.ChangedCount);
        Assert.NotEqual(blocked.ProposalHash, valid.ProposalHash);
        var rule = await h.Db.Space_CodeRules.SingleAsync();
        rule.RuleName += "2";
        await h.Db.SaveChangesAsync();
        await CheckCoding(Confirm(valid), "NOT_REGISTERED", "WOULD_REJECT", "SPACE_CODING_PROPOSAL_STALE");
        using var stale = await Apply(Confirm(valid));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("SPACE_CODING_PROPOSAL_STALE", await stale.Content.ReadAsStringAsync());
        var command = Confirm(await Preview());
        await CheckCoding(command, "NOT_REGISTERED", "ALLOWED_NOW");
        Assert.Empty(await space.ElementCommandBatches.ToArrayAsync());
        using (var lost = await Apply(command))
            Assert.True(lost.StatusCode == HttpStatusCode.OK, await OperationsFailure(lost));
        await CheckCoding(command, "REGISTERED", "MATCH");
        await CheckCoding(command with { Mode = "fill-empty" }, "REGISTERED", "DIFFERENT");
        var resultPath = path + "/command-batches/";
        Task<HttpResponseMessage> Get(string url) => host.Send(OperationsRequest(actor, HttpMethod.Get, url));
        var keyPath = resultPath + command.CommandBatchId.ToString("D").ToUpperInvariant();
        using var result = await Get(keyPath);
        Assert.True(result.StatusCode == HttpStatusCode.OK, await OperationsFailure(result));
        Assert.True(result.Headers.CacheControl?.NoStore);
        var saved = (await result.Content.ReadFromJsonAsync<ApplySpaceLocationCodesResponse>())!;
        Assert.Equal(command.ProposalHash, saved.ProposalHash);
        Assert.Equal(201, saved.AppliedCount);
        await DeviceEvidence("space-master-wire.json", JsonSerializer.SerializeToElement(
            new { blocked, command, saved }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        using var replay = await Apply(command);
        Assert.True((await replay.Content.ReadFromJsonAsync<ApplySpaceLocationCodesResponse>())!.IdempotentReplay);
        using var mismatch = await Apply(command with { Mode = "fill-empty" });
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.Single(await space.ElementCommandBatches.ToArrayAsync());
        Assert.Equal(201, await space.ElementCommandRecords.CountAsync());
        Assert.Empty(await h.Db.WmsBins.ToArrayAsync());
        Assert.Empty(await h.Db.Space_Locations.ToArrayAsync());
        async Task<byte[]> Hidden(string url)
        {
            using var response = await Get(url);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var absent = await Hidden(resultPath + Guid.NewGuid());
        Assert.Equal(absent, await Hidden(keyPath.Replace(version.Id.ToString(), Guid.NewGuid().ToString())));
        Assert.Equal(absent, await Hidden(keyPath.Replace(floor.LogicalId.ToString(), Guid.NewGuid().ToString())));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM public."Sys_RoleAction" WHERE "TenantId"={h.Tenant} AND "RoleId"=72
            AND "MenuId"={menu} AND "ActionCode"='model:read'
            """);
        Assert.Equal(absent, await Hidden(keyPath));
        using var editOnly = await Apply(command);
        Assert.True(editOnly.IsSuccessStatusCode, await OperationsFailure(editOnly));
        Assert.True((await editOnly.Content.ReadFromJsonAsync<ApplySpaceLocationCodesResponse>())!.IdempotentReplay);
    }
}
