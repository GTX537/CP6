using System.Text.Json;
using ClosedXML.Excel;
using CP6.Entity.DomainModels.Sys;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.WebApi.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedApply_mixed_decisions_two_editors_retry_and_lost_ack() =>
        ExerciseReviewedImport(ReviewProbe.Mixed);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedApply_incomplete_stale_revoked_template_and_freeze_never_queue() =>
        ExerciseReviewedImport(ReviewProbe.Gates);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedApply_second_command_failure_rolls_back_all_rows() =>
        ExerciseReviewedImport(ReviewProbe.Rollback);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedApply_newer_review_blocks_worker_and_source_change_blocks_confirmation() =>
        ExerciseReviewedImport(ReviewProbe.Successor);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedGuard_rejected_rack_cannot_omit_bound_location() =>
        ExerciseReviewedImport(ReviewProbe.Protected);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedGuard_missing_level_identifies_rack_before_queue() =>
        ExerciseReviewedImport(ReviewProbe.Missing);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedGuard_draft_revision_changes_after_review() =>
        ExerciseReviewedImport(ReviewProbe.Draft);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedGuard_reviewer_loses_access_after_queue() =>
        ExerciseReviewedImport(ReviewProbe.Revoked);

    private enum ReviewProbe { Mixed, Gates, Rollback, Successor, Protected, Missing, Draft, Revoked }

    private async Task ExerciseReviewedImport(ReviewProbe probe)
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        await GrantSpaceDesignActions(writer, "model:read", "model:edit", "model:publish");
        var other = new Sys_User { UserName = "review-editor", RoleId = 72 };
        writer.Db.Sys_Users.Add(other);
        await writer.Db.SaveChangesAsync();
        var owner = new SpaceDesignExecution(writer.Tenant, writer.User);
        var peer = new SpaceDesignExecution(writer.Tenant, other.Id);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, owner);
        await using var reviewer = SpaceDesignContext(connection, peer);
        await db.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(db, owner, site);
        var zone = SpaceZoneRevision.Create(writer.Tenant, version.Id, Guid.NewGuid(), floor.LogicalId, "Z1", 0, "一区");
        var rack = SpaceRackRevision.Create(writer.Tenant, version.Id, Guid.NewGuid(), floor.LogicalId, zone.LogicalId, "R-002");
        rack.ConfigureGeometry(2400, 0, 0, 0, 1000, 1200, 5000);
        var asset = SpaceAsset.CreateTenant(writer.Tenant, "PIN", "原货架模板", "Rack", null, writer.User, DateTime.UtcNow);
        var firstVersion = SpaceAssetVersion.CreateReady(asset, 1, SpaceAssetFormat.Parametric, "{}", null, null,
            new string('a', 64), writer.User, DateTime.UtcNow);
        db.AddRange(zone, rack, asset, firstVersion);
        if (probe == ReviewProbe.Protected)
        {
            db.Add(SpaceRackLevelRevision.Create(writer.Tenant, version.Id, Guid.NewGuid(), rack.LogicalId,
                1, 0, 800, 1, 2, 1000, 600));
            db.Add(SpaceLocationRevision.Create(writer.Tenant, version.Id, Guid.NewGuid(), floor.LogicalId,
                rack.LogicalId, "L-002", 1, 1, 1, 1000, 800, 600, codeOrigin: SpaceLocationCodeOrigin.Adopted,
                externalBindingState: SpaceExternalBindingState.Bound));
        }
        await db.SaveChangesAsync();
        var store = new FileSystemSpaceFileStore(new SpaceFileStorageOptions { RootPath = NewUnderlayFileRoot() });
        var clock = new SystemSpaceClock();
        var mappings = new SpaceExcelMappingService(db, owner, clock);
        using var core = ImportCore(connection);
        var workerAuthority = new SpaceArtifactWriteAuthority(core.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        using var services = new ServiceCollection().AddSingleton<ISpaceFileStore>(store)
            .AddSingleton<ISpaceQuarantineStore>(store).AddSingleton<ISpaceExcelMappingService>(mappings)
            .AddSingleton<ISpaceArtifactWriteAuthority>(workerAuthority)
            .AddSingleton<ISpaceImportQualification, SimulatedImportQualification>().BuildServiceProvider();
        var profile = await mappings.GetProfileAsync(SpaceExcelMappingService.SystemStandardProfileId, 1);
        var data = ReviewedWorkbook(floor.FloorCode, profile.Definition, probe == ReviewProbe.Missing);
        var request = await SeedExcelCadPreviewReady(db, owner, version, floor, store, profile, data, seedZone: false);
        var access = new UnderlayTestSiteAccess(site);
        var authority = new ImportAuthority(writer.User);
        var matches = new SpaceExcelCadMatchService(db, owner, access, new ImportCursor(), services, clock, authority);
        var reviews = new SpaceExcelCadMatchService(reviewer, peer, access, new ImportCursor(), services, clock,
            new ImportAuthority(other.Id));
        var reader = new OpenXmlSpaceExcelWorkbookReader();
        var matcher = new SpaceExcelCadMatchJobStepExecutor(db, services, reader, mappings, workerAuthority);
        var apply = new SpaceExcelCadApplyService(db, owner, access, services, clock, authority);
        var parent = await Produce((await matches.StartAsync(version.Id, request, "start")).JobId);
        var first = await Decide(parent, "R-001", "Accept");
        var second = await Decide(first, "R-002", "Correct", 2750);
        if (probe == ReviewProbe.Gates)
        {
            await Refuse(second, "R-003");
            Assert.False((await Read(second.JobId)).CanConfirm);
        }
        var last = await Decide(second, "R-003", "Reject");
        if (probe is ReviewProbe.Protected or ReviewProbe.Missing or ReviewProbe.Draft)
        {
            if (probe == ReviewProbe.Protected)
            {
                last = await Decide(last, "R-002", "Reject");
                await Refuse(last, "L-002");
                var bound = await db.LocationRevisions.AsNoTracking().SingleAsync();
                Assert.Equal(SpaceExternalBindingState.Bound, bound.ExternalBindingState);
            }
            else if (probe == ReviewProbe.Draft)
            {
                (await db.Versions.SingleAsync(x => x.Id == version.Id)).TouchContent();
                await db.SaveChangesAsync();
                db.ChangeTracker.Clear();
                await Refuse(last, "草稿");
            }
            else await Refuse(last, "R-002");
            Assert.False((await Read(last.JobId)).CanConfirm);
            Assert.False(await db.Jobs.AnyAsync(j => j.JobType == SpaceJobType.ExcelCadApply));
            Assert.False(await db.ElementCommandBatches.AnyAsync());
            return;
        }
        if (probe == ReviewProbe.Gates)
        {
            await Refuse(parent, "后继");
            await Refuse(second, "后继");
            other.Enable = false;
            await writer.Db.SaveChangesAsync();
            await Refuse(last, "审核人");
            Assert.Equal(422, (await Assert.ThrowsAsync<SpaceProblemException>(() => Confirm(last))).StatusCode);
            Assert.False((await Read(last.JobId)).CanConfirm);
            other.Enable = true;
            await writer.Db.SaveChangesAsync();
            Assert.True((await Read(last.JobId)).CanConfirm);
            db.Add(SpaceAssetVersion.CreateReady(asset, 2, SpaceAssetFormat.Parametric, "{}", null, null,
                new string('b', 64), writer.User, DateTime.UtcNow));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Refuse(last, "模板");
            Assert.False((await Read(last.JobId)).CanConfirm);
            await Freezer(writer).FreezeAsync(await ReadyInput(writer, db, site, version.Id));
            var frozen = await Assert.ThrowsAsync<SpaceProblemException>(() => Confirm(last));
            Assert.Equal("SOURCE_VERSION_FROZEN", frozen.Code);
            Assert.False(await db.Jobs.AnyAsync(j => j.JobType == SpaceJobType.ExcelCadApply));
            await Unchanged();
            return;
        }

        Assert.True(last.CanConfirm);
        Assert.False((await Read(first.JobId)).CanConfirm);
        var confirmation = Request(last);
        if (probe == ReviewProbe.Mixed)
        {
            var lost = new UnderlayCommitFault { Armed = true };
            var retry = new RetryApplyAuthority(authority);
            await using var interrupted = new SpaceContext(new DbContextOptionsBuilder<SpaceContext>()
                .UseNpgsql(connection).AddInterceptors(lost).Options, owner, clock);
            var winner = new SpaceExcelCadApplyService(interrupted, owner, access, services, clock, retry);
            var competitor = new SpaceExcelCadApplyService(reviewer, peer, access, services, clock, new ImportAuthority(other.Id));
            var a = Assert.ThrowsAsync<SpaceProblemException>(() =>
                winner.ConfirmAsync(version.Id, last.JobId, confirmation, "confirm"));
            var b = Assert.ThrowsAsync<SpaceProblemException>(() =>
                competitor.ConfirmAsync(version.Id, last.JobId, confirmation, "other"));
            await Task.WhenAll(a, b);
            Assert.Equal("FIXTURE_UPLOAD_INTERRUPTED", (await a).Code);
            Assert.Equal(SpaceErrorCodes.EditLeaseLost, (await b).Code);
            Assert.Equal(2, retry.Commits);
        }
        var queued = await Confirm(last);
        Assert.Equal(probe == ReviewProbe.Mixed, queued.IdempotentReplay);
        Assert.Equal(queued.ApplyJobId, (await Confirm(last)).ApplyJobId);
        var job = await db.Jobs.AsNoTracking().SingleAsync(x => x.JobType == SpaceJobType.ExcelCadApply);
        Assert.Equal(queued.ApplyJobId, job.Id);
        var decisions = last.ImportPreview!.Reviews;
        Assert.Equal(new[] { "Accept", "Correct", "Reject" }, decisions.Select(x => x.Decision));
        Assert.All(decisions, x => Assert.Equal(other.Id, x.ActorId));
        using var payload = JsonDocument.Parse(job.PayloadJson);
        Assert.Equal(4, payload.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(decisions.ToArray(), payload.RootElement.GetProperty("pinned").GetProperty("reviews")
            .Deserialize<SpaceImportReviewV1[]>(ExcelCadJson));
        if (probe == ReviewProbe.Mixed)
        {
            var pending = await apply.GetAsync(version.Id, last.JobId, job.Id);
            Assert.Null(pending.Result);
            Assert.Equal(decisions.ToArray(), JsonSerializer.SerializeToElement(pending, ExcelCadJson)
                .GetProperty("reviews").Deserialize<SpaceImportReviewV1[]>(ExcelCadJson));
            // 即使作业正文和输入摘要被一起替换，也不能把另一份决定显示成已受理的审核。
            var altered = JsonSerializer.Deserialize<SpaceExcelCadApplyJobPayload>(job.PayloadJson, ExcelCadJson)!;
            var changes = decisions.ToArray();
            changes[1] = changes[1] with { Reason = "另一份决定" };
            var json = JsonSerializer.Serialize(altered with { Pinned = altered.Pinned! with { Reviews = changes } }, ExcelCadJson);
            try
            {
                await SetPayload(json, ExcelCadHash(System.Text.Encoding.UTF8.GetBytes(json)));
                var mismatch = await Assert.ThrowsAsync<SpaceProblemException>(() => apply.GetAsync(version.Id, last.JobId, job.Id));
                Assert.Equal(SpaceErrorCodes.ExcelCadApplyArtifactInvalid, mismatch.Code);
            }
            finally { await SetPayload(job.PayloadJson, job.InputHash); }

            Task SetPayload(string value, string hash) => db.Database.ExecuteSqlAsync($"""
                UPDATE public."Space_Job" SET "PayloadJson"={value},"InputHash"={hash}
                WHERE "TenantId"={writer.Tenant} AND "Id"={job.Id}
                """);
        }
        var fault = new SecondReviewedCommandFailure();
        await using var workerDb = new SpaceContext(new DbContextOptionsBuilder<SpaceContext>()
            .UseNpgsql(connection).AddInterceptors(fault).Options, owner, clock);
        var executor = new SpaceExcelCadApplyJobStepExecutor(workerDb, services, reader,
            new SpaceExcelMappingService(workerDb, owner, clock), clock, workerAuthority);
        Task Execute() => RunExcelCadFixtureStep(workerDb, job.Id, SpaceExcelCadApplyJobProcessor.Version,
            SpaceExcelCadApplyJobProcessor.ApplyConfirmedArtifact, executor.ExecuteAsync);
        if (probe == ReviewProbe.Revoked)
        {
            other.Enable = false;
            await writer.Db.SaveChangesAsync();
            var error = await Assert.ThrowsAsync<SpaceJobProcessingException>(Execute);
            Assert.Contains("审核人", error.Message);
            Assert.Equal("SPACE_DESIGN_ACCESS_REVOKED", error.ErrorCode);
            await Unchanged();
            return;
        }
        if (probe == ReviewProbe.Rollback)
        {
            fault.Armed = true;
            var error = await Assert.ThrowsAsync<SpaceJobProcessingException>(Execute);
            Assert.True(fault.Fired);
            Assert.Equal(SpaceErrorCodes.ConcurrencyConflict, error.ErrorCode);
            await Unchanged();
            Assert.Null((await apply.GetAsync(version.Id, last.JobId, job.Id)).Result);
            return;
        }
        if (probe == ReviewProbe.Successor)
        {
            var newer = await Decide(last, "R-002", "Correct", 3110);
            var error = await Assert.ThrowsAsync<SpaceJobProcessingException>(Execute);
            Assert.Contains("后继", error.Message);
            var cad = await db.Sources.SingleAsync(s => s.Id == request.CadSourceId);
            cad.ConfigureImport("changed", cad.MappingProfileId, cad.MappingProfileVersion, cad.Unit,
                cad.ScaleToMillimeters, cad.TransformJson);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await Refuse(newer, "CAD");
            await Unchanged();
            return;
        }
        await Execute();
        var receipt = await apply.GetAsync(version.Id, last.JobId, job.Id);
        Assert.Equal(queued.CommandBatchId, receipt.Result?.CommandBatchId);
        Assert.Equal(1, receipt.Result!.CreatedRackCount);
        Assert.Equal(1, receipt.Result.UpdatedRackCount);
        Assert.Equal(decisions.ToArray(), JsonSerializer.SerializeToElement(receipt, ExcelCadJson)
            .GetProperty("reviews").Deserialize<SpaceImportReviewV1[]>(ExcelCadJson));
        var saved = await db.RackRevisions.AsNoTracking().OrderBy(r => r.RackCode).ToArrayAsync();
        Assert.Equal(new[] { "R-001", "R-002" }, saved.Select(r => r.RackCode));
        Assert.Equal(firstVersion.Id, saved[0].TemplateVersionId);
        Assert.Equal((rack.LogicalId, 2750, 30), (saved[1].LogicalId, saved[1].X, saved[1].Y));
        Assert.Equal(2, await db.RackLevelRevisions.CountAsync());
        Assert.Equal(new[] { "L-001", "L-002" }, await db.LocationRevisions.OrderBy(l => l.LocationCode)
            .Select(l => l.LocationCode).ToArrayAsync());
        Assert.False(await db.ElementCommandRecords.AnyAsync(r => r.PayloadJson.Contains("R-003")));
        Assert.Equal(job.Id, (await Confirm(last)).ApplyJobId);
        Assert.Single(await db.ElementCommandBatches.ToArrayAsync());
        Assert.Empty(await db.WmsReceipts.ToArrayAsync());

        async Task<SpaceExcelCadMatchDto> Produce(Guid id)
        {
            await RunExcelCadFixtureStep(db, id, SpaceExcelCadMatchJobProcessor.Version,
                SpaceExcelCadMatchJobProcessor.PersistMatchArtifact, matcher.ExecuteAsync);
            return await Read(id);
        }
        Task<SpaceExcelCadMatchDto> Read(Guid id) =>
            matches.GetAsync(version.Id, id, null, null, null, false, 20, null);
        async Task<SpaceExcelCadMatchDto> Decide(SpaceExcelCadMatchDto page, string code, string decision, int? x = null)
        {
            var row = page.Rows.Single(r => r.Values.RackCode == code);
            var body = request with { Review = new(page.JobId, page.ArtifactPayloadSha256!, row.ExcelRowId,
                row.MatchEvidenceSha256, decision, "现场复核 " + code, x, x.HasValue ? 30 : null) };
            var op = Guid.NewGuid();
            var response = await reviews.StartAsync(version.Id, body, op.ToString("D"));
            Assert.Equal(response.JobId, (await reviews.StartAsync(version.Id, body, op.ToString("D"))).JobId);
            Assert.Equal(response.JobId, (await reviews.LookupReviewAsync(version.Id, page.JobId, op, default)).JobId);
            return await Produce(response.JobId);
        }
        ConfirmSpaceExcelCadMatchRequest Request(SpaceExcelCadMatchDto page) =>
            new(true, page.ArtifactId!.Value, page.ArtifactPayloadSha256!, version.ContentRevision,
                lease.ClientInstanceId, lease.LeaseId, floor.Revision);
        Task<ConfirmSpaceExcelCadMatchResponse> Confirm(SpaceExcelCadMatchDto page) =>
            apply.ConfirmAsync(version.Id, page.JobId, Request(page), "confirm");
        async Task Refuse(SpaceExcelCadMatchDto page, string fragment)
        {
            var error = await Assert.ThrowsAsync<SpaceProblemException>(() => Confirm(page));
            Assert.Contains(fragment, error.Message);
            Assert.Contains("请", error.Message);
        }
        async Task Unchanged()
        {
            Assert.Empty(await db.ElementCommandBatches.AsNoTracking().ToArrayAsync());
            Assert.Empty(await db.ElementCommandRecords.AsNoTracking().ToArrayAsync());
            Assert.Equal(2400, (await db.RackRevisions.AsNoTracking().SingleAsync()).X);
            Assert.False(await db.LocationRevisions.AnyAsync());
            Assert.False(await db.RackLevelRevisions.AnyAsync());
            Assert.Equal(SpaceSourceState.PreviewReady, (await db.Sources.AsNoTracking()
                .SingleAsync(s => s.Id == request.ExcelSourceId)).State);
        }
    }

    private sealed class SecondReviewedCommandFailure : SaveChangesInterceptor
    {
        internal bool Armed { get; set; }
        internal bool Fired { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            var second = data.Context!.ChangeTracker.Entries<SpaceElementCommandRecord>()
                .SingleOrDefault(e => e.State == EntityState.Added && e.Entity.SequenceNo == 1);
            if (Armed && second != null)
            {
                Fired = true;
                second.Property(x => x.CommandType).CurrentValue = new string('X', 1000);
            }
            return ValueTask.FromResult(result);
        }
    }

    private static byte[] ReviewedWorkbook(string floor, SpaceExcelMappingDefinitionDto definition, bool missingLevel)
    {
        using var original = new MemoryStream(BuildApplyHierarchyWorkbook(floor, definition, "PIN"));
        using var workbook = new XLWorkbook(original);
        foreach (var sheet in definition.Sheets.Where(s => s.TargetSheet is "Racks" or "RackLevels" or "Locations"))
        {
            var tab = workbook.Worksheet(sheet.SourceSheet);
            for (var row = 2; row <= 3; ++row)
            for (var column = 0; column < sheet.Columns.Count; ++column)
            {
                if (missingLevel && sheet.TargetSheet != "Racks") continue;
                tab.Cell(sheet.DataStartRow + row - 1, column + 1).Value = sheet.Columns[column].TargetField switch
                {
                    "RackCode" => $"R-{row:D3}",
                    "LocationCode" => $"L-{row:D3}",
                    "XMm" => (row * 1800).ToString(),
                    "RackTemplateCode" => row == 3 ? "UNUSED" : "",
                    _ => tab.Cell(sheet.DataStartRow, column + 1).GetString()
                };
            }
        }
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }
}
