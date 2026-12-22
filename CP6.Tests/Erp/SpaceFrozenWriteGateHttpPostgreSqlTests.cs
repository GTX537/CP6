using System.Net;
using System.Net.Http.Json;
using CP6.Space.Contracts;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData("bind-batch")]
    [InlineData("codes")]
    public async Task SpaceFrozen_existing_routes_block_codes_template_bind_and_place(string kind)
    {
        await using var h = await Seed();
        await LocationDraftSetup(h);
        await GrantSpaceDesignActions(h, "model:edit", "model:read", "model:publish", "integration:manage");
        var connection = h.Db.Database.GetConnectionString()!;
        var site = Guid.NewGuid();
        var execution = new SpaceDesignExecution(h.Tenant, h.User);
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(db, execution, site);
        var geometry = await SeedCatalogGeometry(h, db, version, floor, site, kind);
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);
        var command = await SpaceCatalogCommand(host, actor, kind, version, floor, lease, geometry);
        await Freezer(h).FreezeAsync(await ReadyInput(h, db, site, version.Id));
        var before = await ReadCatalogEffects(db, h);
        var versionPath = $"{SpaceDesignPath}/versions/{version.Id:D}";
        async Task Refused(string path, object? body)
        {
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post, path, body));
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, await OperationsFailure(response));
            Assert.Contains("SOURCE_VERSION_FROZEN", await response.Content.ReadAsStringAsync());
        }
        await Refused(command.Path, command.Body);
        if (kind == "bind-batch")
        {
            using var list = await host.Send(OperationsRequest(actor, HttpMethod.Get, versionPath + "/wms-adoption/locations"));
            var items = (await list.Content.ReadFromJsonAsync<SpacePage<SpaceWmsAdoptionDto>>())!.Items;
            var target = items.First();
            var path = $"{versionPath}/wms-adoption/locations/{target.Id:D}";
            await Refused(path + "/bind", new BindSpaceWmsAdoptionRequest(geometry.Locations[0], target.RowVersion));
            await Refused(path + "/place", new PlaceSpaceWmsAdoptionRequest(floor.LogicalId, geometry.Rack, 3, 1, 1, target.RowVersion));
        }
        else
        {
            var template = await SpaceVersionTemplate(host, actor, "SystemTemplate");
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post,
                $"{SpaceDesignPath}/templates/{template.Id:D}/instantiate", new PreviewSpaceWarehouseTemplateRequest(template.LatestVersion.Id)));
            Assert.True(response.IsSuccessStatusCode, await OperationsFailure(response));
            var preview = (await response.Content.ReadFromJsonAsync<SpaceWarehouseTemplateInstantiationPreviewDto>())!;
            await Refused($"{versionPath}/floors/{floor.LogicalId:D}/templates/{template.Id:D}:apply",
                new ApplySpaceWarehouseTemplateFloorRequest(preview.SchemaVersion, site, template.LatestVersion.Id,
                    preview.ProposalHash, preview.Floors.First().Key, Guid.NewGuid(), lease.ClientInstanceId,
                    lease.LeaseId, floor.Revision, version.ContentRevision));
        }
        Assert.Equal(before, await ReadCatalogEffects(db, h));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceFrozen_underlay_history_and_source_stay_at_the_frozen_version()
    {
        await using var h = await Seed();
        var (site, _, _, _) = await SourceOriginal(h);
        await GrantSpaceDesignActions(h, "model:edit", "model:read", "model:publish", SpaceSourceUploadAction);
        var connection = h.Db.Database.GetConnectionString()!;
        var execution = new SpaceDesignExecution(h.Tenant, h.User);
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(db, execution, site);
        var settings = SpaceDesignSettings(h.Tenant, site);
        var files = NewUnderlayFileRoot();
        settings["Space__Files__RootPath"] = files;
        await using var host = await AuthenticationApiProcess.Start(connection, settings);
        var actor = await Login(host, h);
        var calibration = await BuildUnderlayInput(host, actor, db, execution, version, floor, lease, "calibrate");
        var input = await ReadyInput(h, db, site, version.Id);
        await Freezer(h).FreezeAsync(input);
        var before = await UnderlayWriteSet(db, files);
        var source = await db.Sources.AsNoTracking().SingleAsync();
        var current = await db.FloorRevisions.AsNoTracking().SingleAsync();
        var path = $"{SpaceDesignPath}/versions/{version.Id:D}";
        var floorPath = $"{path}/floors/{floor.LogicalId:D}/underlay";
        var original = await db.ElementCommandBatches.AsNoTracking().SingleAsync();
        var history = System.Text.Json.JsonSerializer.Deserialize<AttachSpaceUnderlayResponse>(
            original.ResponseJson!, System.Text.Json.JsonSerializerOptions.Web)!.History;
        var actions = new UnderlayInput[]
        {
            calibration, UploadUnderlayInput(version.Id),
            new(HttpMethod.Put, floorPath, new AttachSpaceUnderlayRequest(null, current.Revision, input.ContentRevision,
                lease.ClientInstanceId, lease.LeaseId, Guid.NewGuid()), Guid.NewGuid().ToString("N"), HttpStatusCode.Conflict),
            new(HttpMethod.Post, floorPath + ":compensate", new CompensateSpaceUnderlayRequest(
                SpaceUnderlayHistoryVersions.SchemaVersion, SpaceUnderlayCompensationDirections.Undo,
                history.OriginalCommandBatchId, history.HistorySha256, Guid.NewGuid(), lease.ClientInstanceId,
                lease.LeaseId, current.Revision, input.ContentRevision), Guid.NewGuid().ToString("N"), HttpStatusCode.Conflict),
            new(HttpMethod.Post, $"{path}/sources/{source.Id:D}:remove",
                new RemoveSpaceSourceRequest(input.ContentRevision, Convert.ToBase64String(source.RowVersion)),
                Guid.NewGuid().ToString("N"), HttpStatusCode.Conflict)
        };
        foreach (var action in actions)
        {
            using var rejected = await SendUnderlay(host, actor, action);
            Assert.True(rejected.StatusCode == HttpStatusCode.Conflict, await OperationsFailure(rejected));
            Assert.Contains("SOURCE_VERSION_FROZEN", await rejected.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, await UnderlayWriteSet(db, files));
    }
}
