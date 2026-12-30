using System.Text;
using ClosedXML.Excel;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.WebApi.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinReimport_cloned_bound_location_keeps_binding_when_only_size_changes() =>
        CheckBindingImport(BindingImport.Resize);

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinReimport_own_external_id_is_not_a_conflict() =>
        CheckBindingImport(BindingImport.Own);

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinReimport_swapped_draft_primaries_are_corrected_together() =>
        CheckBindingImport(BindingImport.Swap);

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinReimport_refreshing_catalog_observations_does_not_invalidate_job() =>
        CheckBindingImport(BindingImport.Refresh);

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinConflict_same_code_different_logical_location_is_rejected() =>
        CheckBindingImport(BindingImport.OtherLocation, "逻辑库位");

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinConflict_bound_location_cannot_move_to_another_rack() =>
        CheckBindingImport(BindingImport.OtherRack, "货架");

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinConflict_another_locations_adopted_id_cannot_be_taken() =>
        CheckBindingImport(BindingImport.OtherExternal, "外部编号");

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinConflict_changed_external_identity_stops_queued_job() =>
        CheckBindingImport(BindingImport.Drift);

    private enum BindingImport { Resize, Own, Swap, Refresh, OtherLocation, OtherRack, OtherExternal, Drift }

    private sealed class ImportBindingResolver : ISpaceExcelBindingAuthorityResolver
    {
        public Task<SpaceExcelBindingAuthority?> ResolveAsync(Guid siteId, CancellationToken cancellationToken = default) =>
            Task.FromResult<SpaceExcelBindingAuthority?>(new(siteId, "cp6-wms-v1", "WH-01"));
    }

    private async Task CheckBindingImport(BindingImport scenario, string? rejection = null)
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        await GrantSpaceDesignActions(writer, "model:read", "model:edit");
        var owner = new SpaceDesignExecution(writer.Tenant, writer.User);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, owner);
        await db.Database.MigrateAsync();
        var clock = new SystemSpaceClock();
        var (version, floor, lease) = await CloneBindingDraft(db, owner, site, scenario, clock);
        var store = new FileSystemSpaceFileStore(new SpaceFileStorageOptions { RootPath = NewUnderlayFileRoot() });
        var mappings = new SpaceExcelMappingService(db, owner, clock);
        using var services = new ServiceCollection().AddSingleton<ISpaceFileStore>(store)
            .AddSingleton<ISpaceQuarantineStore>(store).AddSingleton<ISpaceExcelMappingService>(mappings)
            .AddSingleton<ISpaceImportQualification, SimulatedImportQualification>()
            .AddSingleton<ISpaceExcelBindingAuthorityResolver, ImportBindingResolver>().BuildServiceProvider();
        using var core = ImportCore(connection);
        var profile = await mappings.GetProfileAsync(SpaceExcelMappingService.SystemStandardProfileId, 1);
        var workbook = BindingWorkbook(floor.FloorCode, profile.Definition, scenario);
        var request = await SeedExcelCadPreviewReady(db, owner, version, floor, store, profile, workbook, seedZone: false);
        var access = new UnderlayTestSiteAccess(site);
        var authority = new ImportAuthority(writer.User);
        var match = new SpaceExcelCadMatchService(db, owner, access, new ImportCursor(), services, clock, authority);
        var job = await match.StartAsync(version.Id, request, "match");
        var workerAuthority = new SpaceArtifactWriteAuthority(core.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        var reader = new OpenXmlSpaceExcelWorkbookReader();
        var matcher = new SpaceExcelCadMatchJobStepExecutor(db, services, reader, mappings, workerAuthority);
        await RunExcelCadFixtureStep(db, job.JobId, SpaceExcelCadMatchJobProcessor.Version,
            SpaceExcelCadMatchJobProcessor.PersistMatchArtifact, matcher.ExecuteAsync);
        var artifact = await db.Artifacts.AsNoTracking().SingleAsync(x => x.JobId == job.JobId);
        var file = await db.Files.AsNoTracking().SingleAsync(x => x.Id == artifact.FileId);
        await using var stream = await store.OpenQuarantinedReadAsync(writer.Tenant, file.Id, file.StorageKey);
        using var content = new StreamReader(stream, Encoding.UTF8);
        var original = SpaceExcelCadMatchArtifact.Deserialize(await content.ReadToEndAsync());
        Assert.True(original.Preview.CanConfirm);
        var confirm = new ConfirmSpaceExcelCadMatchRequest(true, artifact.Id, original.ArtifactPayloadSha256,
            version.ContentRevision, lease.ClientInstanceId, lease.LeaseId, floor.Revision);
        var service = new SpaceExcelCadApplyService(db, owner, access, services, clock, authority);
        Task<ConfirmSpaceExcelCadMatchResponse> Queue() => service.ConfirmAsync(version.Id, job.JobId, confirm, "confirm");
        var locations = db.LocationRevisions.AsNoTracking().Where(x => x.ModelVersionId == version.Id);
        var bindings = db.LocationExternalBindings.AsNoTracking().Where(x => x.ModelVersionId == version.Id);
        var before = await locations.SingleAsync(x => x.LocationCode == "L-001");
        var previous = await bindings.OrderBy(x => x.ExternalLocationId).ToArrayAsync();
        var receipts = await db.IdempotencyRecords.CountAsync();
        if (rejection != null)
        {
            var error = await Assert.ThrowsAsync<SpaceProblemException>(Queue);
            Assert.Equal(SpaceErrorCodes.ExcelCadApplyArtifactInvalid, error.Code);
            Assert.Contains("L-001", error.Message);
            Assert.Contains(rejection, error.Message);
            Assert.Contains("请", error.Message);
            Assert.False(await db.Jobs.AnyAsync(x => x.JobType == SpaceJobType.ExcelCadApply));
            Assert.Equal(receipts, await db.IdempotencyRecords.CountAsync());
            await Unchanged();
            return;
        }

        var queued = await Queue();
        if (scenario is BindingImport.Refresh or BindingImport.Drift)
        {
            var adoption = await db.WmsAdoptions.SingleAsync();
            adoption.Observe(adoption.DataSource, adoption.DataSourceKind,
                scenario == BindingImport.Drift ? "EXT-NEW" : adoption.ExternalLocationId,
                adoption.WmsLocationCode, false, "v2", new string('b', 64), DateTime.UtcNow);
            adoption.MarkMissing(DateTime.UtcNow);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        var executor = new SpaceExcelCadApplyJobStepExecutor(db, services, reader, mappings, clock, workerAuthority);
        Task Execute() => RunExcelCadFixtureStep(db, queued.ApplyJobId, SpaceExcelCadApplyJobProcessor.Version,
            SpaceExcelCadApplyJobProcessor.ApplyConfirmedArtifact, executor.ExecuteAsync);
        if (scenario == BindingImport.Drift)
        {
            var error = await Assert.ThrowsAsync<SpaceJobProcessingException>(Execute);
            Assert.Equal(SpaceErrorCodes.ExcelCadApplyArtifactInvalid, error.ErrorCode);
            Assert.Contains("绑定", error.Message);
            await Unchanged();
            return;
        }

        await Execute();
        Assert.Equal(queued.CommandBatchId, (await db.ElementCommandBatches.SingleAsync()).Id);
        var receipt = await service.GetAsync(version.Id, job.JobId, queued.ApplyJobId);
        Assert.Equal(queued.CommandBatchId, receipt.Result?.CommandBatchId);
        Assert.Equal(await db.ElementCommandRecords.CountAsync(), receipt.Result!.HistoryCommandCount);
        var after = await locations.SingleAsync(x => x.LocationCode == "L-001");
        Assert.Equal(before.LogicalId, after.LogicalId);
        Assert.Equal(before.RackLogicalId, after.RackLogicalId);
        Assert.Equal((500, 1000, 600), (after.Width, after.Height, after.Depth));
        Assert.NotEqual(before.Width, after.Width);
        var current = await bindings.OrderBy(x => x.ExternalLocationId).ToArrayAsync();
        Assert.Equal(previous.Select(x => x.Id), current.Select(x => x.Id));
        if (scenario == BindingImport.Swap)
        {
            var second = await locations.SingleAsync(x => x.LocationCode == "L-002");
            Assert.Equal(2, current.Length);
            Assert.Equal(second.LogicalId, previous[0].LocationLogicalId);
            Assert.Equal(after.LogicalId, current[0].LocationLogicalId);
            Assert.Equal(second.LogicalId, current[1].LocationLogicalId);
            Assert.All(current, x => Assert.Equal(SpaceLocationBindingMode.WmsPrimary, x.BindingMode));
        }
        else
        {
            Assert.Equal(SpaceExternalBindingState.Bound, after.ExternalBindingState);
            Assert.Equal(SpaceLocationCodeOrigin.Adopted, after.CodeOrigin);
            Assert.Equal(after.LogicalId, (await db.WmsAdoptions.SingleAsync()).LocationLogicalId);
            Assert.Equal(Identity(Assert.Single(previous)), Identity(Assert.Single(current)));
        }

        async Task Unchanged()
        {
            Assert.Empty(await db.ElementCommandBatches.ToArrayAsync());
            Assert.Empty(await db.ElementCommandRecords.ToArrayAsync());
            Assert.Equal(before.Width, (await locations.SingleAsync(x => x.LogicalId == before.LogicalId)).Width);
            Assert.Equal(previous.Select(Identity), (await bindings.OrderBy(x => x.ExternalLocationId).ToArrayAsync()).Select(Identity));
            Assert.Equal(SpaceSourceState.PreviewReady, (await db.Sources.AsNoTracking().SingleAsync(x => x.Id == request.ExcelSourceId)).State);
        }

        static object Identity(SpaceLocationExternalBinding b) =>
            new { b.Id, b.AdapterId, b.WarehouseCode, b.ExternalLocationId, b.LocationLogicalId, b.BindingMode };
    }

    private static async Task<(SpaceModelVersion, SpaceFloorRevision, SpaceEditLease)> CloneBindingDraft(
        SpaceContext db, SpaceDesignExecution owner, Guid site, BindingImport scenario, ISpaceClock clock)
    {
        var tenant = owner.TenantId;
        var model = SpaceModel.Create(tenant, site);
        db.Add(model);
        await db.SaveChangesAsync();
        var published = SpaceModelVersion.CreateDraft(tenant, model.Id, 1, "已发布库位");
        db.Add(published);
        await db.SaveChangesAsync();
        var floor = SpaceFloorRevision.Create(tenant, published.Id, Guid.NewGuid(), site, 1, "F1", "一楼", 0, 6000);
        var zone = SpaceZoneRevision.Create(tenant, published.Id, Guid.NewGuid(), floor.LogicalId, "Z1", 0, "一区");
        var rack = SpaceRackRevision.Create(tenant, published.Id, Guid.NewGuid(), floor.LogicalId, zone.LogicalId,
            scenario == BindingImport.OtherRack ? "R-OLD" : "R-001");
        rack.ConfigureGeometry(0, 0, 0, 0, 1000, 1200, 5000);
        var level = SpaceRackLevelRevision.Create(tenant, published.Id, Guid.NewGuid(), rack.LogicalId, 1, 0, 800, 1, 2, 1000, 600);
        var bound = scenario is not (BindingImport.Swap or BindingImport.OtherLocation or BindingImport.OtherExternal);
        var first = SpaceLocationRevision.Create(tenant, published.Id, Guid.NewGuid(), floor.LogicalId, rack.LogicalId,
            "L-001", 1, 1, 1, 1000, 800, 600, codeOrigin: bound ? SpaceLocationCodeOrigin.Adopted : SpaceLocationCodeOrigin.Imported,
            externalBindingState: bound ? SpaceExternalBindingState.Bound : SpaceExternalBindingState.Unbound);
        var source = SpaceModelSource.CreateInlineSource(tenant, published.Id, SpaceSourceType.Editor, "原库位", SpaceDesignSampleHash);
        db.AddRange(floor, zone, rack, level, first, source);
        if (bound)
            db.Add(Primary(first, "EXT-001", source));
        if (scenario != BindingImport.Swap)
        {
            var adoption = SpaceWmsAdoption.Discover(tenant, site, "cp6-wms-v1", "WMS", "Fixture", Guid.NewGuid(),
                "EXT-001", scenario == BindingImport.OtherExternal ? "L-OTHER" : "L-001", true, "v1", new string('a', 64), DateTime.UtcNow);
            adoption.Bind(published.Id, bound ? first.LogicalId : Guid.NewGuid(), DateTime.UtcNow);
            db.Add(adoption);
        }
        await db.SaveChangesAsync();
        published.BeginValidation();
        published.MarkReady(SpaceDesignSampleHash, "fixture", SpaceDesignSampleHash);
        published.BeginPublishing();
        published.MarkPublished(owner.ActorId, DateTime.UtcNow);
        model.BeginCutover(Guid.NewGuid());
        model.MarkFrozen();
        model.MarkBootstrapping();
        model.MarkVerified(published);
        model.ActivateDesignV1();
        await db.SaveChangesAsync();
        var draft = SpaceModelVersion.CreateInitializingClone(tenant, model.Id, 2, "重导草稿", published.Id, Guid.NewGuid());
        db.Add(draft);
        model.ReserveDraft(draft);
        await db.SaveChangesAsync();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await using var leases = new EfSpaceJobLeaseStore(db, clock);
            await new EfSpaceVersionCloneProcessor(db, clock, leases).CloneSnapshotAsync(
                new(published.Id, draft.Id, published.ContentHash!, owner.ActorId, DateTime.UtcNow));
            draft.CompleteInitialization(published.ContentRevision);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        var copied = await db.FloorRevisions.SingleAsync(x => x.ModelVersionId == draft.Id);
        var lease = SpaceEditLease.Create(tenant, draft.Id, copied.LogicalId, owner.ActorId, "设计员",
            Guid.NewGuid(), DateTime.UtcNow, TimeSpan.FromMinutes(4));
        db.Add(lease);
        if (scenario == BindingImport.Swap)
        {
            var one = await db.LocationRevisions.SingleAsync(x => x.ModelVersionId == draft.Id);
            var two = SpaceLocationRevision.Create(tenant, draft.Id, Guid.NewGuid(), copied.LogicalId, rack.LogicalId,
                "L-002", 1, 1, 2, 1000, 800, 600);
            var origin = await db.Sources.SingleAsync(x => x.ModelVersionId == draft.Id);
            db.AddRange(two, Primary(one, "EXT-002", origin), Primary(two, "EXT-001", origin));
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (draft, copied, lease);

        SpaceLocationExternalBinding Primary(SpaceLocationRevision location, string external, SpaceModelSource origin) =>
            SpaceLocationExternalBinding.Create(tenant, Guid.NewGuid(), location, "cp6-wms-v1", "WH-01",
                external, SpaceLocationBindingMode.WmsPrimary, origin, "原始绑定");
    }

    private static byte[] BindingWorkbook(string floor, SpaceExcelMappingDefinitionDto definition, BindingImport scenario)
    {
        var bytes = BuildApplyHierarchyWorkbook(floor, definition);
        if (scenario is not (BindingImport.Own or BindingImport.OtherExternal or BindingImport.Swap)) return bytes;
        using var input = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(input);
        Write("Bindings", 0, new() { ["LocationCode"] = "L-001", ["WmsWarehouseCode"] = "WH-01",
            ["ExternalLocationId"] = "EXT-001", ["BindingMode"] = "WmsPrimary" });
        if (scenario == BindingImport.Swap)
        {
            Write("Locations", 1, new() { ["LocationCode"] = "L-002", ["RackCode"] = "R-001", ["ColumnNo"] = "2",
                ["LevelNo"] = "1", ["DepthNo"] = "1", ["LifecycleStatus"] = "Active", ["LocationType"] = "Storage" });
            Write("Bindings", 1, new() { ["LocationCode"] = "L-002", ["WmsWarehouseCode"] = "WH-01",
                ["ExternalLocationId"] = "EXT-002", ["BindingMode"] = "WmsPrimary" });
        }
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();

        void Write(string target, int offset, Dictionary<string, string> values)
        {
            var sheet = definition.Sheets.Single(s => s.TargetSheet == target);
            var worksheet = workbook.Worksheet(sheet.SourceSheet);
            for (var i = 0; i < sheet.Columns.Count; i++)
                if (values.TryGetValue(sheet.Columns[i].TargetField, out var value))
                    worksheet.Cell(sheet.DataStartRow + offset, i + 1).Value = value;
        }
    }
}
