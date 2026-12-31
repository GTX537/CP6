using System.Data.Common;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    public Task SpaceReviewedGuard_rejected_rack_preserves_bound_location_and_allows_others() =>
        ExerciseReviewedImport(ReviewProbe.Protected);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedScale_three_hundred_full_reasons_confirm_execute_and_read_back() =>
        ExerciseReviewedImport(ReviewProbe.Large);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedScale_oversized_template_set_warns_before_review() =>
        ExerciseReviewedImport(ReviewProbe.Capacity);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedScale_accepted_rack_omitting_bound_location_stops_whole_batch() =>
        ExerciseReviewedImport(ReviewProbe.Omitted);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedScale_slash_in_rack_code_preserves_only_accepted_level_attributes() =>
        ExerciseReviewedImport(ReviewProbe.Slash);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedRace_conflict_after_rejection_requires_workbook_change() =>
        ExerciseReviewedImport(ReviewProbe.Conflict);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedRace_second_successor_after_file_check_stops_confirmation() =>
        ExerciseReviewedImport(ReviewProbe.Branch);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedRace_changed_parent_digest_after_file_check_stops_execution() =>
        ExerciseReviewedImport(ReviewProbe.Digest);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedRace_reviewer_revoked_after_file_check_stops_execution() =>
        ExerciseReviewedImport(ReviewProbe.LateRevoke);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedGuard_missing_level_identifies_rack_before_queue() =>
        ExerciseReviewedImport(ReviewProbe.Missing);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedGuard_draft_revision_changes_after_review() =>
        ExerciseReviewedImport(ReviewProbe.Draft);

    [CurrentPermissionPostgresFact]
    public Task SpaceReviewedGuard_reviewer_loses_access_after_queue() =>
        ExerciseReviewedImport(ReviewProbe.Revoked);

    private enum ReviewProbe { Mixed, Gates, Rollback, Successor, Protected, Missing, Draft, Revoked,
        Large, Capacity, Omitted, Slash, Conflict, Branch, Digest, LateRevoke }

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
        var race = new ReviewTransactionProbe();
        await using var db = SpaceDesignContext(connection, owner);
        await using var reviewer = SpaceDesignContext(connection, peer);
        await db.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(db, owner, site);
        var zone = SpaceZoneRevision.Create(writer.Tenant, version.Id, Guid.NewGuid(), floor.LogicalId, "Z1", 0, "一区");
        var secondCode = probe == ReviewProbe.Slash ? "A/1" : "R-002";
        var thirdCode = probe switch { ReviewProbe.Slash => "A", ReviewProbe.Conflict => "H:160", _ => "R-003" };
        var rack = SpaceRackRevision.Create(writer.Tenant, version.Id, Guid.NewGuid(), floor.LogicalId, zone.LogicalId, secondCode);
        rack.ConfigureGeometry(2400, 0, 0, 0, 1000, 1200, 5000);
        var asset = SpaceAsset.CreateTenant(writer.Tenant, "PIN", "原货架模板", "Rack", null, writer.User, DateTime.UtcNow);
        var firstVersion = SpaceAssetVersion.CreateReady(asset, 1, SpaceAssetFormat.Parametric, "{}", null, null,
            new string('a', 64), writer.User, DateTime.UtcNow);
        db.AddRange(zone, rack, asset, firstVersion);
        if (probe is ReviewProbe.Large or ReviewProbe.Capacity)
        {
            for (var i = 3; i <= 300; ++i)
            {
                var existing = SpaceRackRevision.Create(writer.Tenant, version.Id, Guid.NewGuid(),
                    floor.LogicalId, zone.LogicalId, $"R-{i:D3}");
                existing.ConfigureGeometry(i * 1800 - 100, 0, 0, 0, 1000, 1200, 5000);
                db.Add(existing);
                if (probe != ReviewProbe.Capacity) continue;
                var template = SpaceAsset.CreateTenant(writer.Tenant, $"PIN-{i}", $"模板{i}", "Rack", null, writer.User, DateTime.UtcNow);
                db.AddRange(template, SpaceAssetVersion.CreateReady(template, 1, SpaceAssetFormat.Parametric, "{}", null,
                    null, new string('c', 64), writer.User, DateTime.UtcNow));
            }
        }
        if (probe is ReviewProbe.Protected or ReviewProbe.Omitted)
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
        var reads = new ReviewedFiles(store);
        using var services = new ServiceCollection().AddSingleton<ISpaceFileStore>(reads)
            .AddSingleton<ISpaceQuarantineStore>(store).AddSingleton<ISpaceExcelMappingService>(mappings)
            .AddSingleton<ISpaceArtifactWriteAuthority>(workerAuthority)
            .AddSingleton<ISpaceImportQualification, SimulatedImportQualification>().BuildServiceProvider();
        var profile = await mappings.GetProfileAsync(SpaceExcelMappingService.SystemStandardProfileId, 1);
        var data = ReviewedWorkbook(floor.FloorCode, profile.Definition, probe, secondCode, thirdCode);
        var request = await SeedExcelCadPreviewReady(db, owner, version, floor, store, profile, data, seedZone: false);
        if (probe is ReviewProbe.Protected or ReviewProbe.Omitted)
        {
            db.Add(SpaceLocationExternalBinding.Create(writer.Tenant, Guid.NewGuid(), await db.LocationRevisions.SingleAsync(),
                "fixture", "W1", "external-2", SpaceLocationBindingMode.WmsPrimary,
                await db.Sources.SingleAsync(s => s.Id == request.ExcelSourceId), "原绑定"));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        var access = new UnderlayTestSiteAccess(site);
        var authority = new ImportAuthority(writer.User);
        var matches = new SpaceExcelCadMatchService(db, owner, access, new ImportCursor(), services, clock, authority);
        var reviews = new SpaceExcelCadMatchService(reviewer, peer, access, new ImportCursor(), services, clock,
            new ImportAuthority(other.Id));
        var reader = new OpenXmlSpaceExcelWorkbookReader();
        var matcher = new SpaceExcelCadMatchJobStepExecutor(db, services, reader, mappings, workerAuthority);
        var apply = new SpaceExcelCadApplyService(db, owner, access, services, clock, authority);
        var parent = await Produce((await matches.StartAsync(version.Id, request, "start")).JobId);
        if (probe == ReviewProbe.Capacity)
        {
            Assert.False(parent.CanConfirm);
            Assert.Contains("容量", parent.LastErrorSummary);
            var error = await Assert.ThrowsAsync<SpaceProblemException>(() => Decide(parent, "R-001", "Accept"));
            Assert.Contains("分批", error.Message);
            Assert.Single(await db.Jobs.Where(j => j.JobType == SpaceJobType.ExcelCadMatch).ToArrayAsync());
            return;
        }
        if (probe == ReviewProbe.Conflict)
        {
            var remaining = await Decide(parent, thirdCode, "Reject");
            var row = remaining.Rows.Single(r => r.Values.RackCode == "R-001");
            Assert.Contains("TargetClaimedByMultipleExcelRows", row.DifferenceFields);
            var error = await Assert.ThrowsAsync<SpaceProblemException>(() => Decide(remaining, "R-001", "Accept"));
            Assert.Contains("工作簿", error.Message);
            Assert.Contains("重新匹配", error.Message);
            Assert.DoesNotContain("校正", error.Message);
            return;
        }
        var first = await Decide(parent, "R-001", "Accept");
        if (probe == ReviewProbe.Large)
        {
            await LargeImport(first);
            return;
        }
        var second = await Decide(first, secondCode, "Correct", 2750);
        if (probe == ReviewProbe.Gates)
        {
            await Refuse(second, "R-003");
            Assert.False((await Read(second.JobId)).CanConfirm);
        }
        var last = await Decide(second, thirdCode, "Reject");
        if (probe == ReviewProbe.Protected)
            last = await Decide(last, secondCode, "Reject");
        if (probe is ReviewProbe.Omitted or ReviewProbe.Missing or ReviewProbe.Draft)
        {
            if (probe == ReviewProbe.Omitted)
            {
                var row = last.Rows.Single(r => r.Values.RackCode == secondCode);
                await Refuse(last, $"第 {row.RowNumber} 行货架「R-002」遗漏已绑定库位「L-002」");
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
            await Refuse(last, "请重新接受使用模板「PIN」的行");
            Assert.False((await Read(last.JobId)).CanConfirm);
            last = await Decide(last, "R-001", "Accept");
            Assert.True(last.CanConfirm);
            await Freezer(writer).FreezeAsync(await ReadyInput(writer, db, site, version.Id));
            var frozen = await Assert.ThrowsAsync<SpaceProblemException>(() => Confirm(last));
            Assert.Equal("SOURCE_VERSION_FROZEN", frozen.Code);
            Assert.False(await db.Jobs.AnyAsync(j => j.JobType == SpaceJobType.ExcelCadApply));
            await Unchanged();
            return;
        }

        Assert.True(last.CanConfirm, last.LastErrorSummary);
        if (probe == ReviewProbe.Branch)
        {
            ArmRace(async () =>
            {
                var prior = await reviewer.Jobs.AsNoTracking().SingleAsync(j => j.Id == first.JobId);
                reviewer.Add(SpaceJob.CreateQueued(writer.Tenant, prior.JobType, prior.SubjectType, prior.SubjectId,
                    prior.BusinessKey, prior.InputHash, 50, 5, other.Id, DateTime.UtcNow, Guid.NewGuid(), prior.PayloadJson));
                await reviewer.SaveChangesAsync();
            });
            await using var guarded = new SpaceContext(new DbContextOptionsBuilder<SpaceContext>()
                .UseNpgsql(connection).AddInterceptors(race).Options, owner, clock);
            var contender = new SpaceExcelCadApplyService(guarded, owner, access, services, clock, authority);
            var error = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                contender.ConfirmAsync(version.Id, last.JobId, Request(last), "confirm"));
            Assert.Contains("后继", error.Message);
            Assert.True(race.Fired);
            Assert.False(await db.Jobs.AnyAsync(j => j.JobType == SpaceJobType.ExcelCadApply));
            await Unchanged();
            return;
        }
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
        Assert.Equal(new[] { "Accept", "Correct", "Reject" }, decisions.Take(3).Select(x => x.Decision));
        Assert.All(decisions, x => Assert.Equal(other.Id, x.ActorId));
        using var payload = JsonDocument.Parse(job.PayloadJson);
        Assert.Equal(4, payload.RootElement.GetProperty("schemaVersion").GetInt32());
        if (probe == ReviewProbe.Mixed)
        {
            AssertReviewPins(payload.RootElement, decisions);
            var pending = await apply.GetAsync(version.Id, last.JobId, job.Id);
            Assert.Null(pending.Result);
            Assert.Equal(decisions.ToArray(), JsonSerializer.SerializeToElement(pending, ExcelCadJson)
                .GetProperty("reviews").Deserialize<SpaceImportReviewV1[]>(ExcelCadJson));
            // 即使作业正文和输入摘要被一起替换，也不能把另一份决定显示成已受理的审核。
            try
            {
                foreach (var field in new[] { "reviewCount", "reviewsSha256" })
                {
                    var altered = JsonNode.Parse(job.PayloadJson)!;
                    altered["pinned"]![field] = field == "reviewCount" ? JsonValue.Create(2) : JsonValue.Create(new string('0', 64));
                    var json = altered.ToJsonString(ExcelCadJson);
                    await SetPayload(json, ExcelCadHash(Encoding.UTF8.GetBytes(json)));
                    var mismatch = await Assert.ThrowsAsync<SpaceProblemException>(() => apply.GetAsync(version.Id, last.JobId, job.Id));
                    Assert.Equal(SpaceErrorCodes.ExcelCadApplyArtifactInvalid, mismatch.Code);
                }
            }
            finally { await SetPayload(job.PayloadJson, job.InputHash); }

            Task SetPayload(string value, string hash) => db.Database.ExecuteSqlAsync($"""
                UPDATE public."Space_Job" SET "PayloadJson"={value},"InputHash"={hash}
                WHERE "TenantId"={writer.Tenant} AND "Id"={job.Id}
                """);
        }
        var fault = new SecondReviewedCommandFailure();
        await using var workerDb = new SpaceContext(new DbContextOptionsBuilder<SpaceContext>()
            .UseNpgsql(connection).AddInterceptors(fault, race).Options, owner, clock);
        var executor = new SpaceExcelCadApplyJobStepExecutor(workerDb, services, reader,
            new SpaceExcelMappingService(workerDb, owner, clock), clock, workerAuthority);
        Task Execute() => RunExcelCadFixtureStep(workerDb, job.Id, SpaceExcelCadApplyJobProcessor.Version,
            SpaceExcelCadApplyJobProcessor.ApplyConfirmedArtifact, executor.ExecuteAsync);
        if (probe is ReviewProbe.Digest or ReviewProbe.LateRevoke)
        {
            ArmRace(async () =>
            {
                if (probe == ReviewProbe.Digest)
                    Assert.Equal(1, await reviewer.Database.ExecuteSqlAsync($"""
                        UPDATE public."Space_File" SET "Sha256"={new string('d', 64)} WHERE "Id"={parent.ImportPreview!.ArtifactFileId}
                        """));
                else
                {
                    other.Enable = false;
                    await writer.Db.SaveChangesAsync();
                }
            });
            var error = await Assert.ThrowsAsync<SpaceJobProcessingException>(Execute);
            Assert.True(race.Fired);
            Assert.Contains(probe == ReviewProbe.Digest ? "父预览" : "审核人", error.Message);
            await Unchanged();
            return;
        }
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
        var before = probe == ReviewProbe.Protected ? await ProtectedSnapshot() : null;
        await Execute();
        var receipt = await apply.GetAsync(version.Id, last.JobId, job.Id);
        Assert.Equal(queued.CommandBatchId, receipt.Result?.CommandBatchId);
        Assert.Equal(1, receipt.Result!.CreatedRackCount);
        Assert.Equal(probe == ReviewProbe.Protected ? 0 : 1, receipt.Result.UpdatedRackCount);
        Assert.Equal(decisions.ToArray(), JsonSerializer.SerializeToElement(receipt, ExcelCadJson)
            .GetProperty("reviews").Deserialize<SpaceImportReviewV1[]>(ExcelCadJson));
        var saved = await db.RackRevisions.AsNoTracking().OrderBy(r => r.RackCode).ToArrayAsync();
        Assert.Equal(2, saved.Length);
        Assert.Equal(firstVersion.Id, saved.Single(r => r.RackCode == "R-001").TemplateVersionId);
        var savedSecond = saved.Single(r => r.RackCode == secondCode);
        if (probe == ReviewProbe.Protected)
            Assert.Equal(before, await ProtectedSnapshot());
        else Assert.Equal((rack.LogicalId, 2750, 30), (savedSecond.LogicalId, savedSecond.X, savedSecond.Y));
        if (probe == ReviewProbe.Slash)
            Assert.Equal((await db.RackLevelRevisions.SingleAsync(l => l.RackLogicalId == rack.LogicalId)).LogicalId,
                (await db.DesignAttributes.SingleAsync()).ObjectLogicalId);
        Assert.Equal(2, await db.RackLevelRevisions.CountAsync());
        Assert.Equal(new[] { "L-001", "L-002" }, await db.LocationRevisions.OrderBy(l => l.LocationCode)
            .Select(l => l.LocationCode).ToArrayAsync());
        Assert.False(await db.ElementCommandRecords.AnyAsync(r => r.PayloadJson.Contains("R-003")));
        Assert.Equal(job.Id, (await Confirm(last)).ApplyJobId);
        Assert.Single(await db.ElementCommandBatches.ToArrayAsync());
        Assert.Empty(await db.WmsReceipts.ToArrayAsync());

        async Task LargeImport(SpaceExcelCadMatchDto initial)
        {
            // 首行走真实审核，其余均为接受，沿用首行审核后的完整投影，逐份封存原件。
            var source = await db.Sources.AsNoTracking().SingleAsync(s => s.Id == request.ExcelSourceId);
            var seed = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == initial.JobId);
            var basis = JsonSerializer.Deserialize<SpaceExcelCadMatchJobPayload>(seed.PayloadJson, ExcelCadJson)!;
            var file = await db.Files.AsNoTracking().SingleAsync(f => f.Id == initial.ImportPreview!.ArtifactFileId);
            await using var stream = await store.OpenQuarantinedReadAsync(writer.Tenant, file.Id, file.StorageKey);
            using var text = new StreamReader(stream);
            var current = SpaceExcelCadMatchArtifact.Deserialize(await text.ReadToEndAsync());
            Assert.Equal(300, current.Preview.Rows.Count);
            var parents = new HashSet<Guid> { parent.ImportPreview!.ArtifactFileId };
            foreach (var row in current.Preview.Rows.Skip(1))
            {
                parents.Add(file.Id);
                var now = DateTime.UtcNow;
                var review = new SpaceImportReviewV1(current.MatchJobId, current.ArtifactPayloadSha256,
                    row.ExcelRowId, row.MatchEvidenceSha256, "Accept", new string('审', 500), other.Id, now,
                    row.Values, row.Values);
                var input = basis with { Review = review, ReviewTemplate = null };
                var json = JsonSerializer.Serialize(input, ExcelCadJson);
                var business = ExcelCadHash(Encoding.UTF8.GetBytes($"space-import-review-v1/{current.MatchJobId:D}"));
                var child = SpaceJob.CreateQueued(writer.Tenant, SpaceJobType.ExcelCadMatch, SpaceJobSubjectType.ModelSource,
                    source.Id, business, ExcelCadHash(Encoding.UTF8.GetBytes(json)), 50, 5, other.Id, now, Guid.NewGuid(), json);
                var attempt = child.Claim("fixture", SpaceExcelCadMatchJobProcessor.Version, now, TimeSpan.FromMinutes(1));
                attempt.Succeed(now);
                child.Complete(attempt.Id, attempt.WorkerId, now, "{}");
                current = SpaceExcelCadMatchArtifact.Create(writer.Tenant, child.Id, input, current.CadPreviewSetArtifactId,
                    other.Id, now, current.Preview, current.Import! with { Reviews = [..current.Import.Reviews, review] });
                file = await WriteExcelCadFixtureFile(store, writer.Tenant, "review.json", "application/json",
                    SpaceFileRetentionClass.Artifact, Encoding.UTF8.GetBytes(SpaceExcelCadMatchArtifact.Serialize(current)));
                var artifact = SpaceArtifact.Create(writer.Tenant, version.Id, source, file,
                    SpaceArtifactType.ExcelCadMatchPreview, SpaceExcelCadMatchArtifactVersions.ArtifactSchema);
                artifact.AttachToJob(child);
                db.AddRange(child, attempt, file, artifact);
                if (parents.Count % 25 == 0)
                {
                    await db.SaveChangesAsync();
                    db.ChangeTracker.Clear();
                }
            }
            Assert.Equal(300, parents.Count);
            using var timer = new ReviewRootTimer();
            reads.Timer = timer;
            reads.Parents = parents;
            var page = await Read(current.MatchJobId);
            var viewTime = Report("查看");
            Assert.True(page.CanConfirm, page.LastErrorSummary);
            var accepted = await Confirm(page);
            var confirmTime = Report("确认");
            var queuedJob = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == accepted.ApplyJobId);
            output.WriteLine($"审核 300 行，每行 500 字，应用载荷 {queuedJob.PayloadJson.Length} 字符，末份制品 {file.SizeBytes} 字节");
            Assert.InRange(queuedJob.PayloadJson.Length, 1, 65536);
            using var document = JsonDocument.Parse(queuedJob.PayloadJson);
            AssertReviewPins(document.RootElement, current.Import!.Reviews);
            var pending = await apply.GetAsync(version.Id, page.JobId, queuedJob.Id);
            Assert.Equal(current.Import.Reviews.ToArray(), pending.Reviews!.ToArray());
            timer.Times.Clear();
            await using var worker = SpaceDesignContext(connection, owner);
            var engine = new SpaceExcelCadApplyJobStepExecutor(worker, services, reader,
                new SpaceExcelMappingService(worker, owner, clock), clock, workerAuthority);
            await RunExcelCadFixtureStep(worker, queuedJob.Id, SpaceExcelCadApplyJobProcessor.Version,
                SpaceExcelCadApplyJobProcessor.ApplyConfirmedArtifact, engine.ExecuteAsync);
            var workerTime = Report("执行");
            var restored = await apply.GetAsync(version.Id, page.JobId, queuedJob.Id);
            Assert.Equal(accepted.CommandBatchId, restored.Result!.CommandBatchId);
            Assert.Equal(current.Import.Reviews.ToArray(), restored.Reviews!.ToArray());
            var savedRows = await db.RackRevisions.AsNoTracking().ToDictionaryAsync(r => r.RackCode);
            Assert.Equal(300, savedRows.Count);
            var levels = await db.RackLevelRevisions.AsNoTracking().ToDictionaryAsync(l => l.RackLogicalId);
            var locations = await db.LocationRevisions.AsNoTracking().ToDictionaryAsync(l => l.LocationCode);
            Assert.Equal(300, levels.Count);
            Assert.Equal(300, locations.Count);
            foreach (var decision in restored.Reviews)
            {
                Assert.Equal(500, decision.Reason.Length);
                var actual = savedRows[decision.After.RackCode!];
                Assert.Equal(decision.After.XMillimeters, (decimal?)actual.X);
                Assert.Equal(decision.After.YMillimeters, (decimal?)actual.Y);
                Assert.Equal(decision.After.WidthMillimeters, (decimal?)actual.Width);
                Assert.Equal(decision.After.HeightMillimeters, (decimal?)actual.Height);
                Assert.Equal(decision.After.DepthMillimeters, (decimal?)actual.Depth);
                Assert.Equal(1, levels[actual.LogicalId].LevelNo);
                Assert.Equal(actual.LogicalId, locations["L-" + actual.RackCode[2..]].RackLogicalId);
            }
            Assert.True(viewTime > 0 && confirmTime > 0 && workerTime > 0);
            Assert.Equal(900, reads.ParentReads);
            Assert.Equal(0, reads.LockedParents);

            double Report(string stage)
            {
                Assert.NotEmpty(timer.Times);
                var ms = timer.Times.Sum();
                output.WriteLine($"{stage}认证根持锁 {ms:F2} 毫秒，共 {timer.Times.Count} 笔，最长 {timer.Times.Max():F2} 毫秒，持锁期间累计读取父制品 {reads.LockedParents} 份");
                timer.Times.Clear();
                return ms;
            }
        }

        async Task<string> ProtectedSnapshot() => JsonSerializer.Serialize(new
        {
            Rack = await db.RackRevisions.AsNoTracking().SingleAsync(r => r.LogicalId == rack.LogicalId),
            Level = await db.RackLevelRevisions.AsNoTracking().SingleAsync(l => l.RackLogicalId == rack.LogicalId),
            Location = await db.LocationRevisions.AsNoTracking().SingleAsync(l => l.LocationCode == "L-002"),
            Binding = await db.LocationExternalBindings.AsNoTracking().SingleAsync()
        });

        void ArmRace(Func<Task> change)
        {
            reads.Opened.Clear();
            race.WhenStarting = () => reads.Opened.Contains(parent.ImportPreview!.ArtifactFileId) ? change() :
                throw new InvalidOperationException("进入事务前尚未读完父制品。");
        }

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
                row.MatchEvidenceSha256, decision, probe == ReviewProbe.Large ? new string('核', 500) : "现场复核 " + code,
                x, x.HasValue ? 30 : null) };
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

    private static void AssertReviewPins(JsonElement payload, IReadOnlyList<SpaceImportReviewV1> reviews)
    {
        var pins = payload.GetProperty("pinned");
        Assert.False(pins.TryGetProperty("reviews", out _));
        Assert.Equal(reviews.Count, pins.GetProperty("reviewCount").GetInt32());
        Assert.Equal(ExcelCadHash(JsonSerializer.SerializeToUtf8Bytes(reviews, ExcelCadJson)),
            pins.GetProperty("reviewsSha256").GetString());
    }

    private sealed class ReviewTransactionProbe : DbTransactionInterceptor
    {
        public Func<Task>? WhenStarting { get; set; }
        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken ct = default)
        {
            if (WhenStarting != null && eventData.IsolationLevel == System.Data.IsolationLevel.Serializable)
            {
                var act = WhenStarting;
                WhenStarting = null;
                await act();
                Fired = true;
            }
            return result;
        }
    }

    private sealed class ReviewedFiles(ISpaceFileStore inner) : ISpaceFileStore
    {
        public HashSet<Guid> Opened { get; } = [];
        public HashSet<Guid> Parents { get; set; } = [];
        public ReviewRootTimer? Timer { get; set; }
        public int ParentReads { get; private set; }
        public int LockedParents { get; private set; }

        public Task<Stream> OpenQuarantinedReadAsync(Guid tenantId, Guid fileId, string storageKey, CancellationToken ct = default)
        {
            Opened.Add(fileId);
            if (Parents.Contains(fileId))
            {
                ++ParentReads;
                if (Timer?.Held == true) ++LockedParents;
            }
            return inner.OpenQuarantinedReadAsync(tenantId, fileId, storageKey, ct);
        }

        public Task DeleteAsync(Guid tenantId, Guid fileId, string storageKey, CancellationToken ct = default) =>
            inner.DeleteAsync(tenantId, fileId, storageKey, ct);
    }

    // 从数据库返回 acquire 到同一事务提交完成。只记时长，不记录命令正文或参数。
    private sealed class ReviewRootTimer : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> subscriptions = [];
        private readonly Stopwatch elapsed = new();
        private DbTransaction? active;
        public bool Held => active != null;
        public List<double> Times { get; } = [];

        public ReviewRootTimer() => subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore")
                subscriptions.Add(listener.Subscribe(this, name => name == RelationalEventId.CommandExecuted.Name ||
                    name == RelationalEventId.TransactionCommitted.Name));
        }
        public void OnNext(KeyValuePair<string, object?> evt)
        {
            if (evt.Value is CommandExecutedEventData command &&
                command.Command.CommandText.Contains("cp6_authentication_v1.acquire()", StringComparison.Ordinal))
            {
                active = command.Command.Transaction;
                elapsed.Restart();
            }
            if (evt.Value is TransactionEndEventData end && end.Transaction == active)
            {
                Times.Add(elapsed.Elapsed.TotalMilliseconds);
                active = null;
            }
        }
        public void OnCompleted() { }
        public void OnError(Exception error) => throw error;
        public void Dispose() { foreach (var item in subscriptions) item.Dispose(); }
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

    private static byte[] ReviewedWorkbook(string floor, SpaceExcelMappingDefinitionDto definition, ReviewProbe probe,
        string secondCode, string thirdCode)
    {
        using var original = new MemoryStream(BuildApplyHierarchyWorkbook(floor, definition, "PIN"));
        using var workbook = new XLWorkbook(original);
        foreach (var sheet in definition.Sheets.Where(s => s.TargetSheet is "Racks" or "RackLevels" or "Locations"))
        {
            var tab = workbook.Worksheet(sheet.SourceSheet);
            for (var row = 2; row <= (probe is ReviewProbe.Large or ReviewProbe.Capacity ? 300 : 3); ++row)
            for (var column = 0; column < sheet.Columns.Count; ++column)
            {
                if (probe == ReviewProbe.Missing && sheet.TargetSheet != "Racks" ||
                    probe == ReviewProbe.Omitted && sheet.TargetSheet == "Locations") continue;
                tab.Cell(sheet.DataStartRow + row - 1, column + 1).Value = sheet.Columns[column].TargetField switch
                {
                    "RackCode" => row == 2 ? secondCode : row == 3 ? thirdCode : $"R-{row:D3}",
                    "LocationCode" => $"L-{row:D3}",
                    "XMm" => (row * 1800).ToString(),
                    "RackTemplateCode" when probe == ReviewProbe.Capacity && row > 2 => $"PIN-{row}",
                    "RackTemplateCode" => row == 3 && probe != ReviewProbe.Large ? "UNUSED" : "",
                    _ => tab.Cell(sheet.DataStartRow, column + 1).GetString()
                };
            }
        }
        if (probe == ReviewProbe.Slash)
        {
            var sheet = definition.Sheets.Single(s => s.TargetSheet == "Attributes");
            var tab = workbook.Worksheet(sheet.SourceSheet);
            for (var i = 0; i < sheet.Columns.Count; ++i)
            {
                tab.Cell(sheet.DataStartRow, i + 1).Value = sheet.Columns[i].TargetField switch
                {
                    "ObjectType" => "RackLevel", "BusinessKey" => "A/1/1", "Namespace" => "Custom",
                    "Key" => "color", "Value" => "蓝", _ => ""
                };
            }
        }
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }
}
