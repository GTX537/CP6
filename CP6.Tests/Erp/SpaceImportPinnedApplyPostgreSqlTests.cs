using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Entity.DomainModels.Sys;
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
    public Task SpaceApplyPinTemplate_upgrade_keeps_exact_version_and_original_receipt() =>
        WithImportCommit(async s =>
        {
            var before = await s.Snapshot();
            var first = await s.Db.AssetVersions.AsNoTracking().SingleAsync();
            var asset = await s.Db.Assets.AsNoTracking().SingleAsync(a => a.Id == first.AssetId);
            s.Db.Add(SpaceAssetVersion.CreateReady(asset, 2, SpaceAssetFormat.Parametric, "{}", null, null,
                new string('b', 64), s.Writer.User, DateTime.UtcNow));
            await s.Db.SaveChangesAsync();
            using var again = await SendExcelCadWrite(s.Host, s.Actor, s.Fixture.Confirmation);
            var replay = await ReadExcelCadResponse<ConfirmSpaceExcelCadMatchResponse>(again, HttpStatusCode.Accepted);
            Assert.True(replay.IdempotentReplay);
            Assert.Equal(s.Job.Id, replay.ApplyJobId);
            Assert.Null((await RunSourceMetadataWorker(s.Signals, 2)).Error);
            var after = await s.Snapshot();
            AssertAppliedExcelCadHierarchy(before, after, s.Fixture);
            Assert.Equal(first.Id, Assert.Single(after.Racks).TemplateVersionId);
            Assert.Equal(s.Job.Id, (await s.Read()).Result!.ApplyJobId);
            Assert.Equal(s.Job.PayloadJson, after.Job.PayloadJson);
            Assert.Equal(ExcelCadHash(Encoding.UTF8.GetBytes(after.Job.PayloadJson)), after.Job.InputHash);
            var body = JsonNode.Parse(after.Job.PayloadJson)!;
            Assert.Equal(3, body["schemaVersion"]!.GetValue<int>());
            var pinned = body["pinned"]!;
            var template = Assert.Single(pinned["templates"]!.AsArray())!;
            Assert.Equal(first.Id, template["versionId"]!.GetValue<Guid>());
            Assert.Equal(first.AssetId, template["assetId"]!.GetValue<Guid>());
            Assert.Equal(first.VersionNo, template["versionNo"]!.GetValue<long>());
            Assert.Equal(first.ContentHash, template["contentHash"]!.GetValue<string>());
            Assert.Equal(64, pinned["bindingsSha256"]!.GetValue<string>().Length);
            Assert.Equal(64, pinned["proposalSha256"]!.GetValue<string>().Length);
            foreach (var kind in new[] { "excel", "cad" })
            {
                var origin = pinned[kind]!.Deserialize<SpaceImportSourceV1>(ExcelCadJson)!;
                var source = await s.Db.Sources.AsNoTracking().SingleAsync(x => x.Id == origin.SourceId);
                Assert.Equal(source.FileId, origin.FileId);
                Assert.Equal(source.Sha256, origin.Sha256);
                Assert.Equal(source.ParserVersion, origin.ParserVersion);
                Assert.Equal(source.MappingProfileId, origin.MappingProfileId);
                Assert.Equal(source.MappingProfileVersion, origin.MappingProfileVersion);
                Assert.Equal(64, origin.MappingDefinitionSha256.Length);
            }
            Assert.Equal(1, await s.Db.Jobs.CountAsync(x => x.JobType == SpaceJobType.ExcelCadApply));
            // 即使把载荷摘要一同改写，也不得把不同的固定版本当成这次已提交的计划。
            await using var evidence = await ImportEvidence.Capture(s);
            foreach (var change in new Action<JsonObject>[]
            {
                x => x.Remove("pinned"),
                x => x["pinned"]!["templates"]![0]!["versionId"] = Guid.NewGuid(),
                x => x["pinned"]!["cad"]!["parserVersion"] = "",
                x => x["pinned"]!["excel"]!["mappingProfileId"] = null,
                x => x["pinned"]!["bindingsSha256"] = new string('c', 64),
                x => x["pinned"]!["other"] = true
            })
            {
                var altered = body.DeepClone().AsObject();
                change(altered);
                var json = altered.ToJsonString();
                var hash = ExcelCadHash(Encoding.UTF8.GetBytes(json));
                await evidence.Run($"""UPDATE public."Space_Job" SET "PayloadJson"='{json}',"InputHash"='{hash}' WHERE "Id"='{s.Job.Id}'""");
                using var refused = await s.Get();
                Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
                await evidence.Reset();
            }
            Assert.Equal(s.Job.Id, (await s.Read()).Result!.ApplyJobId);
        }, template: true);

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinTemplate_retired_version_stops_without_writing() =>
        WithImportCommit(async s =>
        {
            Assert.Equal(1, await s.Db.AssetVersions.ExecuteUpdateAsync(set =>
                set.SetProperty(x => x.Status, SpaceAssetVersionStatus.Retired)));
            await AssertStopped(s, "模板版本已撤回");
        }, template: true);

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinTemplate_content_changed_under_same_hash_stops() =>
        WithImportCommit(async s =>
        {
            Assert.Equal(1, await s.Db.AssetVersions.ExecuteUpdateAsync(set =>
                set.SetProperty(x => x.ParameterSchemaJson, "{\"changed\":true}")));
            await AssertStopped(s, "模板内容");
        }, template: true);

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinTemplate_legacy_queue_never_reconstructs_from_current_catalog() =>
        WithImportCommit(async s =>
        {
            // 仅在隔离库内把测试作业和当时的门记录还原成一致的旧协议样本。
            var old = JsonNode.Parse(s.Job.PayloadJson)!.AsObject();
            old.Remove("pinned");
            old["schemaVersion"] = 2;
            var json = old.ToJsonString();
            var digest = ExcelCadHash(Encoding.UTF8.GetBytes(json));
            await using (var tx = await s.Db.Database.BeginTransactionAsync())
            {
                await s.Db.Database.ExecuteSqlRawAsync("SET LOCAL session_replication_role=replica");
                await s.Db.Database.ExecuteSqlAsync($"""
                    UPDATE public."Space_Job" SET "PayloadJson"={json},"InputHash"={digest} WHERE "Id"={s.Job.Id};
                    UPDATE cp6_space_gate_v1.job_inputs SET input_hash={digest} WHERE job_id={s.Job.Id}
                    """);
                await tx.CommitAsync();
            }
            using var response = await SendExcelCadWrite(s.Host, s.Actor, s.Fixture.Confirmation);
            var replay = await ReadExcelCadResponse<ConfirmSpaceExcelCadMatchResponse>(response, HttpStatusCode.Accepted);
            Assert.True(replay.IdempotentReplay);
            Assert.Equal(s.Job.Id, replay.ApplyJobId);
            Assert.Null((await s.Read()).Result);
            await AssertStopped(s, "重新匹配");
            Assert.Equal(json, (await s.Snapshot()).Job.PayloadJson);
        }, template: true);

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinInput_replaced_cad_bytes_keep_metadata_but_cannot_apply() =>
        WithImportCommit(async s =>
        {
            var source = await s.Db.Sources.AsNoTracking().SingleAsync(x => x.SourceType == SpaceSourceType.Dxf);
            var file = await s.Db.Files.AsNoTracking().SingleAsync(x => x.Id == source.FileId);
            var path = Assert.Single(Directory.GetFiles(s.Files, "*", SearchOption.AllDirectories),
                x => new FileInfo(x).Length == file.SizeBytes && ExcelCadHash(File.ReadAllBytes(x)) == file.Sha256);
            var bytes = await File.ReadAllBytesAsync(path);
            bytes[0] ^= 1;
            await File.WriteAllBytesAsync(path, bytes);
            await AssertStopped(s, "CAD 来源文件");
        });

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinInput_cad_mapping_drift_is_identified_even_without_revision_change() =>
        WithImportCommit(async s =>
        {
            await using (var tx = await s.Db.Database.BeginTransactionAsync())
            {
                // 单独验证映射，不让设计修订门提前拦住测试样本。
                await s.Db.Database.ExecuteSqlRawAsync("SET LOCAL session_replication_role=replica");
                Assert.Equal(1, await s.Db.Sources.Where(x => x.SourceType == SpaceSourceType.Dxf)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.MappingProfileVersion, x => x.MappingProfileVersion + 1)));
                await tx.CommitAsync();
            }
            await AssertStopped(s, "映射");
        });

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinInput_protected_location_with_same_code_cannot_replace_target() =>
        WithImportCommit(async s =>
        {
            await using (var tx = await s.Db.Database.BeginTransactionAsync())
            {
                s.Db.Add(SpaceLocationRevision.Create(s.Writer.Tenant, s.Input.ModelVersionId, Guid.NewGuid(),
                    s.Input.FloorLogicalId, null, "L-001", 1, 1, 1, 100, 100, 100,
                    externalBindingState: SpaceExternalBindingState.Bound));
                await s.Db.SaveChangesAsync();
                // 保留行版本生成，只模拟两个作业的门修订仍然相同，单独检验绑定比对。
                await s.Db.Database.ExecuteSqlRawAsync("SET LOCAL session_replication_role=replica");
                Assert.Equal(2, await s.Db.Database.ExecuteSqlAsync($"""
                    UPDATE cp6_space_gate_v1.job_inputs AS i SET gate_revision=h.revision
                    FROM cp6_space_gate_v1.heads AS h WHERE i.tenant_id=h.tenant_id AND i.version_id=h.version_id
                      AND i.tenant_id={s.Writer.Tenant} AND i.job_id IN ({s.Job.Id},{s.Input.MatchJobId})
                    """));
                await tx.CommitAsync();
            }
            await AssertStopped(s, "绑定");
        });

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinInput_real_change_to_source_stops_at_gate() =>
        WithImportCommit(async s =>
        {
            Assert.Equal(1, await s.Db.Sources.Where(x => x.SourceType == SpaceSourceType.Dxf)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.Sha256, new string('e', 64))));
            await AssertStopped(s, null, "SPACE_GATE_STALE");
        });

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinGate_freeze_after_confirmation_preserves_sources() =>
        WithImportCommit(async s =>
        {
            await Freezer(s.Writer).FreezeAsync(await ReadyInput(s.Writer, s.Db, s.Site, s.Fixture.VersionId));
            await AssertStopped(s, "冻结", "SOURCE_VERSION_FROZEN");
            using var replay = await SendExcelCadWrite(s.Host, s.Actor, s.Fixture.Confirmation);
            Assert.Equal(s.Job.Id, (await ReadExcelCadResponse<ConfirmSpaceExcelCadMatchResponse>(
                replay, HttpStatusCode.Accepted)).ApplyJobId);
        });

    [CurrentPermissionPostgresFact]
    public Task SpaceApplyPinGate_revoked_editor_retains_readable_failure() =>
        WithImportCommit(async s =>
        {
            var db = s.Writer.Db;
            var grant = await db.Sys_RoleActions.AsNoTracking().SingleAsync(x => x.MenuId == s.Menu &&
                x.ActionCode == "model:edit" && x.RoleId == 72);
            await db.Sys_RoleActions.Where(x => x.MenuId == s.Menu && x.ActionCode == "model:edit" && x.RoleId == 72)
                .ExecuteDeleteAsync();
            try { await AssertStopped(s, "编辑权限", "SPACE_DESIGN_ACCESS_REVOKED"); }
            finally
            {
                db.ChangeTracker.Clear();
                db.Sys_RoleActions.Add(new Sys_RoleAction { RoleId = grant.RoleId, MenuId = grant.MenuId, ActionCode = grant.ActionCode });
                await db.SaveChangesAsync();
            }
        });

    [CurrentPermissionPostgresFact]
    public async Task SpaceApplyPinGate_queue_checks_original_then_rolls_back_or_recovers_one_winner()
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        await GrantSpaceDesignActions(writer, "model:read", "model:edit");
        var other = new Sys_User { UserName = "second-editor", RoleId = 72 };
        writer.Db.Sys_Users.Add(other);
        await writer.Db.SaveChangesAsync();
        var owner = new SpaceDesignExecution(writer.Tenant, writer.User);
        var peer = new SpaceDesignExecution(writer.Tenant, other.Id);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, owner);
        await db.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(db, owner, site);
        var root = NewUnderlayFileRoot();
        var store = new FileSystemSpaceFileStore(new SpaceFileStorageOptions { RootPath = root });
        var clock = new SystemSpaceClock();
        var mappings = new SpaceExcelMappingService(db, owner, clock);
        using var services = new ServiceCollection().AddSingleton<ISpaceFileStore>(store)
            .AddSingleton<ISpaceQuarantineStore>(store).AddSingleton<ISpaceExcelMappingService>(mappings)
            .AddSingleton<ISpaceImportQualification, SimulatedImportQualification>().BuildServiceProvider();
        using var core = ImportCore(connection);
        var profile = await mappings.GetProfileAsync(SpaceExcelMappingService.SystemStandardProfileId, 1);
        var workbook = BuildApplyHierarchyWorkbook(floor.FloorCode, profile.Definition, "PIN");
        var request = await SeedExcelCadPreviewReady(db, owner, version, floor, store, profile, workbook);
        var access = new UnderlayTestSiteAccess(site);
        var match = new SpaceExcelCadMatchService(db, owner, access, new ImportCursor(), services, clock,
            new ImportAuthority(writer.User));
        var job = await match.StartAsync(version.Id, request, "match");
        var worker = new SpaceExcelCadMatchJobStepExecutor(db, services, new OpenXmlSpaceExcelWorkbookReader(), mappings,
            new SpaceArtifactWriteAuthority(core.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System));
        await RunExcelCadFixtureStep(db, job.JobId, SpaceExcelCadMatchJobProcessor.Version,
            SpaceExcelCadMatchJobProcessor.PersistMatchArtifact, worker.ExecuteAsync);
        var artifact = await db.Artifacts.AsNoTracking().SingleAsync(x => x.JobId == job.JobId);
        var file = await db.Files.AsNoTracking().SingleAsync(x => x.Id == artifact.FileId);
        var path = Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories),
            x => new FileInfo(x).Length == file.SizeBytes && ExcelCadHash(File.ReadAllBytes(x)) == file.Sha256);
        var bytes = await File.ReadAllBytesAsync(path);
        var original = SpaceExcelCadMatchArtifact.Deserialize(Encoding.UTF8.GetString(bytes));
        var confirm = new ConfirmSpaceExcelCadMatchRequest(true, artifact.Id, original.ArtifactPayloadSha256,
            version.ContentRevision, lease.ClientInstanceId, lease.LeaseId, floor.Revision);
        var receiptCount = await db.IdempotencyRecords.CountAsync();
        var authority = new ImportAuthority(writer.User);
        var service = Service(db, owner, authority);
        var missing = await Assert.ThrowsAsync<SpaceProblemException>(() =>
            service.ConfirmAsync(version.Id, job.JobId, confirm, "missing"));
        Assert.Contains("模板", missing.Message);
        var asset = SpaceAsset.CreateTenant(writer.Tenant, "PIN", "模板", "Rack", null, writer.User, DateTime.UtcNow);
        db.AddRange(asset, SpaceAssetVersion.CreateReady(asset, 1, SpaceAssetFormat.Parametric, "{}", null, null,
            new string('b', 64), writer.User, DateTime.UtcNow));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        // 用同一份预览构造没有来源证据的老制品，不能用今天的配置补齐。
        var matchJob = await db.Jobs.AsNoTracking().SingleAsync(x => x.Id == job.JobId);
        var old = SpaceExcelCadMatchArtifact.Create(writer.Tenant, job.JobId,
            JsonSerializer.Deserialize<SpaceExcelCadMatchJobPayload>(matchJob.PayloadJson, ExcelCadJson)!,
            original.CadPreviewSetArtifactId, writer.User, original.RequestedAtUtc, original.Preview);
        await SetArtifact(Encoding.UTF8.GetBytes(SpaceExcelCadMatchArtifact.Serialize(old)));
        var legacy = await Assert.ThrowsAsync<SpaceProblemException>(() => service.ConfirmAsync(version.Id, job.JobId,
            confirm with { ArtifactPayloadSha256 = old.ArtifactPayloadSha256 }, "legacy"));
        Assert.Contains("重新匹配", legacy.Message);
        await SetArtifact(bytes);

        var cad = original.Import!.Cad;
        var drawing = Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories),
            x => new FileInfo(x).Length == cad.SizeBytes && ExcelCadHash(File.ReadAllBytes(x)) == cad.Sha256);
        var drawingBytes = await File.ReadAllBytesAsync(drawing);
        await File.WriteAllBytesAsync(drawing, drawingBytes.Reverse().ToArray());
        var stale = await Assert.ThrowsAsync<SpaceProblemException>(() =>
            service.ConfirmAsync(version.Id, job.JobId, confirm, "stale"));
        Assert.Contains("CAD 来源文件", stale.Message);
        await File.WriteAllBytesAsync(drawing, drawingBytes);
        authority.FailCommit = true;
        var failure = await Assert.ThrowsAsync<SpaceProblemException>(() =>
            service.ConfirmAsync(version.Id, job.JobId, confirm, "winner"));
        Assert.Equal("FIXTURE_ROLLBACK", failure.Code);
        db.ChangeTracker.Clear();
        Assert.False(await db.Jobs.AnyAsync(x => x.JobType == SpaceJobType.ExcelCadApply));
        Assert.Equal(receiptCount, await db.IdempotencyRecords.CountAsync());
        authority.FailCommit = false;
        var fault = new UnderlayCommitFault { Armed = true };
        var options = new DbContextOptionsBuilder<SpaceContext>().UseNpgsql(connection).AddInterceptors(fault);
        await using var interrupted = new SpaceContext(options.Options, owner, clock);
        await using var competitor = SpaceDesignContext(connection, peer);
        var retry = new RetryApplyAuthority(authority);
        var ownerTask = Assert.ThrowsAsync<SpaceProblemException>(() =>
            Service(interrupted, owner, retry).ConfirmAsync(version.Id, job.JobId, confirm, "winner"));
        var otherTask = Assert.ThrowsAsync<SpaceProblemException>(() =>
            Service(competitor, peer, new ImportAuthority(other.Id)).ConfirmAsync(version.Id, job.JobId, confirm, "peer"));
        await Task.WhenAll(ownerTask, otherTask);
        Assert.Equal("FIXTURE_UPLOAD_INTERRUPTED", (await ownerTask).Code);
        Assert.Equal(2, retry.Commits);
        Assert.Equal(SpaceErrorCodes.EditLeaseLost, (await otherTask).Code);
        var replay = await service.ConfirmAsync(version.Id, job.JobId, confirm, "winner");
        Assert.True(replay.IdempotentReplay);
        var queued = await db.Jobs.AsNoTracking().SingleAsync(x => x.JobType == SpaceJobType.ExcelCadApply);
        Assert.Equal(queued.Id, replay.ApplyJobId);
        Assert.Equal(writer.User, queued.RequestedBy);
        Assert.Equal(receiptCount + 1, await db.IdempotencyRecords.CountAsync());

        SpaceExcelCadApplyService Service(SpaceContext context, SpaceDesignExecution principal, ISpaceDesignWriteAuthority auth) =>
            new(context, principal, access, services, clock, auth);
        async Task SetArtifact(byte[] value)
        {
            await File.WriteAllBytesAsync(path, value);
            var digest = ExcelCadHash(value);
            await db.Files.Where(x => x.Id == file.Id).ExecuteUpdateAsync(set =>
                set.SetProperty(x => x.SizeBytes, value.LongLength).SetProperty(x => x.Sha256, digest));
        }
    }

    private sealed class RetryApplyAuthority(ImportAuthority inner) : ISpaceDesignWriteAuthority
    {
        internal int Commits { get; private set; }

        public Task AuthorizeAsync(SpaceContext db, string permission, CancellationToken ct, string? additionalPermission = null) =>
            inner.AuthorizeAsync(db, permission, ct, additionalPermission);

        public async Task ConfirmSessionAsync(SpaceContext db, CancellationToken ct)
        {
            if (++Commits == 1)
                await db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE EXCEPTION '模拟序列化失败' USING ERRCODE='40001'; END $$", ct);
            await inner.ConfirmSessionAsync(db, ct);
        }
    }

    private static async Task AssertStopped(ImportCommitCase s, string? reason,
        string code = SpaceErrorCodes.ExcelCadApplyArtifactInvalid)
    {
        var initial = await s.Snapshot();
        Assert.Null((await RunSourceMetadataWorker(s.Signals, 2)).Error);
        var after = await s.Snapshot();
        var read = await s.Read();
        Assert.Equal(code, read.LastErrorCode);
        if (reason != null) Assert.Contains(reason, read.LastErrorSummary);
        Assert.Equal(after.Job.Status.ToString(), read.JobStatus);
        Assert.Null(read.Result);
        Assert.Equal(read, await s.Read());
        Assert.Equal(JsonSerializer.Serialize(initial.Catalog), JsonSerializer.Serialize(after.Catalog));
        Assert.Equal(JsonSerializer.Serialize(initial.Version), JsonSerializer.Serialize(after.Version));
        Assert.Equal(JsonSerializer.Serialize(initial.Floor), JsonSerializer.Serialize(after.Floor));
        Assert.Equal(JsonSerializer.Serialize(initial.Locations), JsonSerializer.Serialize(after.Locations));
        Assert.Empty(after.Racks);
        Assert.Empty(after.Levels);
        Assert.Null(after.Batch);
        Assert.Empty(after.Records);
    }
}
