using System.Text.Json;
using ClosedXML.Excel;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.WebApi.Services;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(CP6.Tests.Erp.ImportFixtureStartup))]

namespace CP6.Tests.Erp;

// 仅隔离旧应用回归安装模拟资格，未加载测试宿主的预览必须保持 UNKNOWN。
public sealed class ImportFixtureStartup : Microsoft.AspNetCore.Hosting.IHostingStartup
{
    internal const string Flag = "CP6_SPACE_IMPORT_QUALIFIED_FIXTURE";

    public void Configure(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        if (Environment.GetEnvironmentVariable(Flag) == "1")
            builder.ConfigureServices(services => services.AddSingleton<ISpaceImportQualification, SimulatedImportQualification>());
    }
}

internal sealed class SimulatedImportQualification : ISpaceImportQualification
{
    public bool Active { get; set; } = true;

    public bool IsApproved(Guid tenantId, Guid siteId, string provider, string version, Guid mappingId,
        int mappingVersion, string definitionSha256) =>
        Active && provider == "fixture" && version == "1.0" && mappingId != Guid.Empty && mappingVersion == 1 &&
        definitionSha256.Length == 64 && tenantId != Guid.Empty && siteId != Guid.Empty;
}

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceImportPreview_unproven_provider_keeps_original_and_denies_confirmation()
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        await GrantSpaceDesignActions(writer, "model:read", "model:edit");
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var space = SpaceDesignContext(connection, execution);
        await space.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(space, execution, site);
        var root = NewUnderlayFileRoot();
        var settings = SpaceDesignSettings(writer.Tenant, site);
        settings["Space__Files__RootPath"] = root;
        await using var host = await AuthenticationApiProcess.Start(connection, settings);
        var actor = await Login(host, writer);
        var input = await PrepareExcelCadWrite(host, actor, space, execution, version, floor, lease, root, "preview");
        var path = input.Path[..input.Path.LastIndexOf('/')];
        using var get = await host.Send(OperationsRequest(actor, HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var document = (await get.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.False(document["canConfirm"]!.GetValue<bool>());
        var proof = Assert.IsType<JsonObject>(document["importPreview"]);
        Assert.Equal("UNKNOWN", proof["providerStatus"]!.GetValue<string>());
        Assert.Equal(1, proof["memberCount"]!.GetValue<int>());
        Assert.Equal("LOCAL_MM_Z_UP", proof["coordinates"]!["targetFloor"]!["coordinateSystem"]!.GetValue<string>());
        Assert.Equal(1m, proof["coordinates"]!["confirmedScaleToMillimeters"]!.GetValue<decimal>());
        Assert.True(get.Headers.CacheControl?.NoStore);
        foreach (var kind in new[] { "excel", "cad" })
        {
            var fileId = proof[kind]!["fileId"]!.GetValue<Guid>();
            var file = await space.Files.AsNoTracking().SingleAsync(x => x.Id == fileId);
            Assert.Equal(file.Sha256, proof[kind]!["sha256"]!.GetValue<string>());
            using var download = await host.Send(OperationsRequest(actor, HttpMethod.Get, $"{path}/files/{fileId:D}"));
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal(file.Sha256, ExcelCadHash(await download.Content.ReadAsByteArrayAsync()));
            Assert.True(download.Headers.CacheControl?.NoStore);
        }
        using var refused = await SendExcelCadWrite(host, actor, input);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.False(await space.Jobs.AnyAsync(x => x.JobType == SpaceJobType.ExcelCadApply));
        var lookupPath = $"{path}/review-operations/{Guid.NewGuid():D}";
        using var empty = await host.Send(OperationsRequest(actor, HttpMethod.Get, lookupPath));
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        Assert.Equal("UNREGISTERED", (await empty.Content.ReadFromJsonAsync<JsonObject>())!["state"]!.GetValue<string>());
        var original = await space.Jobs.AsNoTracking().SingleAsync(x => x.JobType == SpaceJobType.ExcelCadMatch);
        var request = new StartSpaceExcelCadMatchRequest(document["excelSourceId"]!.GetValue<Guid>(),
            document["preflightJobId"]!.GetValue<Guid>(), document["cadSourceId"]!.GetValue<Guid>(),
            document["cadParseJobId"]!.GetValue<Guid>(), floor.LogicalId, version.ContentRevision);
        var start = input with { Path = path[..path.LastIndexOf('/')], Body = request, Key = "replay" };
        using var admitted = await SendExcelCadWrite(host, actor, start);
        Assert.Equal(HttpStatusCode.Accepted, admitted.StatusCode);
        using var replay = await SendExcelCadWrite(host, actor, start);
        Assert.True(replay.Headers.GetValues("Idempotent-Replay").Single() == "true");
        var exactFile = proof["excel"]!["fileId"]!.GetValue<Guid>();
        var typed = document.Deserialize<SpaceExcelCadMatchDto>(ExcelCadJson)!;
        var correction = Review(request, typed, 27);
        var invalidRequest = correction with { Review = correction.Review! with { Reason = " " } };
        using var invalid = await SendExcelCadWrite(host, actor, start with { Body = invalidRequest, Key = "invalid" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        var changed = correction with { Review = correction.Review! with { ArtifactPayloadSha256 = new string('f', 64) } };
        using var mismatch = await SendExcelCadWrite(host, actor, start with { Body = changed, Key = "changed" });
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        var operationId = Guid.NewGuid();
        var command = start with { Body = correction, Key = operationId.ToString("D") };
        using var submitted = await SendExcelCadWrite(host, actor, command);
        Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
        using var lookup = await host.Send(OperationsRequest(actor, HttpMethod.Get,
            $"{path}/review-operations/{operationId:D}"));
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        var result = (await lookup.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("REGISTERED", result["state"]!.GetValue<string>());
        Assert.Equal(27, result["review"]!["after"]!["xMillimeters"]!.GetValue<int>());
        // 只在隔离测试明确指定证据目录时导出合成 DTO，供组件合同测试复用。
        if (Environment.GetEnvironmentVariable("CP6_SPACE_IMPORT_SAMPLE") is { Length: > 0 } destination)
        {
            var sample = JsonSerializer.Serialize(new { page = document, lookup = result, request = correction }, ExcelCadJson);
            await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            await target.WriteAsync(System.Text.Encoding.UTF8.GetBytes(sample));
        }
        using var malformed = await host.Send(OperationsRequest(actor, HttpMethod.Post, start.Path, correction));
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.True(malformed.Headers.CacheControl?.NoStore, "400 缺少 no-store");
        Assert.True(invalid.Headers.CacheControl?.NoStore, "422 缺少 no-store");
        Assert.True(mismatch.Headers.CacheControl?.NoStore, "409 缺少 no-store");
        Assert.True(submitted.Headers.CacheControl?.NoStore);
        Assert.True(lookup.Headers.CacheControl?.NoStore);
        var wrong = await Hidden($"{path}/files/{Guid.NewGuid():D}");
        var unknown = await Hidden($"{start.Path}/{Guid.NewGuid():D}");
        Assert.Equal(wrong, unknown);
        var menu = await writer.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "space");
        // 菜单由同一隔离库中的各用例共享。撤权探针结束后恢复原值，避免污染后续审核。
        var enabled = menu.Enable;
        try
        {
            menu.Enable = false;
            await writer.Db.SaveChangesAsync();
            Assert.Equal(unknown, await Hidden(path));
            Assert.Equal(unknown, await Hidden(lookupPath));
            Assert.Equal(wrong, await Hidden($"{path}/files/{exactFile:D}"));
            using var denied = await SendExcelCadWrite(host, actor, start);
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            Assert.Equal(unknown, await denied.Content.ReadAsByteArrayAsync());
            Assert.True(denied.Headers.CacheControl?.NoStore);
        }
        finally
        {
            menu.Enable = enabled;
            await writer.Db.SaveChangesAsync();
        }
        using var restored = await host.Send(OperationsRequest(actor, HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.Equal(original.Id, document["jobId"]!.GetValue<Guid>());

        async Task<byte[]> Hidden(string url)
        {
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Get, url));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceImportPreview_member_upload_pages_history_and_revocation()
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        await GrantSpaceDesignActions(writer, "model:read", "model:edit", SpaceSourceUploadAction);
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var owner = SpaceDesignContext(connection, execution);
        await owner.Database.MigrateAsync();
        var (version, floor, _) = await SeedSpaceDesignDraft(owner, execution, site);
        var member = "import_" + Guid.NewGuid().ToString("N");
        await GrantImportGroup(owner, member);
        await using var space = SpaceDesignContext(connection, execution);
        await space.Database.OpenConnectionAsync();
        using var quote = new NpgsqlCommandBuilder();
        var switchRole = "SET ROLE " + quote.QuoteIdentifier(member);
        await space.Database.ExecuteSqlRawAsync(switchRole);
        var access = new UnderlayTestSiteAccess(site);
        var clock = new SystemSpaceClock();
        var authority = new ImportAuthority(writer.User);
        var root = NewUnderlayFileRoot();
        var files = new FileSystemSpaceFileStore(new SpaceFileStorageOptions { RootPath = root });
        var upload = new SpaceFileUploadService(execution, files, new EfSpaceFileCatalog(space));
        var sources = new SpaceSourceCoordinator(execution);
        var mappings = new SpaceExcelMappingService(space, execution, clock);
        var excel = new SpaceExcelPreflightService(space, execution, access, upload, sources, mappings, clock, files, authority);
        var cad = new SpaceCadParseService(space, execution, access, upload, sources, clock, files, writeAuthority: authority);
        var profile = await mappings.GetProfileAsync(SpaceExcelMappingService.SystemStandardProfileId, 1);
        var original = BuildExcelCadWorkbook(floor.FloorCode, profile.Definition);
        var data = ImportWorkbook(original, profile.Definition);
        const string type = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        async Task<UploadSpaceExcelSourceResponse> Upload(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes);
            return await excel.UploadAsync(version.Id, "racks.xlsx", type, stream);
        }
        var first = await Upload(data);
        var retry = await Upload(data);
        Assert.True(retry.Reused);
        Assert.Equal(first.File.Id, retry.File.Id);
        var another = await Upload(original);
        Assert.NotEqual(first.File.Id, another.File.Id);
        var drawing = SourceUploadSample.For("cad", version.Id);
        using var input = new MemoryStream(drawing.Bytes);
        var uploaded = await cad.UploadAsync(version.Id, SpaceCadSourceFormat.Dxf, drawing.Name, drawing.ContentType, input);
        var draft = await owner.Versions.AsNoTracking().SingleAsync(x => x.Id == version.Id);
        using var services = ImportFiles(files);
        using var core = ImportCore(connection);
        var worker = new SpaceExcelCadMatchJobStepExecutor(space, services, new OpenXmlSpaceExcelWorkbookReader(), mappings,
            new SpaceArtifactWriteAuthority(core.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System));
        var matches = new SpaceExcelCadMatchService(space, execution, access, new ImportCursor(), services, clock, authority);
        var pending = new StartSpaceExcelCadMatchRequest(first.Source.Id, Guid.NewGuid(), uploaded.Source.Id,
            Guid.NewGuid(), floor.LogicalId, draft.ContentRevision);
        var scan = await Assert.ThrowsAsync<SpaceProblemException>(() => matches.StartAsync(version.Id, pending, "waiting"));
        Assert.Equal(422, scan.StatusCode);
        Assert.False(await owner.Jobs.AnyAsync(x => x.JobType == SpaceJobType.ExcelCadMatch));
        // 使用真实上传的文件，模拟隔离扫描和已固定的 CAD 解析响应。每次只建一套图纸和工作簿。
        var request = await SeedExcelCadPreviewReady(owner, execution, draft, floor, files, profile, data,
            first.Source.Id, uploaded.Source.Id);
        space.ChangeTracker.Clear();
        var start = await matches.StartAsync(version.Id, request, "source");
        await Produce(start.JobId);
        var page = await Read(start.JobId);
        var detail = Assert.IsType<SpaceImportPreviewDto>(page.ImportPreview);
        Assert.False(page.CanConfirm);
        Assert.Equal(first.File.Id, detail.Excel.FileId);
        Assert.Equal(drawing.Sha256, detail.Cad.Sha256);
        Assert.Equal(3, detail.MemberCount);
        Assert.Equal(2, page.Summary!.ConflictCount);
        Assert.Single(page.Rows);
        Assert.NotNull(page.NextCursor);
        var next = await Read(start.JobId, cursor: page.NextCursor);
        var filtered = await Read(start.JobId, "Unmatched");
        Assert.Single(filtered.Rows);
        Assert.Equal(page.ArtifactPayloadSha256, next.ArtifactPayloadSha256);
        Assert.Equal(page.ArtifactPayloadSha256, filtered.ArtifactPayloadSha256);
        Assert.Equal(page.Summary, filtered.Summary);
        Assert.Equal(page.Summary, next.Summary);
        Assert.NotEqual(page.Rows[0].ExcelRowId, next.Rows[0].ExcelRowId);
        var archive = await matches.DownloadAsync(version.Id, start.JobId, detail.ArtifactFileId);
        await using (archive.Content)
        {
            using var reader = new StreamReader(archive.Content);
            var sealedMatch = SpaceExcelCadMatchArtifact.Deserialize(await reader.ReadToEndAsync());
            Assert.Equal(3, sealedMatch.Import!.Members.Count);
            Assert.Equal(3, sealedMatch.Preview.Rows.Count);
            Assert.All(sealedMatch.Import.Members, m => Assert.Equal(detail.Coordinates.TransformSha256, m.TransformSha256));
            Assert.Equal(2, sealedMatch.Preview.Rows.Count(x => x.Disposition == SpaceExcelCadMatchDisposition.Conflict));
        }
        var review = Review(request, filtered, 25);
        var operationId = Guid.NewGuid();
        var corrected = await matches.StartAsync(version.Id, review, operationId.ToString("D"));
        var registered = await matches.LookupReviewAsync(version.Id, start.JobId, operationId, default);
        Assert.Equal("REGISTERED", registered.State);
        Assert.Equal(corrected.JobId, registered.JobId);
        Assert.Equal(review.Review!.ExcelRowId, registered.Review!.ExcelRowId);
        await Produce(corrected.JobId);
        var after = await Read(corrected.JobId, "Unmatched");
        var decision = Assert.Single(after.ImportPreview!.Reviews);
        Assert.Equal(0m, decision.Before.XMillimeters);
        Assert.Equal(25m, decision.After.XMillimeters);
        Assert.Equal(writer.User, decision.ActorId);
        Assert.Equal("现场复尺", decision.Reason);
        Assert.Equal(25m, Assert.Single(after.Rows).Values.XMillimeters);
        Assert.Equal(2, after.Summary!.ConflictCount);
        Assert.Equal(start.JobId, decision.ParentJobId);
        Assert.Equal(corrected.JobId, (await Read(start.JobId)).ImportPreview!.SuccessorJobId);
        Assert.Equal(page.ArtifactPayloadSha256, (await Read(start.JobId)).ArtifactPayloadSha256);
        Assert.Equal(corrected.JobId, (await matches.StartAsync(version.Id, review, operationId.ToString("D"))).JobId);
        Assert.Empty(await owner.ElementCommandBatches.AsNoTracking().ToArrayAsync());
        var source = await owner.Sources.SingleAsync(x => x.Id == first.Source.Id);
        source.ConfigureImport("new-parser", profile.Id, profile.Version, null, null, null);
        await owner.SaveChangesAsync();
        var stale = await Read(corrected.JobId);
        Assert.False(stale.ImportPreview!.IsCurrent);
        Assert.Equal(SpaceExcelPreflightJobProcessor.Version, stale.ImportPreview.Excel.ParserVersion);
        Assert.Equal(after.ArtifactPayloadSha256, stale.ArtifactPayloadSha256);
        await Assert.ThrowsAsync<SpaceProblemException>(() => matches.StartAsync(version.Id, Review(request, after, 80), "stale"));
        var revoke = "REVOKE " + quote.QuoteIdentifier(member + "_group") + " FROM " + quote.QuoteIdentifier(member);
        await owner.Database.ExecuteSqlRawAsync(revoke);
        var denied = await Assert.ThrowsAsync<PostgresException>(() => Read(start.JobId));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        await space.Database.ExecuteSqlRawAsync("RESET ROLE");

        Task Produce(Guid jobId) => RunExcelCadFixtureStep(space, jobId, SpaceExcelCadMatchJobProcessor.Version,
            SpaceExcelCadMatchJobProcessor.PersistMatchArtifact, worker.ExecuteAsync);
        Task<SpaceExcelCadMatchDto> Read(Guid jobId, string? filter = null, string? cursor = null) =>
            matches.GetAsync(version.Id, jobId, filter, null, null, false, 1, cursor);
    }

    private static StartSpaceExcelCadMatchRequest Review(StartSpaceExcelCadMatchRequest request,
        SpaceExcelCadMatchDto page, int x) => request with
    {
        Review = new(page.JobId, page.ArtifactPayloadSha256!, page.Rows[0].ExcelRowId,
            page.Rows[0].MatchEvidenceSha256, "Correct", "现场复尺", x, 30)
    };

    private static byte[] ImportWorkbook(byte[] original, SpaceExcelMappingDefinitionDto definition)
    {
        using var input = new MemoryStream(original);
        using var workbook = new XLWorkbook(input);
        var sheet = definition.Sheets.Single(s => s.TargetSheet == "Racks");
        var target = workbook.Worksheet(sheet.SourceSheet);
        for (var i = 0; i < sheet.Columns.Count; i++)
        {
            var value = target.Cell(sheet.DataStartRow, i + 1).Value;
            target.Cell(sheet.DataStartRow + 1, i + 1).Value = value;
            target.Cell(sheet.DataStartRow + 2, i + 1).Value = value;
            if (sheet.Columns[i].TargetField == "RackCode")
            {
                target.Cell(sheet.DataStartRow + 1, i + 1).Value = "H:160";
                target.Cell(sheet.DataStartRow + 2, i + 1).Value = "R-003";
            }
        }
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static ServiceProvider ImportFiles(FileSystemSpaceFileStore files) => new ServiceCollection()
        .AddSingleton<ISpaceFileStore>(files).AddSingleton<ISpaceQuarantineStore>(files).BuildServiceProvider();

    private static ServiceProvider ImportCore(string connection) => new ServiceCollection()
        .AddScoped<ITenantContext, TenantContext>()
        .AddScoped(provider => new CP6Context(new DbContextOptionsBuilder<CP6Context>().UseNpgsql(connection).Options,
            provider.GetRequiredService<ITenantContext>())).BuildServiceProvider();

    private sealed class ImportCursor : ISpaceCursorCodec
    {
        public string Encode(SpaceCursorState state) => JsonSerializer.Serialize(state);
        public SpaceCursorState Decode(string cursor, string expectedResource, string expectedFilterHash)
        {
            var state = JsonSerializer.Deserialize<SpaceCursorState>(cursor)!;
            Assert.Equal(expectedResource, state.Resource);
            Assert.Equal(expectedFilterHash, state.FilterHash);
            return state;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceImportPreview_review_race_rollback_lost_ack_and_frozen_worker()
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        await GrantSpaceDesignActions(writer, "model:read", "model:edit", "model:publish");
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (version, floor, _) = await SeedSpaceDesignDraft(db, execution, site, storeLease: false);
        var root = NewUnderlayFileRoot();
        var store = new FileSystemSpaceFileStore(new SpaceFileStorageOptions { RootPath = root });
        using var services = ImportFiles(store);
        using var core = ImportCore(connection);
        var clock = new SystemSpaceClock();
        var mappings = new SpaceExcelMappingService(db, execution, clock);
        var profile = await mappings.GetProfileAsync(SpaceExcelMappingService.SystemStandardProfileId, 1);
        var request = await SeedExcelCadPreviewReady(db, execution, version, floor, store, profile);
        var access = new UnderlayTestSiteAccess(site);
        var authority = new ImportAuthority(writer.User);
        SpaceExcelCadMatchService Service(SpaceContext context, SpaceDesignExecution principal) =>
            new(context, principal, access, new ImportCursor(), services, clock, principal == execution ? authority : new ImportAuthority(principal.ActorId));
        var service = Service(db, execution);
        var worker = new SpaceExcelCadMatchJobStepExecutor(db, services, new OpenXmlSpaceExcelWorkbookReader(), mappings,
            new SpaceArtifactWriteAuthority(core.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System));
        var initial = await service.StartAsync(version.Id, request, "original");
        await Produce(initial.JobId);
        var page = await Read(initial.JobId);
        var review = Review(request, page, 55);
        var count = await db.Jobs.CountAsync();
        var records = await db.IdempotencyRecords.CountAsync();
        authority.FailCommit = true;
        var failure = await Assert.ThrowsAsync<SpaceProblemException>(() => service.StartAsync(version.Id, review, "rollback"));
        Assert.Equal("FIXTURE_ROLLBACK", failure.Code);
        authority.FailCommit = false;
        Assert.Equal(count, await db.Jobs.CountAsync());
        Assert.Equal(records, await db.IdempotencyRecords.CountAsync());
        Assert.Null((await Read(initial.JobId)).ImportPreview!.SuccessorJobId);
        var other = await service.StartAsync(version.Id, request, "another");
        await Produce(other.JobId);
        var wrong = review with { Review = review.Review! with { ParentJobId = other.JobId } };
        Assert.Equal(409, (await Assert.ThrowsAsync<SpaceProblemException>(
            () => service.StartAsync(version.Id, wrong, "wrong"))).StatusCode);
        var blank = review with { Review = review.Review! with { Reason = "  " } };
        Assert.Equal(422, (await Assert.ThrowsAsync<SpaceProblemException>(
            () => service.StartAsync(version.Id, blank, "blank"))).StatusCode);

        var reviewer = new CP6.Entity.DomainModels.Sys.Sys_User { UserName = "reviewer", RoleId = 72 };
        writer.Db.Sys_Users.Add(reviewer);
        await writer.Db.SaveChangesAsync();
        var second = new SpaceDesignExecution(writer.Tenant, reviewer.Id);
        var competitors = await Task.WhenAll(Compete(execution, 55), Compete(second, 99));
        Assert.Single(competitors, x => x != null);
        var winner = competitors.Single(x => x != null)!;
        await Produce(winner.JobId);
        var after = await Read(winner.JobId);
        var decision = Assert.Single(after.ImportPreview!.Reviews);
        Assert.Equal(competitors[0] == null ? second.ActorId : writer.User, decision.ActorId);
        Assert.Equal(competitors[0] == null ? 99 : 55, decision.After.XMillimeters);
        Assert.Equal(winner.JobId, (await Read(initial.JobId)).ImportPreview!.SuccessorJobId);
        var next = Review(request, after, 124);
        var fault = new UnderlayCommitFault { Armed = true };
        var options = new DbContextOptionsBuilder<SpaceContext>().UseNpgsql(connection).AddInterceptors(fault);
        await using (var interrupted = new SpaceContext(options.Options, execution, clock))
        {
            var lost = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                Service(interrupted, execution).StartAsync(version.Id, next, "lost"));
            Assert.Equal("FIXTURE_UPLOAD_INTERRUPTED", lost.Code);
        }
        var recovered = await service.StartAsync(version.Id, next, "lost");
        Assert.True(recovered.IdempotentReplay);
        Assert.Equal(recovered.JobId, (await Read(winner.JobId)).ImportPreview!.SuccessorJobId);
        Assert.Equal(count + 3, await db.Jobs.CountAsync());
        var before = await db.Artifacts.CountAsync();
        await Freezer(writer).FreezeAsync(await ReadyInput(writer, db, site, version.Id));
        var late = await Assert.ThrowsAsync<SpaceJobProcessingException>(() => Produce(recovered.JobId));
        Assert.Equal("SOURCE_VERSION_FROZEN", late.ErrorCode);
        Assert.Equal(before, await db.Artifacts.CountAsync());
        var retained = await Read(winner.JobId);
        Assert.False(retained.CanConfirm);
        Assert.False(retained.ImportPreview!.IsCurrent);
        Assert.Equal(after.ArtifactPayloadSha256, retained.ArtifactPayloadSha256);
        Assert.Equal(decision, Assert.Single(retained.ImportPreview.Reviews));
        Assert.True((await service.StartAsync(version.Id, next, "lost")).IdempotentReplay);
        Assert.Empty(await db.ElementCommandBatches.ToArrayAsync());

        async Task<StartSpaceExcelCadMatchResponse?> Compete(SpaceDesignExecution principal, int x)
        {
            await using var writerDb = SpaceDesignContext(connection, principal);
            try { return await Service(writerDb, principal).StartAsync(version.Id, Review(request, page, x), $"race-{x}"); }
            catch (SpaceProblemException error) when (error.StatusCode == 409) { return null; }
        }

        Task Produce(Guid job) => RunExcelCadFixtureStep(db, job, SpaceExcelCadMatchJobProcessor.Version,
            SpaceExcelCadMatchJobProcessor.PersistMatchArtifact, worker.ExecuteAsync);
        Task<SpaceExcelCadMatchDto> Read(Guid job) => service.GetAsync(version.Id, job, null, null, null, false, 5, null);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceImportPreview_whole_workbook_expired_license_and_review_successors()
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        await GrantSpaceDesignActions(writer, "model:read", "model:edit");
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(db, execution, site);
        var root = NewUnderlayFileRoot();
        var store = new FileSystemSpaceFileStore(new SpaceFileStorageOptions { RootPath = root });
        var license = new SimulatedImportQualification();
        using var services = new ServiceCollection().AddSingleton<ISpaceFileStore>(store)
            .AddSingleton<ISpaceQuarantineStore>(store).AddSingleton<ISpaceImportQualification>(license).BuildServiceProvider();
        using var core = ImportCore(connection);
        var clock = new SystemSpaceClock();
        var mappings = new SpaceExcelMappingService(db, execution, clock);
        var profile = await mappings.GetProfileAsync(SpaceExcelMappingService.SystemStandardProfileId, 1);
        var sheet = BuildApplyHierarchyWorkbook(floor.FloorCode, profile.Definition);
        var request = await SeedExcelCadPreviewReady(db, execution, version, floor, store, profile, sheet);
        var access = new UnderlayTestSiteAccess(site);
        var authority = new ImportAuthority(writer.User);
        var service = new SpaceExcelCadMatchService(db, execution, access, new ImportCursor(), services, clock, authority);
        var worker = new SpaceExcelCadMatchJobStepExecutor(db, services, new OpenXmlSpaceExcelWorkbookReader(), mappings,
            new SpaceArtifactWriteAuthority(core.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System));
        var first = await Preview(request);
        Assert.True(first.CanConfirm);
        var proof = first.ImportPreview!;
        Assert.Equal("QUALIFIED", proof.ProviderStatus);
        Assert.Equal(3, proof.MemberCount);
        var archive = await service.DownloadAsync(version.Id, first.JobId, proof.ArtifactFileId);
        using (var reader = new StreamReader(archive.Content))
        {
            var artifact = SpaceExcelCadMatchArtifact.Deserialize(await reader.ReadToEndAsync());
            var location = Assert.Single(artifact.Import!.Members, m => m.TargetSheet == "Locations");
            Assert.Equal("L-001", location.Values["LocationCode"]);
            Assert.Equal("R-001", location.Values["RackCode"]);
            Assert.True(location.RowNumber > 0 && !string.IsNullOrWhiteSpace(location.SourceSheet));
            Assert.Equal(proof.Coordinates.TransformSha256, location.TransformSha256);
        }
        license.Active = false;
        var expired = await Read(first.JobId);
        Assert.False(expired.CanConfirm);
        Assert.Equal("UNKNOWN", expired.ImportPreview!.ProviderStatus);
        Assert.Equal(first.ArtifactPayloadSha256, expired.ArtifactPayloadSha256);
        var apply = new SpaceExcelCadApplyService(db, execution, access, services, clock, authority);
        var refused = await Assert.ThrowsAsync<SpaceProblemException>(() => apply.ConfirmAsync(version.Id,
            first.JobId, new(true, first.ArtifactId!.Value, first.ArtifactPayloadSha256!, version.ContentRevision,
                lease.ClientInstanceId, lease.LeaseId, floor.Revision), "expired"));
        Assert.Equal(422, refused.StatusCode);
        license.Active = true;
        var accepted = await Decide(first, "Accept");
        var rejected = await Decide(accepted, "Reject");
        Assert.False(accepted.CanConfirm);
        Assert.False(rejected.CanConfirm);
        Assert.Equal(new[] { "Accept", "Reject" }, rejected.ImportPreview!.Reviews.Select(r => r.Decision));
        Assert.False((await Read(first.JobId)).CanConfirm);
        Assert.Equal(3, rejected.ImportPreview.MemberCount);
        Assert.Equal(0, await db.Jobs.CountAsync(j => j.JobType == SpaceJobType.ExcelCadApply));
        Assert.Empty(await db.WmsReceipts.ToArrayAsync());
        Assert.Empty(await db.ElementCommandBatches.ToArrayAsync());
        var cad = await db.Sources.SingleAsync(s => s.Id == request.CadSourceId);
        cad.ConfigureImport(cad.ParserVersion!, cad.MappingProfileId, cad.MappingProfileVersion + 1,
            cad.Unit, cad.ScaleToMillimeters, cad.TransformJson);
        await db.SaveChangesAsync();
        var old = await Read(rejected.JobId);
        Assert.False(old.ImportPreview!.IsCurrent);
        Assert.Equal(proof.Cad.MappingProfileVersion, old.ImportPreview.Cad.MappingProfileVersion);
        Assert.Equal(rejected.ArtifactPayloadSha256, old.ArtifactPayloadSha256);
        await Assert.ThrowsAsync<SpaceProblemException>(() => service.StartAsync(version.Id, request, "changed"));
        var retention = new EfSpaceFileRetentionStore(db);
        foreach (var file in new[] { proof.Cad.FileId, proof.Excel.FileId, proof.CadArtifactFileId, proof.ArtifactFileId })
        {
            var result = await retention.TryTombstoneAsync(writer.Tenant, file, DateTime.UtcNow, false);
            Assert.Equal(SpaceFileTombstoneStatus.Referenced, result.Status);
        }

        Task<SpaceExcelCadMatchDto> Decide(SpaceExcelCadMatchDto parent, string decision) =>
            Preview(request with { Review = new(parent.JobId, parent.ArtifactPayloadSha256!, parent.Rows[0].ExcelRowId,
                parent.Rows[0].MatchEvidenceSha256, decision, "复核原图") });
        Task<SpaceExcelCadMatchDto> Read(Guid job) => service.GetAsync(version.Id, job, null, null, null, false, 5, null);
        async Task<SpaceExcelCadMatchDto> Preview(StartSpaceExcelCadMatchRequest body)
        {
            var result = await service.StartAsync(version.Id, body, Guid.NewGuid().ToString("D"));
            await RunExcelCadFixtureStep(db, result.JobId, SpaceExcelCadMatchJobProcessor.Version,
                SpaceExcelCadMatchJobProcessor.PersistMatchArtifact, worker.ExecuteAsync);
            return await Read(result.JobId);
        }
    }

    [CurrentPermissionPostgresFact]
    public Task SpaceImportR1_meter_correction() => VerifyImportCorrection(1000m);

    [CurrentPermissionPostgresFact]
    public Task SpaceImportR1_inch_correction() => VerifyImportCorrection(25.4m);

    [CurrentPermissionPostgresFact]
    public Task SpaceImportR1_default_without_column() => VerifyImportCorrection(1000m, defaults: true);

    [CurrentPermissionPostgresFact]
    public Task SpaceImportR1_empty_cell() => VerifyImportCorrection(25.4m, empty: true);

    [CurrentPermissionPostgresFact]
    public Task SpaceImportR1_unitless_confirm_millimeter() => VerifyImportCorrection(manualUnit: SpaceCadUnit.Millimeter);

    [CurrentPermissionPostgresFact]
    public Task SpaceImportR1_unitless_confirm_meter() => VerifyImportCorrection(manualUnit: SpaceCadUnit.Meter);

    [CurrentPermissionPostgresFact]
    public Task SpaceImportR1_reviewer_minimal_grants() => VerifyImportCorrection(reviewer: true);

    private async Task VerifyImportCorrection(decimal? multiplier = null, bool defaults = false, bool empty = false,
        SpaceCadUnit? manualUnit = null, bool reviewer = false)
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        if (manualUnit.HasValue)
            await GrantSpaceDesignActions(writer, "model:read", "model:edit", SpaceSourceUploadAction);
        else
            await GrantSpaceDesignActions(writer, "model:read", "model:edit");
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (version, floor, _) = await SeedSpaceDesignDraft(db, execution, site);
        var store = new FileSystemSpaceFileStore(new SpaceFileStorageOptions { RootPath = NewUnderlayFileRoot() });
        using var services = ImportFiles(store);
        using var core = ImportCore(connection);
        var clock = new SystemSpaceClock();
        var authority = new ImportAuthority(writer.User);
        var access = new UnderlayTestSiteAccess(site);
        var mappings = new SpaceExcelMappingService(db, execution, clock, authority);
        var profile = await mappings.GetProfileAsync(SpaceExcelMappingService.SystemStandardProfileId, 1);
        var bytes = BuildExcelCadWorkbook(floor.FloorCode, profile.Definition);
        if (multiplier.HasValue)
        {
            var definition = profile.Definition with
            {
                EmptyValuePolicy = "UseDefault",
                Sheets = profile.Definition.Sheets.Select(s => s.TargetSheet != "Racks" ? s : s with
                {
                    Columns = s.Columns.Select(c => c.TargetField is "XMm" or "YMm" ? c with
                    {
                        SourceHeader = defaults ? null : c.SourceHeader,
                        DefaultValue = defaults || empty ? "5" : null,
                        UnitConversionMultiplier = multiplier
                    } : c).ToArray()
                }).ToArray()
            };
            profile = (await mappings.SaveProfileAsync(new(null, "实测换算", definition), "mapping")).Profile;
            if (empty || defaults)
            {
                using var input = new MemoryStream(bytes);
                using var workbook = new XLWorkbook(input);
                var sheet = definition.Sheets.Single(s => s.TargetSheet == "Racks");
                var data = workbook.Worksheet(sheet.SourceSheet);
                for (var i = 0; i < sheet.Columns.Count; i++)
                {
                    if (sheet.Columns[i].TargetField is not ("XMm" or "YMm")) continue;
                    data.Cell(sheet.DataStartRow, i + 1).Clear();
                    if (defaults) data.Cell(sheet.HeaderRow, i + 1).Clear();
                }
                using var output = new MemoryStream();
                workbook.SaveAs(output);
                bytes = output.ToArray();
            }
        }
        var request = await SeedExcelCadPreviewReady(db, execution, version, floor, store, profile, bytes,
            manualUnit: manualUnit);
        var worker = new SpaceExcelCadMatchJobStepExecutor(db, services, new OpenXmlSpaceExcelWorkbookReader(), mappings,
            new SpaceArtifactWriteAuthority(core.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System));
        var service = new SpaceExcelCadMatchService(db, execution, access, new ImportCursor(), services, clock, authority);
        var first = await service.StartAsync(version.Id, request, "original");
        await Produce(first.JobId);
        await using var reader = SpaceDesignContext(connection, execution);
        var reviewService = new SpaceExcelCadMatchService(reader, execution, access, new ImportCursor(), services, clock, authority);
        if (reviewer)
        {
            var member = "review_" + Guid.NewGuid().ToString("N");
            await GrantImportGroup(db, member, reviewOnly: true);
            await reader.Database.OpenConnectionAsync();
            using var quote = new NpgsqlCommandBuilder();
            var selectRole = "SET ROLE " + quote.QuoteIdentifier(member);
            await reader.Database.ExecuteSqlRawAsync(selectRole);
            var error = await Assert.ThrowsAsync<PostgresException>(() => Read(first.JobId));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
            Assert.Contains("job_inputs", error.MessageText);
            var grant = "GRANT SELECT ON cp6_space_gate_v1.job_inputs TO " + quote.QuoteIdentifier(member + "_group");
            await db.Database.ExecuteSqlRawAsync(grant);
        }
        var page = await Read(first.JobId);
        var proof = Assert.IsType<SpaceImportPreviewDto>(page.ImportPreview);
        Assert.True(proof.IsCurrent);
        Assert.Equal(ExcelCadHash(bytes), proof.Excel.Sha256);
        Assert.Equal(profile.DefinitionHash, proof.Excel.MappingDefinitionSha256);
        if (manualUnit.HasValue)
        {
            var coordinates = proof.Coordinates;
            Assert.Equal(SpaceCadUnit.Unknown, coordinates.DetectedUnit);
            Assert.Null(coordinates.DetectedScaleToMillimeters);
            Assert.Equal(manualUnit.Value, coordinates.ConfirmedUnit);
            Assert.Equal(manualUnit == SpaceCadUnit.Meter ? 1000m : 1m, coordinates.ConfirmedScaleToMillimeters);
            Assert.Equal(new SpaceCadBoundsV1(0, 0, 1000, 1200), coordinates.PreparedBounds);
            Assert.Equal(1000m / coordinates.ConfirmedScaleToMillimeters, coordinates.SourceBounds!.MaxX);
        }
        var original = await reviewService.DownloadAsync(version.Id, first.JobId, proof.Excel.FileId);
        await using (original.Content)
        {
            using var copy = new MemoryStream();
            await original.Content.CopyToAsync(copy);
            Assert.Equal(bytes, copy.ToArray());
        }
        var id = Guid.NewGuid();
        Assert.Equal("UNREGISTERED", (await Lookup()).State);
        var corrected = await reviewService.StartAsync(version.Id, Review(request, page, 25), id.ToString("D"));
        var lookup = await Lookup();
        Assert.Equal("REGISTERED", lookup.State);
        Assert.Equal(corrected.JobId, lookup.JobId);
        await Produce(corrected.JobId);
        var result = await Read(corrected.JobId);
        var decision = Assert.Single(result.ImportPreview!.Reviews);
        Assert.Equal(defaults || empty ? 5m * multiplier!.Value : 0m, decision.Before.XMillimeters);
        Assert.Equal(writer.User, decision.ActorId);
        Assert.Equal("现场复尺", decision.Reason);
        Assert.Equal(decision.After, Assert.Single(result.Rows).Values);
        Assert.Equal(25m, decision.After.XMillimeters);
        Assert.Equal(30m, decision.After.YMillimeters);
        Assert.Equal(proof.OriginalProjectionSha256, result.ImportPreview.OriginalProjectionSha256);
        Assert.Equal(page.ArtifactPayloadSha256, (await Read(first.JobId)).ArtifactPayloadSha256);
        if (empty)
        {
            var next = await reviewService.StartAsync(version.Id, Review(request, result, 71), "correct-again");
            await Produce(next.JobId);
            var latest = await Read(next.JobId);
            Assert.Equal(71m, Assert.Single(latest.Rows).Values.XMillimeters);
            Assert.Equal(decision.After, latest.ImportPreview!.Reviews[1].Before);
            Assert.Equal(decision, latest.ImportPreview.Reviews[0]);
            Assert.Equal(result.ArtifactPayloadSha256, (await Read(corrected.JobId)).ArtifactPayloadSha256);
        }
        if (reviewer) await reader.Database.ExecuteSqlRawAsync("RESET ROLE");

        Task Produce(Guid job) => RunExcelCadFixtureStep(db, job, SpaceExcelCadMatchJobProcessor.Version,
            SpaceExcelCadMatchJobProcessor.PersistMatchArtifact, worker.ExecuteAsync);
        Task<SpaceExcelCadMatchDto> Read(Guid job) => reviewService.GetAsync(version.Id, job, null, null, null, false, 5, null);
        Task<SpaceImportReviewLookup> Lookup() => reviewService.LookupReviewAsync(version.Id, first.JobId, id, default);
    }

    private sealed class DrawingFixture(SpaceCadIrPackageV1 package, SpaceCadMappingProfileV1 profile) :
        ISpaceCadPreparationProvider, ISpaceCadMappingProfileCatalog
    {
        public Task<SpaceCadIrPackageV1> InspectAsync(SpaceCadPreparationProviderRequest request, Stream source,
            CancellationToken ct) => Task.FromResult(package);
        public Task<IReadOnlyList<SpaceCadMappingProfileV1>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SpaceCadMappingProfileV1>>([profile]);
        public Task<SpaceCadMappingProfileV1?> FindAsync(Guid profileId, int version, CancellationToken ct) =>
            Task.FromResult(profileId == profile.ProfileId && version == profile.Version ? profile : null);
    }

    private static async Task<PreviewSpaceCadPreparationResponse> PrepareUnitlessDrawing(SpaceContext db,
        SpaceDesignExecution execution, FileSystemSpaceFileStore store, SpaceModelSource source, SpaceCadIrPackageV1 package,
        SpaceCadMappingProfileV1 profile, SpaceFloorRevision floor, SpaceCadUnit unit)
    {
        var request = new PreviewSpaceCadPreparationRequest(floor.LogicalId, unit, new(0, 0), new(0, 0), 0,
            profile.ProfileId, profile.Version, []);
        SpaceCadPreparationService Service(SpaceCadIrPackageV1 data)
        {
            var fixture = new DrawingFixture(data, profile);
            return new(db, execution, new UnderlayTestSiteAccess(floor.SiteLogicalId), fixture, fixture, store,
                SpaceWorkerSandboxPolicy.FileSafetyDefault, new SystemSpaceClock(), new ImportAuthority(execution.ActorId));
        }
        var service = Service(package);
        var preview = await service.PreviewAsync(floor.ModelVersionId, source.Id, request);
        Assert.True(preview.ReadyForParsing);
        Assert.NotNull(preview.StartRequest);
        Assert.Null(preview.CoordinateAnalysis.SuggestedBoundsMillimeters);
        Assert.Equal(package.Document.Bounds, preview.CoordinateAnalysis.SourceBounds);
        var missing = await Assert.ThrowsAsync<SpaceProblemException>(() => service.PreviewAsync(
            floor.ModelVersionId, source.Id, request with { ConfirmedUnit = SpaceCadUnit.Unknown }));
        Assert.Equal(422, missing.StatusCode);
        Assert.Equal("SPACE_CAD_UNIT_UNKNOWN", missing.Code);
        foreach (var detected in new[] { SpaceCadUnit.Unknown, SpaceCadUnit.Meter })
        {
            var bad = package with { Document = package.Document with { Unit = detected, ScaleToMillimeters = 1 } };
            var invalid = await Assert.ThrowsAsync<SpaceProblemException>(() =>
                Service(bad).PreviewAsync(floor.ModelVersionId, source.Id, request));
            Assert.Equal(422, invalid.StatusCode);
            Assert.False(string.IsNullOrWhiteSpace(invalid.Detail));
        }
        var saved = await db.CadParsePreparations.AsNoTracking().SingleAsync(x => x.SourceId == source.Id);
        Assert.Equal(execution.ActorId, saved.CreatedBy);
        Assert.Equal(preview.StartRequest.CoordinateMetadataJson, saved.CoordinateMetadataJson);
        return preview;
    }

    private static async Task GrantImportGroup(SpaceContext db, string member, bool reviewOnly = false)
    {
        using var quote = new NpgsqlCommandBuilder();
        var group = quote.QuoteIdentifier(member + "_group");
        var login = quote.QuoteIdentifier(member);
        using var main = new CP6Context(new DbContextOptionsBuilder<CP6Context>()
            .UseNpgsql(db.Database.GetDbConnection()).Options, new TenantContext { CurrentTenantId = db.CurrentTenantId });
        var identity = new[] { "Sys_User", "Sys_Tenant", "Sys_Dept", "Sys_Role", "Sys_UserRole", "Sys_RoleMenu",
            "Sys_Menu", "Sys_MenuAction", "Sys_RoleAction", "Sys_RoleDataScope", "Sys_RoleFieldPerm" };
        var tables = string.Join(",", identity.Select(name =>
        {
            var entity = main.Model.GetEntityTypes().Single(e => e.ClrType.Name == name);
            return quote.QuoteIdentifier(entity.GetSchema() ?? "public") + "." + quote.QuoteIdentifier(entity.GetTableName()!);
        }));
        var grants = $"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {login} NOLOGIN;
            GRANT {group} TO {login};
            GRANT USAGE ON SCHEMA public,cp6_space_gate_v1,cp6_storage_space,cp6_authentication_v1,cp6_platform_admin_guard_v1 TO {group};
            GRANT USAGE ON SEQUENCE cp6_storage_space.rowversion_v1 TO {group};
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire() TO {group};
            GRANT SELECT ON {tables},public."Space_Model",public."Space_ModelIssue",cp6_space_gate_v1.heads TO {group};
            GRANT SELECT,UPDATE ON cp6_platform_admin_guard_v1.root TO {group};
            """;
        grants += reviewOnly ? $"""

            GRANT SELECT ON public."Space_ModelVersion",public."Space_ModelSource",public."Space_File",public."Space_Artifact" TO {group};
            GRANT SELECT,INSERT ON public."Space_Job",public."Space_IdempotencyRecord" TO {group};
            """ : $"""

            GRANT SELECT ON public."Space_FloorRevision",public."Space_ZoneRevision",
                public."Space_RackRevision",cp6_space_gate_v1.job_inputs TO {group};
            GRANT SELECT,UPDATE ON public."Space_ModelVersion" TO {group};
            GRANT UPDATE(lock_xact) ON cp6_space_gate_v1.heads TO {group};
            GRANT SELECT,INSERT,UPDATE ON public."Space_File",public."Space_ModelSource",public."Space_Job",
                public."Space_JobAttempt" TO {group};
            GRANT SELECT,INSERT ON public."Space_Artifact",public."Space_IdempotencyRecord" TO {group};
            """;
        await db.Database.ExecuteSqlRawAsync(grants);
    }

    private sealed class ImportAuthority(Guid actor) : ISpaceDesignWriteAuthority
    {
        public bool FailCommit { get; set; }

        public async Task AuthorizeAsync(SpaceContext db, string permission, CancellationToken ct, string? additionalPermission = null)
        {
            await using var main = new CP6Context(new DbContextOptionsBuilder<CP6Context>()
                .UseNpgsql(db.Database.GetDbConnection()).Options, new TenantContext { CurrentTenantId = db.CurrentTenantId });
            await main.Database.UseTransactionAsync(db.Database.CurrentTransaction!.GetDbTransaction(), ct);
            await AuthenticationCompletionGateV1.AcquireAsync(main, ct);
            var current = await new PermissionAggregator(main).BuildAsync(actor, ct);
            Assert.Contains(permission, current.ActionKeys);
            if (additionalPermission != null) Assert.Contains(additionalPermission, current.ActionKeys);
            Assert.True(await (from m in main.Sys_Menus join a in main.Sys_MenuActions on m.MenuId equals a.MenuId
                where m.MenuKey == "space" && m.Enable && a.ActionCode == "model:read" select a).AnyAsync(ct));
        }

        public Task ConfirmSessionAsync(SpaceContext db, CancellationToken ct)
        {
            if (FailCommit) throw new SpaceProblemException("FIXTURE_ROLLBACK", 503, "模拟提交前失败");
            return Task.CompletedTask;
        }
    }

}
