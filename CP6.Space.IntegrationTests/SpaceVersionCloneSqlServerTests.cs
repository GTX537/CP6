using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Xunit.Abstractions;

namespace CP6.Space.IntegrationTests;

[Collection(SpaceSqlServerCollection.Name)]
public sealed partial class SpaceVersionCloneSqlServerTests(SpaceRelationalFixture database, ITestOutputHelper output)
{
    private const string ContentHash =
        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private const string WmsHash =
        "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    [Fact]
    public async Task Warehouse_template_catalog_is_internal_scoped_and_preview_only()
    {
        var execution = new TestExecutionContext(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid());
        var clock = new TestClock();
        await using var context = CreateInMemoryContext(
            execution.TenantId,
            execution.ActorId,
            clock);
        var service = NewDesignService(context, execution, clock);

        var all = await service.GetWarehouseTemplatesAsync(null);
        var system = await service.GetWarehouseTemplatesAsync("system");
        var tenant = await service.GetWarehouseTemplatesAsync("Tenant");
        var template = Assert.Single(all);
        Assert.Single(system);
        Assert.Empty(tenant);

        var preview = await service.PreviewWarehouseTemplateAsync(
            template.Id,
            new PreviewSpaceWarehouseTemplateRequest(
                template.LatestVersion.Id));
        Assert.False(preview.WritesDraft);
        Assert.Equal(template.LatestVersion.ContentHash,
            preview.TemplateContentHash);

        var stale = await Assert.ThrowsAsync<SpaceProblemException>(() =>
            service.PreviewWarehouseTemplateAsync(
                template.Id,
                new PreviewSpaceWarehouseTemplateRequest(Guid.NewGuid())));
        Assert.Equal(
            SpaceErrorCodes.WarehouseTemplateVersionConflict,
            stale.Code);

        var invalidScope = await Assert.ThrowsAsync<SpaceProblemException>(() =>
            service.GetWarehouseTemplatesAsync("SystemOrTenant"));
        Assert.Equal(SpaceErrorCodes.RequestInvalid, invalidScope.Code);

        var externalExecution = execution with
        {
            ActorId = Guid.NewGuid(),
            CorrelationId = Guid.NewGuid(),
            IsExternal = true,
        };
        await using var externalContext = CreateInMemoryContext(
            externalExecution.TenantId,
            externalExecution.ActorId,
            clock);
        var externalService = NewDesignService(
            externalContext,
            externalExecution,
            clock);
        var denied = await Assert.ThrowsAsync<SpaceProblemException>(() =>
            externalService.GetWarehouseTemplatesAsync(null));
        Assert.Equal(SpaceErrorCodes.ExternalSubjectDenied, denied.Code);
    }

    [SqlServerFact]
    public async Task Draft_summary_reports_provenance_audit_times_and_open_blocking_count()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, published) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: false);
            model.BeginCutover(Guid.NewGuid());
            model.MarkFrozen();
            model.MarkBootstrapping();
            model.MarkVerified(published);
            model.ActivateDesignV1();
            await context.SaveChangesAsync();
            var draft = SpaceModelVersion.CreateBlankDraft(
                execution.TenantId,
                model.Id,
                2,
                "Draft summary",
                Guid.NewGuid());
            var publishedClone = SpaceModelVersion.CreateInitializingClone(
                execution.TenantId,
                model.Id,
                3,
                "Published clone summary",
                published.Id,
                Guid.NewGuid());
            model.ReserveDraft(draft);
            var openBlocking = SpaceModelIssue.Create(
                execution.TenantId,
                draft.Id,
                null,
                null,
                SpaceIssueSeverity.Blocking,
                "BLOCKING_OPEN");
            var resolvedBlocking = SpaceModelIssue.Create(
                execution.TenantId,
                draft.Id,
                null,
                null,
                SpaceIssueSeverity.Blocking,
                "BLOCKING_RESOLVED");
            resolvedBlocking.Resolve(Guid.NewGuid());
            var openWarning = SpaceModelIssue.Create(
                execution.TenantId,
                draft.Id,
                null,
                null,
                SpaceIssueSeverity.Warning,
                "WARNING_OPEN");
            context.AddRange(
                draft,
                publishedClone,
                openBlocking,
                resolvedBlocking,
                openWarning);
            await context.SaveChangesAsync();

            var service = NewDesignService(context, execution, clock);
            var detail = await service.GetVersionAsync(draft.Id);
            var publishedCloneDetail = await service.GetVersionAsync(
                publishedClone.Id);
            var listed = Assert.Single((await service.GetVersionsAsync(
                model.SiteId,
                "Draft",
                50,
                cursor: null)).Items);

            foreach (var summary in new[] { detail, listed })
            {
                Assert.Equal(
                    SpaceVersionCreationSources.Blank,
                    summary.CreationSource);
                Assert.Equal(execution.ActorId, summary.CreatedBy);
                Assert.Equal(clock.UtcNow, summary.CreatedAtUtc);
                Assert.Equal(clock.UtcNow, summary.UpdatedAtUtc);
                Assert.Equal(1, summary.OpenBlockingCount);
                Assert.Equal("Draft", summary.Status);
            }
            Assert.Equal(
                SpaceVersionCreationSources.PublishedVersion,
                publishedCloneDetail.CreationSource);
        });
    }

    [Fact]
    public async Task Queued_clone_cancellation_releases_the_reserved_draft()
    {
        var tenantId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var clock = new TestClock();
        await using var context = CreateInMemoryContext(tenantId, actorId, clock);
        var model = SpaceModel.Create(tenantId, Guid.NewGuid());
        var target = SpaceModelVersion.CreateInitializingClone(
            tenantId,
            model.Id,
            2,
            "Cancelled clone",
            Guid.NewGuid(),
            Guid.NewGuid());
        model.ReserveDraft(target);
        var job = SpaceJob.CreateQueued(
            tenantId,
            SpaceJobType.CloneVersion,
            SpaceJobSubjectType.ModelVersion,
            target.Id,
            new string('c', 64),
            new string('d', 64),
            50,
            3,
            actorId,
            clock.UtcNow,
            Guid.NewGuid());
        context.AddRange(model, target, job);
        await context.SaveChangesAsync();

        job.RequestCancellation(actorId, clock.UtcNow);
        await new EfSpaceJobQueue(context).SaveChangesAsync();

        Assert.Equal(SpaceJobStatus.Cancelled, job.Status);
        Assert.Equal(SpaceVersionStatus.Abandoned, target.Status);
        Assert.Null(model.ActiveDraftVersionId);
    }

    [Fact]
    public async Task Published_snapshot_rows_are_immutable_in_the_context()
    {
        var tenantId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var clock = new TestClock();
        await using var context = CreateInMemoryContext(tenantId, actorId, clock);
        var model = SpaceModel.Create(tenantId, Guid.NewGuid());
        var published = SpaceModelVersion.CreateDraft(
            tenantId,
            model.Id,
            1,
            "Published");
        context.AddRange(model, published);
        await context.SaveChangesAsync();
        published.BeginValidation();
        published.MarkReady(ContentHash, "space-v1", WmsHash);
        published.BeginPublishing();
        published.MarkPublished(actorId, clock.UtcNow);
        await context.SaveChangesAsync();

        context.FloorRevisions.Add(
            SpaceFloorRevision.Create(
                tenantId,
                published.Id,
                Guid.NewGuid(),
                model.SiteId,
                1,
                "F1",
                "Floor 1"));

        await Assert.ThrowsAsync<SpaceVersionStateException>(
            () => context.SaveChangesAsync());
    }

    [SqlServerFact]
    public async Task Migration_creates_clone_snapshot_tables_and_column()
    {
        await WithDatabaseAsync(async (context, _, _) =>
        {
            var tableNames = await ReadTableNamesAsync(context);
            Assert.Contains("Space_FloorRevision", tableNames);
            Assert.Contains("Space_ZoneRevision", tableNames);
            Assert.Contains("Space_AisleRevision", tableNames);
            Assert.Contains("Space_RackRevision", tableNames);
            Assert.Contains("Space_RackLevelRevision", tableNames);
            Assert.Contains("Space_LocationRevision", tableNames);
            Assert.Contains("Space_Asset", tableNames);
            Assert.Contains("Space_AssetVersion", tableNames);
            Assert.Contains("Space_ElementRevision", tableNames);
            Assert.Contains("Space_ElementAttribute", tableNames);
            Assert.Contains("Space_LocationExternalBinding", tableNames);
            Assert.Contains("Space_DesignAttribute", tableNames);
            Assert.Contains("Space_UnderlayCalibration", tableNames);

            var cloneColumn = await context.Database
                .SqlQueryRaw<string>(
                    context.Database.IsNpgsql() ?
                    """
                    SELECT attname AS "Value"
                    FROM pg_catalog.pg_attribute
                    WHERE attrelid = 'public."Space_ModelVersion"'::regclass
                      AND attname = 'CloneOperationId'
                      AND attnum > 0 AND NOT attisdropped
                    """ :
                    """
                    SELECT [name] AS [Value]
                    FROM sys.columns
                    WHERE [object_id] = OBJECT_ID('Space_ModelVersion')
                      AND [name] = 'CloneOperationId'
                    """)
                .SingleAsync();
            Assert.Equal("CloneOperationId", cloneColumn);

            var calibrationColumn = await context.Database
                .SqlQueryRaw<string>(
                    context.Database.IsNpgsql() ?
                    """
                    SELECT attname AS "Value"
                    FROM pg_catalog.pg_attribute
                    WHERE attrelid = 'public."Space_FloorRevision"'::regclass
                      AND attname = 'UnderlayCalibrationId'
                      AND attnum > 0 AND NOT attisdropped
                    """ :
                    """
                    SELECT [name] AS [Value]
                    FROM sys.columns
                    WHERE [object_id] = OBJECT_ID('Space_FloorRevision')
                      AND [name] = 'UnderlayCalibrationId'
                    """)
                .SingleAsync();
            Assert.Equal("UnderlayCalibrationId", calibrationColumn);

            var locationTypeColumn = await context.Database
                .SqlQueryRaw<string>(
                    context.Database.IsNpgsql() ?
                    """
                    SELECT attname AS "Value"
                    FROM pg_catalog.pg_attribute
                    WHERE attrelid = 'public."Space_LocationRevision"'::regclass
                      AND attname = 'LocationType'
                      AND attnum > 0 AND NOT attisdropped
                    """ :
                    """
                    SELECT [name] AS [Value]
                    FROM sys.columns
                    WHERE [object_id] = OBJECT_ID('Space_LocationRevision')
                      AND [name] = 'LocationType'
                    """)
                .SingleAsync();
            Assert.Equal("LocationType", locationTypeColumn);
        });
    }

    [SqlServerFact]
    public async Task Blank_mode_creates_an_idempotent_editable_draft_without_published_base()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var model = SpaceModel.Create(execution.TenantId, Guid.NewGuid());
            context.Models.Add(model);
            await context.SaveChangesAsync();

            var operationId = Guid.NewGuid();
            var request = new SpaceBlankVersionRequest(
                model.Id,
                "Blank warehouse",
                operationId,
                new string('a', 64));
            var store = new EfSpaceVersionCloneStore(context, execution, clock);

            var first = await store.StartBlankAsync(request);
            var duplicate = await store.StartBlankAsync(request);

            context.ChangeTracker.Clear();
            var draft = await context.Versions.SingleAsync(
                candidate => candidate.Id == first.ModelVersionId);
            var reloadedModel = await context.Models.SingleAsync(
                candidate => candidate.Id == model.Id);
            var job = await context.Jobs.SingleAsync(
                candidate => candidate.Id == first.JobId);
            var attempt = await context.JobAttempts.SingleAsync(
                candidate => candidate.JobId == job.Id);

            Assert.False(first.Reused);
            Assert.True(duplicate.Reused);
            Assert.Equal(first.ModelVersionId, duplicate.ModelVersionId);
            Assert.Equal(first.JobId, duplicate.JobId);
            Assert.Equal(SpaceVersionStatus.Draft, draft.Status);
            Assert.Null(draft.BasedOnVersionId);
            Assert.Equal(SpaceVersionCreationSource.Blank, draft.CreationSource);
            Assert.Null(draft.SourceTemplateId);
            Assert.Null(draft.SourceTemplateVersionId);
            Assert.Null(draft.SourceTemplateContentHash);
            Assert.Equal(operationId, draft.CloneOperationId);
            Assert.Equal(draft.Id, reloadedModel.ActiveDraftVersionId);
            Assert.Null(reloadedModel.CurrentPublishedVersionId);
            Assert.Equal(SpaceJobType.InitializeVersion, job.JobType);
            Assert.Equal(SpaceJobStatus.Succeeded, job.Status);
            Assert.Equal(SpaceJobAttemptOutcome.Succeeded, attempt.Outcome);
            Assert.Empty(await context.FloorRevisions
                .Where(candidate => candidate.ModelVersionId == draft.Id)
                .ToArrayAsync());
            await Assert.ThrowsAsync<SpaceVersionConflictException>(() =>
                store.StartBlankAsync(request with { Name = "Changed input" }));
        });
    }

    [SqlServerFact]
    public async Task System_template_mode_initializes_every_floor_and_persists_provenance()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, published) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: false);
            model.BeginCutover(Guid.NewGuid());
            model.MarkFrozen();
            model.MarkBootstrapping();
            model.MarkVerified(published);
            model.ActivateDesignV1();
            await context.SaveChangesAsync();
            var service = NewDesignService(context, execution, clock);
            var template = Assert.Single(
                await service.GetWarehouseTemplatesAsync("System"));
            var preview = await service.PreviewWarehouseTemplateAsync(
                template.Id,
                new PreviewSpaceWarehouseTemplateRequest(
                    template.LatestVersion.Id));
            var request = new CreateSpaceVersionRequest(
                "System template warehouse",
                null,
                SpaceVersionCreationSources.SystemTemplate,
                template.Id,
                template.LatestVersion.Id,
                preview.ProposalHash);

            var first = await service.CreateVersionAsync(
                model.SiteId,
                request,
                "system-template-version");
            var replay = await service.CreateVersionAsync(
                model.SiteId,
                request,
                "system-template-version");

            context.ChangeTracker.Clear();
            var version = await context.Versions.SingleAsync(
                candidate => candidate.Id == first.Id);
            Assert.Equal(
                SpaceVersionCreationSource.SystemTemplate,
                version.CreationSource);
            Assert.Equal(template.Id, version.SourceTemplateId);
            Assert.Equal(
                template.LatestVersion.Id,
                version.SourceTemplateVersionId);
            Assert.Equal(
                template.LatestVersion.ContentHash,
                version.SourceTemplateContentHash);
            Assert.Equal(preview.Floors.Count, await context.FloorRevisions
                .CountAsync(candidate => candidate.ModelVersionId == version.Id));
            Assert.Equal(preview.Counts.Zones, await context.ZoneRevisions
                .CountAsync(candidate => candidate.ModelVersionId == version.Id));
            Assert.Equal(preview.Counts.Aisles, await context.AisleRevisions
                .CountAsync(candidate => candidate.ModelVersionId == version.Id));
            Assert.Equal(preview.Counts.Racks, await context.RackRevisions
                .CountAsync(candidate => candidate.ModelVersionId == version.Id));
            Assert.Equal(preview.Counts.Locations, await context.LocationRevisions
                .CountAsync(candidate => candidate.ModelVersionId == version.Id));
            Assert.Equal(preview.Floors.Count, await context.ElementCommandBatches
                .CountAsync(candidate => candidate.ModelVersionId == version.Id));
            Assert.True(replay.IdempotentReplay);
            Assert.Equal(first.Id, replay.Id);

            var draftTemplatePreview =
                await service.PreviewTenantWarehouseTemplateFromDraftAsync(
                    version.Id,
                    new PreviewTenantSpaceWarehouseTemplateFromDraftRequest(
                        version.ContentRevision));
            Assert.Equal(preview.Counts, draftTemplatePreview.Counts);
            Assert.Matches(
                "^[0-9a-f]{64}$",
                draftTemplatePreview.TemplateContentHash);
            Assert.False(draftTemplatePreview.WritesTemplate);

            var tenantTemplate =
                await service.CreateTenantWarehouseTemplateFromDraftAsync(
                    version.Id,
                    new CreateTenantSpaceWarehouseTemplateFromDraftRequest(
                        "ROUNDTRIP-01",
                        "Round-trip tenant template",
                        "Created from the active Draft after explicit preview.",
                        version.ContentRevision,
                        draftTemplatePreview.ProposalHash),
                    "roundtrip-tenant-template");
            Assert.Equal("Tenant", tenantTemplate.Template.Scope);
            Assert.Equal(preview.Counts, tenantTemplate.Template.LatestVersion.Counts);
        });
    }

    [SqlServerFact]
    public async Task Tenant_template_mode_uses_only_the_current_tenant_template_scope()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, published) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: false);
            model.BeginCutover(Guid.NewGuid());
            model.MarkFrozen();
            model.MarkBootstrapping();
            model.MarkVerified(published);
            model.ActivateDesignV1();
            await context.SaveChangesAsync();
            var service = NewDesignService(context, execution, clock);
            var createdTemplate = await service.CreateTenantWarehouseTemplateAsync(
                new CreateTenantSpaceWarehouseTemplateRequest(
                    "TENANT-START-01",
                    "Tenant starter",
                    null,
                    1,
                    [new("floor-1", "F1", "Ground", 1, 0, 10_000, 10_000, 6_000)],
                    [new("zone-1", "floor-1", "STORAGE", "Storage", 0, 0, 10_000, 10_000)],
                    [new("aisle-1", "floor-1", "zone-1", "A01", 0, 5_000, 10_000, 5_000)],
                    [new(
                        "rack-1",
                        "floor-1",
                        "zone-1",
                        "aisle-1",
                        "R01",
                        1_000,
                        1_000,
                        0,
                        0,
                        2_000,
                        1_000,
                        3_000,
                        2,
                        3,
                        1)]),
                "tenant-starter-template");
            var preview = await service.PreviewWarehouseTemplateAsync(
                createdTemplate.Template.Id,
                new PreviewSpaceWarehouseTemplateRequest(
                    createdTemplate.Template.LatestVersion.Id));

            var result = await service.CreateVersionAsync(
                model.SiteId,
                new CreateSpaceVersionRequest(
                    "Tenant template warehouse",
                    null,
                    SpaceVersionCreationSources.TenantTemplate,
                    createdTemplate.Template.Id,
                    createdTemplate.Template.LatestVersion.Id,
                    preview.ProposalHash),
                "tenant-template-version");

            context.ChangeTracker.Clear();
            var version = await context.Versions.SingleAsync(
                candidate => candidate.Id == result.Id);
            Assert.Equal(
                SpaceVersionCreationSource.TenantTemplate,
                version.CreationSource);
            Assert.Equal(1, await context.FloorRevisions.CountAsync(
                candidate => candidate.ModelVersionId == version.Id));
            Assert.Equal(6, await context.LocationRevisions.CountAsync(
                candidate => candidate.ModelVersionId == version.Id));

            var wrongScope = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                service.CreateVersionAsync(
                    model.SiteId,
                    new CreateSpaceVersionRequest(
                        "Wrong scope",
                        null,
                        SpaceVersionCreationSources.SystemTemplate,
                        createdTemplate.Template.Id,
                        createdTemplate.Template.LatestVersion.Id,
                        preview.ProposalHash),
                    "wrong-template-scope"));
            Assert.Equal(SpaceErrorCodes.RequestInvalid, wrongScope.Code);
        });
    }

    [SqlServerFact]
    public async Task Design_v1_blank_create_supports_replay_and_rejects_a_base_version()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, published) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: false);
            model.BeginCutover(Guid.NewGuid());
            model.MarkFrozen();
            model.MarkBootstrapping();
            model.MarkVerified(published);
            model.ActivateDesignV1();
            await context.SaveChangesAsync();
            var service = NewDesignService(context, execution, clock);

            var first = await service.CreateVersionAsync(
                model.SiteId,
                new CreateSpaceVersionRequest("Blank site", null, "Blank"),
                "blank-version-request");
            var replay = await service.CreateVersionAsync(
                model.SiteId,
                new CreateSpaceVersionRequest("Blank site", null, "Blank"),
                "blank-version-request");

            Assert.Equal(SpaceVersionStatus.Draft.ToString(), first.Status);
            Assert.False(first.IdempotentReplay);
            Assert.True(replay.IdempotentReplay);
            Assert.Equal(first.Id, replay.Id);
            Assert.Equal(first.JobId, replay.JobId);
            Assert.Equal(
                SpaceJobStatus.Succeeded,
                (await context.Jobs.SingleAsync(job => job.Id == first.JobId)).Status);

            var invalid = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                service.CreateVersionAsync(
                    model.SiteId,
                    new CreateSpaceVersionRequest(
                        "Invalid blank",
                        Guid.NewGuid(),
                        "Blank"),
                    "invalid-blank-version-request"));
            Assert.Equal(SpaceErrorCodes.RequestInvalid, invalid.Code);
            Assert.Equal(400, invalid.StatusCode);
        });
    }

    [SqlServerFact]
    public async Task Design_v1_floor_creation_is_explicit_idempotent_and_listed()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, published) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: false);
            model.BeginCutover(Guid.NewGuid());
            model.MarkFrozen();
            model.MarkBootstrapping();
            model.MarkVerified(published);
            model.ActivateDesignV1();
            await context.SaveChangesAsync();
            var service = NewDesignService(context, execution, clock);
            var draft = await service.CreateVersionAsync(
                model.SiteId,
                new CreateSpaceVersionRequest("Blank site", null, "Blank"),
                "blank-floor-version");
            var request = new CreateSpaceFloorRequest(
                "F1",
                "Ground floor",
                1,
                125,
                6_000,
                ExpectedContentRevision: 0);

            var first = await service.CreateFloorAsync(
                draft.Id,
                request,
                "create-floor-f1");
            var replay = await service.CreateFloorAsync(
                draft.Id,
                request,
                "create-floor-f1");
            var floors = await service.GetFloorsAsync(draft.Id);
            var scene = await service.GetSceneAsync(
                draft.Id,
                first.Floor.Revision.LogicalId);

            Assert.False(first.IdempotentReplay);
            Assert.True(replay.IdempotentReplay);
            Assert.Equal(first.Floor.Revision.LogicalId, replay.Floor.Revision.LogicalId);
            Assert.Equal(1, first.VersionContentRevision);
            Assert.Equal("F1", first.Floor.FloorCode);
            Assert.Equal("Ground floor", first.Floor.Name);
            Assert.Equal(1, first.Floor.Level);
            Assert.Equal(125, first.Floor.Elevation);
            Assert.Equal(6_000, first.Floor.Height);
            Assert.Equal(0, first.Floor.RevisionNumber);
            Assert.Single(floors);
            Assert.Equal(first.Floor.Revision.LogicalId, floors[0].Revision.LogicalId);
            Assert.Empty(scene.Zones);
            Assert.Empty(scene.Racks);
            Assert.Empty(scene.Locations);
            Assert.Empty(scene.Elements);
            Assert.Equal(1, scene.ContentRevision);

            var reusedKey = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                service.CreateFloorAsync(
                    draft.Id,
                    request with { Name = "Changed" },
                    "create-floor-f1"));
            Assert.Equal(SpaceErrorCodes.IdempotencyConflict, reusedKey.Code);
        });
    }

    [SqlServerFact]
    public async Task Design_v1_floor_creation_fails_closed_on_stale_or_duplicate_input()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, published) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: false);
            model.BeginCutover(Guid.NewGuid());
            model.MarkFrozen();
            model.MarkBootstrapping();
            model.MarkVerified(published);
            model.ActivateDesignV1();
            await context.SaveChangesAsync();
            var service = NewDesignService(context, execution, clock);
            var draft = await service.CreateVersionAsync(
                model.SiteId,
                new CreateSpaceVersionRequest("Blank site", null, "Blank"),
                "blank-floor-fences");
            var request = new CreateSpaceFloorRequest(
                "F1",
                "Ground floor",
                1,
                0,
                6_000,
                ExpectedContentRevision: 0);
            await service.CreateFloorAsync(draft.Id, request, "floor-first");

            var stale = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                service.CreateFloorAsync(
                    draft.Id,
                    request with { FloorCode = "F2", Name = "Second floor" },
                    "floor-stale"));
            Assert.Equal(SpaceErrorCodes.ConcurrencyConflict, stale.Code);

            var duplicate = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                service.CreateFloorAsync(
                    draft.Id,
                    request with
                    {
                        FloorCode = "f1",
                        Name = "Duplicate",
                        ExpectedContentRevision = 1,
                    },
                    "floor-duplicate"));
            Assert.Equal(SpaceErrorCodes.VersionConflict, duplicate.Code);

            context.ChangeTracker.Clear();
            Assert.Single(await context.FloorRevisions
                .Where(candidate => candidate.ModelVersionId == draft.Id)
                .ToArrayAsync());
            Assert.Equal(
                1,
                (await context.Versions.SingleAsync(
                    candidate => candidate.Id == draft.Id)).ContentRevision);
        });
    }

    [SqlServerFact]
    public async Task Design_v1_floor_endpoints_reject_external_principals()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, published) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: false);
            model.BeginCutover(Guid.NewGuid());
            model.MarkFrozen();
            model.MarkBootstrapping();
            model.MarkVerified(published);
            model.ActivateDesignV1();
            var draft = SpaceModelVersion.CreateBlankDraft(
                execution.TenantId,
                model.Id,
                2,
                "External denied",
                Guid.NewGuid());
            model.ReserveDraft(draft);
            context.Versions.Add(draft);
            await context.SaveChangesAsync();

            var externalExecution = new TestExecutionContext(
                execution.TenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                IsExternal: true);
            await using var externalContext = CreateContext(
                context.Database.GetConnectionString()!,
                externalExecution,
                clock);
            var service = NewDesignService(
                externalContext,
                externalExecution,
                clock);

            var read = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                service.GetFloorsAsync(draft.Id));
            var write = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                service.CreateFloorAsync(
                    draft.Id,
                    new CreateSpaceFloorRequest(
                        "F1",
                        "Ground floor",
                        1,
                        0,
                        6_000,
                        ExpectedContentRevision: 0),
                    "external-floor"));

            Assert.Equal(SpaceErrorCodes.ExternalSubjectDenied, read.Code);
            Assert.Equal(SpaceErrorCodes.ExternalSubjectDenied, write.Code);
            Assert.Empty(await context.FloorRevisions
                .Where(candidate => candidate.ModelVersionId == draft.Id)
                .ToArrayAsync());
        });
    }

    [SqlServerFact]
    public async Task Design_v1_concurrent_floor_initialization_allows_one_revision_winner()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, published) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: false);
            model.BeginCutover(Guid.NewGuid());
            model.MarkFrozen();
            model.MarkBootstrapping();
            model.MarkVerified(published);
            model.ActivateDesignV1();
            var draft = SpaceModelVersion.CreateBlankDraft(
                execution.TenantId,
                model.Id,
                2,
                "Concurrent floors",
                Guid.NewGuid());
            model.ReserveDraft(draft);
            context.Versions.Add(draft);
            await context.SaveChangesAsync();

            var connectionString = context.Database.GetConnectionString()!;
            var firstExecution = execution with
            {
                ActorId = Guid.NewGuid(),
                CorrelationId = Guid.NewGuid(),
            };
            var secondExecution = execution with
            {
                ActorId = Guid.NewGuid(),
                CorrelationId = Guid.NewGuid(),
            };
            await using var firstContext = CreateContext(
                connectionString,
                firstExecution,
                clock);
            await using var secondContext = CreateContext(
                connectionString,
                secondExecution,
                clock);
            var firstService = NewDesignService(firstContext, firstExecution, clock);
            var secondService = NewDesignService(secondContext, secondExecution, clock);

            static async Task<string> RunAsync(
                SpaceDesignV1Service service,
                Guid versionId,
                string floorCode,
                string key)
            {
                try
                {
                    await service.CreateFloorAsync(
                        versionId,
                        new CreateSpaceFloorRequest(
                            floorCode,
                            floorCode,
                            1,
                            0,
                            6_000,
                            ExpectedContentRevision: 0),
                        key);
                    return "Succeeded";
                }
                catch (SpaceProblemException exception)
                {
                    return exception.Code;
                }
            }

            var outcomes = await Task.WhenAll(
                RunAsync(firstService, draft.Id, "F1", "concurrent-floor-1"),
                RunAsync(secondService, draft.Id, "F2", "concurrent-floor-2"));

            Assert.Single(outcomes, outcome => outcome == "Succeeded");
            Assert.Single(
                outcomes,
                outcome => outcome == SpaceErrorCodes.ConcurrencyConflict);
            context.ChangeTracker.Clear();
            Assert.Single(await context.FloorRevisions
                .Where(candidate => candidate.ModelVersionId == draft.Id)
                .ToArrayAsync());
        });
    }

    [SqlServerFact]
    public async Task Empty_published_warehouse_clones_to_an_empty_draft()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, published) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: false);
            var started = await StartAndProcessAsync(
                context,
                execution,
                clock,
                model.Id,
                "Empty clone");

            context.ChangeTracker.Clear();
            var target = await context.Versions.SingleAsync(
                version => version.Id == started.Result.ModelVersionId);
            var reloadedModel = await context.Models.SingleAsync(
                candidate => candidate.Id == model.Id);
            var source = await context.Versions.SingleAsync(
                version => version.Id == published.Id);
            var job = await context.Jobs.SingleAsync(
                candidate => candidate.Id == started.Result.JobId);
            Assert.Equal(0, started.Counts.Total);
            Assert.Equal(SpaceVersionStatus.Draft, target.Status);
            Assert.Equal(published.Id, target.BasedOnVersionId);
            Assert.Equal(target.Id, reloadedModel.ActiveDraftVersionId);
            Assert.Equal(published.Id, reloadedModel.CurrentPublishedVersionId);
            Assert.Equal(SpaceVersionStatus.Published, source.Status);
            Assert.Equal(SpaceJobStatus.Succeeded, job.Status);
        });
    }

    [SqlServerFact]
    public async Task Clone_remaps_row_ids_and_preserves_logical_identity()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, published) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: true);
            var sourceFloor = await context.FloorRevisions
                .AsNoTracking()
                .SingleAsync(row => row.ModelVersionId == published.Id);
            var sourceZone = await context.ZoneRevisions
                .AsNoTracking()
                .SingleAsync(row => row.ModelVersionId == published.Id);
            var sourceAisle = await context.AisleRevisions
                .AsNoTracking()
                .SingleAsync(row => row.ModelVersionId == published.Id);
            var sourceRack = await context.RackRevisions
                .AsNoTracking()
                .SingleAsync(row => row.ModelVersionId == published.Id);
            var sourceElement = await context.ElementRevisions
                .AsNoTracking()
                .SingleAsync(row => row.ModelVersionId == published.Id);
            var sourceRackLevel = await context.RackLevelRevisions
                .AsNoTracking()
                .SingleAsync(row => row.ModelVersionId == published.Id);
            var sourceLocation = await context.LocationRevisions
                .AsNoTracking()
                .SingleAsync(row => row.ModelVersionId == published.Id);
            var sourceBinding = await context.LocationExternalBindings
                .AsNoTracking()
                .SingleAsync(row => row.ModelVersionId == published.Id);
            var sourceDesignAttribute = await context.DesignAttributes
                .AsNoTracking()
                .SingleAsync(row => row.ModelVersionId == published.Id);
            var sourceSource = await context.Sources
                .AsNoTracking()
                .SingleAsync(row =>
                    row.ModelVersionId == published.Id &&
                    row.SourceType == SpaceSourceType.Editor);
            var sourceUnderlay = await context.Sources
                .AsNoTracking()
                .SingleAsync(row =>
                    row.ModelVersionId == published.Id &&
                    row.SourceType == SpaceSourceType.Pdf);
            var sourceCalibration = await context.UnderlayCalibrations
                .AsNoTracking()
                .SingleAsync(row => row.ModelVersionId == published.Id);

            var started = await StartAndProcessAsync(
                context,
                execution,
                clock,
                model.Id,
                "Full clone");
            context.ChangeTracker.Clear();

            var targetSource = await context.Sources.SingleAsync(row =>
                row.ModelVersionId == started.Result.ModelVersionId &&
                row.SourceType == SpaceSourceType.Editor);
            var targetUnderlay = await context.Sources.SingleAsync(row =>
                row.ModelVersionId == started.Result.ModelVersionId &&
                row.SourceType == SpaceSourceType.Pdf);
            var targetCalibration =
                await context.UnderlayCalibrations.SingleAsync(
                    row =>
                        row.ModelVersionId ==
                        started.Result.ModelVersionId);
            var targetFloor = await context.FloorRevisions.SingleAsync(
                row => row.ModelVersionId == started.Result.ModelVersionId);
            var targetZone = await context.ZoneRevisions.SingleAsync(
                row => row.ModelVersionId == started.Result.ModelVersionId);
            var targetAisle = await context.AisleRevisions.SingleAsync(
                row => row.ModelVersionId == started.Result.ModelVersionId);
            var targetRack = await context.RackRevisions.SingleAsync(
                row => row.ModelVersionId == started.Result.ModelVersionId);
            var targetElement = await context.ElementRevisions.SingleAsync(
                row => row.ModelVersionId == started.Result.ModelVersionId);
            var targetRackLevel = await context.RackLevelRevisions.SingleAsync(
                row => row.ModelVersionId == started.Result.ModelVersionId);
            var targetAttribute = await context.ElementAttributes.SingleAsync(
                row => row.ModelVersionId == started.Result.ModelVersionId);
            var targetLocation = await context.LocationRevisions.SingleAsync(
                row => row.ModelVersionId == started.Result.ModelVersionId);
            var targetBinding = await context.LocationExternalBindings
                .SingleAsync(
                    row => row.ModelVersionId == started.Result.ModelVersionId);
            var targetDesignAttribute = await context.DesignAttributes
                .SingleAsync(
                    row => row.ModelVersionId == started.Result.ModelVersionId);

            Assert.Equal(12, started.Counts.Total);
            Assert.NotEqual(sourceSource.Id, targetSource.Id);
            Assert.Equal(sourceSource.Sha256, targetSource.Sha256);
            Assert.NotEqual(sourceFloor.Id, targetFloor.Id);
            Assert.Equal(sourceFloor.LogicalId, targetFloor.LogicalId);
            Assert.Equal(targetSource.Id, targetFloor.SourceId);
            Assert.NotEqual(sourceUnderlay.Id, targetUnderlay.Id);
            Assert.Equal(targetUnderlay.Id, targetFloor.UnderlaySourceId);
            Assert.NotEqual(
                sourceCalibration.Id,
                targetCalibration.Id);
            Assert.Equal(
                targetCalibration.Id,
                targetFloor.UnderlayCalibrationId);
            Assert.Equal(
                targetUnderlay.Id,
                targetCalibration.SourceId);
            Assert.Equal(
                sourceCalibration.ValidationErrorMillimeters,
                targetCalibration.ValidationErrorMillimeters);
            Assert.NotEqual(sourceZone.Id, targetZone.Id);
            Assert.Equal(sourceZone.LogicalId, targetZone.LogicalId);
            Assert.Equal(sourceZone.FloorLogicalId, targetZone.FloorLogicalId);
            Assert.Equal(sourceZone.Name, targetZone.Name);
            Assert.NotEqual(sourceAisle.Id, targetAisle.Id);
            Assert.Equal(sourceAisle.LogicalId, targetAisle.LogicalId);
            Assert.Equal(sourceAisle.ZoneLogicalId, targetAisle.ZoneLogicalId);
            Assert.Equal(sourceAisle.Name, targetAisle.Name);
            Assert.NotEqual(sourceRack.Id, targetRack.Id);
            Assert.Equal(sourceRack.LogicalId, targetRack.LogicalId);
            Assert.Equal(sourceRack.FloorLogicalId, targetRack.FloorLogicalId);
            Assert.Equal(sourceRack.ZoneLogicalId, targetRack.ZoneLogicalId);
            Assert.Equal(sourceRack.AisleLogicalId, targetRack.AisleLogicalId);
            Assert.Equal(sourceRack.Name, targetRack.Name);
            Assert.Equal(sourceRack.RackType, targetRack.RackType);
            Assert.NotEqual(sourceElement.Id, targetElement.Id);
            Assert.Equal(sourceElement.LogicalId, targetElement.LogicalId);
            Assert.Equal(sourceElement.ModelAssetId, targetElement.ModelAssetId);
            Assert.Equal(
                sourceElement.ModelAssetScope,
                targetElement.ModelAssetScope);
            Assert.Equal(
                sourceElement.ModelAssetOwnerTenantId,
                targetElement.ModelAssetOwnerTenantId);
            Assert.Equal(sourceRackLevel.LogicalId, targetRackLevel.LogicalId);
            Assert.Equal(sourceRackLevel.BeamHeight, targetRackLevel.BeamHeight);
            Assert.Equal(sourceRackLevel.MaxLoad, targetRackLevel.MaxLoad);
            Assert.Equal(targetElement.Id, targetAttribute.ElementRevisionId);
            Assert.NotEqual(sourceLocation.Id, targetLocation.Id);
            Assert.Equal(sourceLocation.LogicalId, targetLocation.LogicalId);
            Assert.Equal(SpaceLocationTypes.Storage,
                targetLocation.LocationType);
            Assert.NotEqual(sourceBinding.Id, targetBinding.Id);
            Assert.Equal(sourceBinding.LocationLogicalId,
                targetBinding.LocationLogicalId);
            Assert.Equal(targetSource.Id, targetBinding.SourceId);
            Assert.Equal(sourceBinding.ExternalLocationId,
                targetBinding.ExternalLocationId);
            Assert.NotEqual(sourceDesignAttribute.Id,
                targetDesignAttribute.Id);
            Assert.Equal(sourceDesignAttribute.ObjectLogicalId,
                targetDesignAttribute.ObjectLogicalId);
            Assert.Equal(targetSource.Id, targetDesignAttribute.SourceId);
            Assert.Equal(sourceDesignAttribute.Value,
                targetDesignAttribute.Value);
        });
    }

    [SqlServerFact]
    public async Task Duplicate_operation_returns_the_same_reservation_and_job()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, _) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: false);
            var operationId = Guid.NewGuid();
            var store = new EfSpaceVersionCloneStore(context, execution, clock);
            var request = new SpaceVersionCloneRequest(
                model.Id,
                "Idempotent clone",
                operationId);

            var first = await store.StartAsync(request);
            var duplicate = await store.StartAsync(request);

            Assert.False(first.Reused);
            Assert.True(duplicate.Reused);
            Assert.Equal(first.ModelVersionId, duplicate.ModelVersionId);
            Assert.Equal(first.JobId, duplicate.JobId);
            Assert.Single(await context.Versions.Where(
                version => version.CloneOperationId == operationId).ToListAsync());
            await Assert.ThrowsAsync<SpaceVersionConflictException>(() =>
                store.StartAsync(request with { Name = "Different input" }));
        });
    }

    [SqlServerFact]
    public async Task Planning_scenario_clones_pinned_history_without_taking_production_pointers()
    {
        await WithDatabaseAsync(async (context, execution, clock) =>
        {
            var (model, originalPublished) = await SeedPublishedAsync(
                context,
                execution.ActorId,
                includeSnapshot: true);
            var service = new SpacePlanningScenarioService(
                context,
                execution,
                clock,
                new TestAccess(model.SiteId));
            var branch = await service.CreateBranchAsync(
                model.SiteId,
                Guid.NewGuid(),
                new CreateSpacePlanningScenarioBranchRequest(
                    originalPublished.Id,
                    "Peak season"));

            var replacement = SpaceModelVersion.CreateDraft(
                execution.TenantId,
                model.Id,
                3,
                "Production v2");
            replacement.BeginValidation();
            replacement.MarkReady(ContentHash, "space-v1", WmsHash);
            replacement.BeginPublishing();
            replacement.MarkPublished(execution.ActorId, clock.UtcNow);
            originalPublished.MarkSuperseded();
            model.SetPublishedVersion(replacement, ContentHash);
            context.Versions.Add(replacement);
            await context.SaveChangesAsync();

            var leaseStore = new EfSpaceJobLeaseStore(context, clock);
            var processor = new EfSpaceVersionCloneProcessor(
                context,
                clock,
                leaseStore,
                await SpaceWorkerWriteAuthority.GrantAsync(database, execution, SpaceJobType.CloneVersion));
            var lease = await leaseStore.TryClaimNextAsync(
                "scenario-clone-worker",
                SpaceVersionCloneContract.ProcessorVersion,
                TimeSpan.FromMinutes(2));
            Assert.NotNull(lease);
            await processor.ProcessAsync(lease!);

            context.ChangeTracker.Clear();
            var scenario = await context.Versions.SingleAsync(
                value => value.Id == branch.Branch.ScenarioVersionId);
            var reloadedModel = await context.Models.SingleAsync(
                value => value.Id == model.Id);
            var result = await service.GetBranchAsync(
                model.SiteId,
                branch.Branch.BranchId);

            Assert.Equal(
                SpaceModelVersionPurpose.PlanningScenario,
                scenario.Purpose);
            Assert.Equal(SpaceVersionStatus.Draft, scenario.Status);
            Assert.Equal(originalPublished.Id, scenario.BasedOnVersionId);
            Assert.Equal("Ready", result.BranchStatus);
            Assert.Null(reloadedModel.ActiveDraftVersionId);
            Assert.Equal(
                replacement.Id,
                reloadedModel.CurrentPublishedVersionId);
            Assert.Single(await context.FloorRevisions
                .Where(value => value.ModelVersionId == scenario.Id)
                .ToArrayAsync());
        });
    }

    private async Task<(
        SpaceVersionCloneStartResult Result,
        SpaceVersionCloneCounts Counts)> StartAndProcessAsync(
        SpaceContext context,
        TestExecutionContext execution,
        TestClock clock,
        Guid modelId,
        string name)
    {
        var result = await new EfSpaceVersionCloneStore(context, execution, clock)
            .StartAsync(
                new SpaceVersionCloneRequest(modelId, name, Guid.NewGuid()));
        var leaseStore = new EfSpaceJobLeaseStore(context, clock);
        var lease = await leaseStore.TryClaimNextAsync(
            "clone-worker",
            SpaceVersionCloneContract.ProcessorVersion,
            TimeSpan.FromMinutes(2));
        var counts = await new EfSpaceVersionCloneProcessor(
                context,
                clock,
                leaseStore,
                await SpaceWorkerWriteAuthority.GrantAsync(database, execution, SpaceJobType.CloneVersion))
            .ProcessAsync(lease!);
        return (result, counts);
    }

    private static async Task<(SpaceModel Model, SpaceModelVersion Published)>
        SeedPublishedAsync(
            SpaceContext context,
            Guid actorId,
            bool includeSnapshot)
    {
        var tenantId = context.CurrentTenantId;
        var model = SpaceModel.Create(tenantId, Guid.NewGuid());
        context.Models.Add(model);
        await context.SaveChangesAsync();
        var version = SpaceModelVersion.CreateDraft(
            tenantId,
            model.Id,
            1,
            "Published");
        context.Versions.Add(version);

        if (includeSnapshot)
        {
            var source = SpaceModelSource.CreateInlineSource(
                tenantId,
                version.Id,
                SpaceSourceType.Editor,
                "Editor",
                new string('c', 64));
            var floor = SpaceFloorRevision.Create(
                tenantId,
                version.Id,
                Guid.NewGuid(),
                model.SiteId,
                1,
                "F1",
                "Floor 1");
            floor.AttachSource(source, "editor:floor-1");
            var underlayFile = SpaceFile.CreateUploading(
                Guid.NewGuid(),
                tenantId,
                $"quarantine/{Guid.NewGuid():N}",
                "underlay.pdf",
                "application/pdf",
                SpaceFileRetentionClass.Source,
                DateTime.UtcNow.AddDays(30));
            underlayFile.CompleteQuarantine(
                "application/pdf",
                ".pdf",
                128,
                new string('d', 64));
            underlayFile.BeginScanning();
            underlayFile.MarkClean("test-av", "v1");
            var underlaySource = SpaceModelSource.CreateFileSource(
                tenantId,
                version.Id,
                SpaceSourceType.Pdf,
                underlayFile,
                "Underlay");
            floor.AttachUnderlay(underlaySource);
            var calibration = SpaceUnderlayCalibration.Create(
                tenantId,
                version.Id,
                floor.LogicalId,
                underlaySource.Id,
                pageNumber: 1,
                pixelWidth: 1_000,
                pixelHeight: 500,
                new SpaceCalibrationPoint(0, 500, 1_000, 2_000),
                new SpaceCalibrationPoint(100, 500, 2_000, 2_000),
                new SpaceCalibrationPoint(0, 400, 1_000, 3_000),
                minimumErrorThresholdMillimeters: 50,
                relativeErrorTolerance: 0.002m);
            floor.ApplyUnderlayCalibration(
                underlaySource,
                calibration);
            var zone = SpaceZoneRevision.Create(
                tenantId,
                version.Id,
                Guid.NewGuid(),
                floor.LogicalId,
                "Z1",
                0,
                "Picking zone");
            var aisle = SpaceAisleRevision.Create(
                tenantId,
                version.Id,
                Guid.NewGuid(),
                zone.LogicalId,
                "A1",
                0,
                "Main aisle");
            var rack = SpaceRackRevision.Create(
                tenantId,
                version.Id,
                Guid.NewGuid(),
                floor.LogicalId,
                zone.LogicalId,
                "R1",
                aisle.LogicalId,
                "Primary rack",
                "Selective");
            rack.ConfigureGeometry(100, 200, 0, 90, 1000, 800, 5000);
            var rackLevel = SpaceRackLevelRevision.Create(
                tenantId,
                version.Id,
                Guid.NewGuid(),
                rack.LogicalId,
                1,
                0,
                1000,
                1,
                1,
                1000,
                800,
                maxLoad: 1250.5m,
                beamHeight: 100);
            var location = SpaceLocationRevision.Create(
                tenantId,
                version.Id,
                Guid.NewGuid(),
                floor.LogicalId,
                rack.LogicalId,
                "F1-R1-01",
                1,
                1,
                1,
                1000,
                1000,
                800,
                locationType: SpaceLocationTypes.Storage);
            var locationBinding = SpaceLocationExternalBinding.Create(
                tenantId,
                Guid.NewGuid(),
                location,
                "cp6-wms-v1",
                "WH-01",
                "EXT-F1-R1-01",
                SpaceLocationBindingMode.WmsPrimary,
                source,
                "Bindings!2");
            var designAttribute = SpaceDesignAttribute.Create(
                tenantId,
                Guid.NewGuid(),
                version.Id,
                SpaceDesignAttributeObjectTypes.Location,
                location.LogicalId,
                SpaceDesignAttributeNamespaces.Custom,
                "TemperatureClass",
                "Ambient",
                null,
                source,
                "Attributes!2");
            var element = SpaceElementRevision.Create(
                tenantId,
                version.Id,
                Guid.NewGuid(),
                floor.LogicalId,
                "Column",
                """{"schemaVersion":1,"kind":"box","width":200,"height":3000,"depth":200}""");
            var asset = SpaceAsset.CreateSystem(
                $"SYS-COLUMN-{Guid.NewGuid():N}",
                "System Column",
                "Structure",
                null,
                actorId,
                DateTime.UtcNow);
            var assetVersion = SpaceAssetVersion.CreateReady(
                asset,
                1,
                SpaceAssetFormat.Glb,
                "{}",
                "assets/column.png",
                "assets/column.glb",
                new string('c', 64),
                actorId,
                DateTime.UtcNow);
            element.AttachAsset(assetVersion);
            element.ConfigurePlacement(0, 0, 0, 0, 200, 3000, 200);
            var attribute = SpaceElementAttribute.Create(
                tenantId,
                element,
                "warehouse",
                "fireRating",
                "String",
                "2h");
            context.AddRange(
                source,
                underlayFile,
                underlaySource,
                calibration,
                floor,
                zone,
                aisle,
                rack,
                rackLevel,
                location,
                locationBinding,
                designAttribute,
                asset,
                assetVersion,
                element,
                attribute);
        }

        await context.SaveChangesAsync();
        version.BeginValidation();
        version.MarkReady(ContentHash, "space-v1", WmsHash);
        version.BeginPublishing();
        version.MarkPublished(actorId, DateTime.UtcNow);
        await context.SaveChangesAsync();
        model.SetPublishedVersion(version, ContentHash);
        await context.SaveChangesAsync();
        return (model, version);
    }

    private static async Task<IReadOnlyList<string>> ReadTableNamesAsync(
        SpaceContext context)
    {
        await context.Database.OpenConnectionAsync();
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = context.Database.IsNpgsql() ?
            """
            SELECT c.relname AS "Value"
            FROM pg_catalog.pg_class c
            INNER JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p')
            ORDER BY c.relname
            """ :
            "SELECT [name] FROM sys.tables ORDER BY [name]";
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result.Add(reader.GetString(0));
        return result;
    }

    private static SpaceDesignV1Service NewDesignService(
        SpaceContext context,
        TestExecutionContext execution,
        TestClock clock)
    {
        var cloneStore = new EfSpaceVersionCloneStore(context, execution, clock);
        return new SpaceDesignV1Service(
            context,
            execution,
            clock,
            new TestCursorCodec(),
            new TestAccessEvaluator(),
            new SpaceVersionCloneCoordinator(execution, cloneStore),
            new SpaceSourceCoordinator(execution));
    }

    private async Task WithDatabaseAsync(
        Func<SpaceContext, TestExecutionContext, TestClock, Task> action)
    {
        if (SpaceRelationalFixture.IsSelected)
        {
            database.WriteSetupEvidence(output);
            var ownedExecution = new TestExecutionContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var ownedClock = new TestClock();
            await using var ownedContext = CreateContext(database.ConnectionString, ownedExecution, ownedClock);
            await action(ownedContext, ownedExecution, ownedClock);
            return;
        }

        var baseConnection = Environment.GetEnvironmentVariable(
            SqlServerFactAttribute.EnvVar)!;
        var connectionString = new SqlConnectionStringBuilder(baseConnection)
        {
            InitialCatalog = $"CP6SpaceClone_{Guid.NewGuid():N}",
            TrustServerCertificate = true,
        }.ConnectionString;
        var execution = new TestExecutionContext(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid());
        var clock = new TestClock();
        await using var context = CreateContext(
            connectionString,
            execution,
            clock);
        try
        {
            await context.Database.MigrateAsync();
            await action(context, execution, clock);
        }
        finally
        {
            await context.Database.EnsureDeletedAsync();
        }
    }

    private SpaceContext CreateContext(
        string connectionString,
        TestExecutionContext execution,
        TestClock clock,
        params IInterceptor[] interceptors)
    {
        if (SpaceRelationalFixture.IsSelected)
        {
            Assert.True(string.Equals(database.ConnectionString, connectionString, StringComparison.Ordinal),
                "Selected Space contexts must use the fixture-owned connection.");
            return database.CreateSpaceContext(execution, clock,
                [new SpaceNativeFailureObserver(database.Database.Provider, output.WriteLine, "clone-business"), .. interceptors]);
        }

        var options = new DbContextOptionsBuilder<SpaceContext>()
            .UseSqlServer(
                connectionString,
                sql => sql.MigrationsHistoryTable(SpaceContext.MigrationsHistoryTable))
            .AddInterceptors(interceptors)
            .Options;
        return new SpaceContext(options, execution, clock);
    }

    private static SpaceContext CreateInMemoryContext(
        Guid tenantId,
        Guid actorId,
        TestClock clock)
    {
        var options = new DbContextOptionsBuilder<SpaceContext>()
            .UseInMemoryDatabase(
                Guid.NewGuid().ToString("N"),
                SpaceTestDatabaseRoots.InMemory)
            .Options;
        return new SpaceContext(
            options,
            new TestExecutionContext(tenantId, actorId, Guid.NewGuid()),
            clock);
    }

    private sealed record TestExecutionContext(
        Guid TenantId,
        Guid ActorId,
        Guid CorrelationId,
        bool IsExternal = false)
        : ISpaceExecutionContext, ISpaceCorrelationContext;

    private sealed class TestAccess(Guid expectedSiteId)
        : ISpaceDesignAccessEvaluator
    {
        public void EnsureSiteAccess(Guid siteId, bool write) =>
            Assert.Equal(expectedSiteId, siteId);
    }

    private sealed class TestClock : ISpaceClock
    {
        // Both native providers preserve this microsecond precision exactly.
        public DateTime UtcNow { get; } =
            new(DateTime.UtcNow.Ticks / 10 * 10, DateTimeKind.Utc);
    }

    private sealed class TestAccessEvaluator : ISpaceDesignAccessEvaluator
    {
        public void EnsureSiteAccess(Guid siteId, bool write)
        {
        }
    }

    private sealed class TestCursorCodec : ISpaceCursorCodec
    {
        public string Encode(SpaceCursorState state) =>
            throw new NotSupportedException();

        public SpaceCursorState Decode(
            string cursor,
            string expectedResource,
            string expectedFilterHash) =>
            throw new NotSupportedException();
    }
}
