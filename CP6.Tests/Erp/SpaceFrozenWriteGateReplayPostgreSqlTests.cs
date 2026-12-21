using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData("excel")]
    [InlineData("start")]
    [InlineData("retry")]
    [InlineData("ai")]
    [InlineData("ai-recovery")]
    public async Task SpaceFrozen_replay_requires_current_design_site(string operation)
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        await GrantSpaceDesignActions(writer, "model:read", "model:edit", "model:publish",
            SpaceSourceUploadAction, "model:review-ai", "model:generate-ai");
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var space = SpaceDesignContext(connection, execution);
        await space.Database.MigrateAsync();
        var (version, floor, _) = await SeedSpaceDesignDraft(space, execution, site, storeLease: false);
        space.Attach(floor);
        floor.ConfigureBoundary("[[0,0],[100000,0],[100000,100000],[0,100000]]", SpaceCadCoordinateVersions.TargetCoordinateSystem);
        await space.SaveChangesAsync();
        space.ChangeTracker.Clear();

        // 隔离模拟站点、文件、扫描和图形输入。受理、查询、封存及权限均走实际服务。
        var files = NewUnderlayFileRoot();
        var settings = SpaceDesignSettings(writer.Tenant, site);
        settings["Space__Files__RootPath"] = files;
        settings["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = "CP6.Tests";
        settings["DOTNET_STARTUP_HOOKS"] = typeof(SpaceCadFixtureHostingStartup).Assembly.Location;
        await using var host = await AuthenticationApiProcess.Start(connection, settings);
        var actor = await Login(host, writer);
        var ai = operation is "ai" or "ai-recovery";
        var command = Guid.NewGuid().ToString("N");
        var path = $"{SpaceDesignPath}/versions/{version.Id:D}/generation-runs";
        object? body;
        var match = Convert.ToBase64String(version.RowVersion);
        if (ai)
        {
            var store = new FileSystemSpaceFileStore(new SpaceFileStorageOptions { RootPath = files });
            var mappings = new SpaceExcelMappingService(space, execution, new SystemSpaceClock());
            var profile = await mappings.GetProfileAsync(SpaceExcelMappingService.SystemStandardProfileId, 1);
            var preview = await SeedExcelCadPreviewReady(space, execution, version, floor, store, profile);
            var create = new CreateSpaceAiGenerationRunRequest(preview.CadSourceId, null, null,
                SpaceAiGenerationRunContract.RuleOnlyMode, version.ContentRevision);
            body = create;
            if (operation == "ai-recovery")
            {
                using var initial = await Send(host, actor, Guid.NewGuid().ToString("N"), create);
                Assert.True(initial.StatusCode == HttpStatusCode.Accepted, await OperationsFailure(initial));
                var original = await space.GenerationRuns.SingleAsync();
                original.MarkFailed("SIMULATED", "模拟专业输入失败，按旧 Run 恢复。");
                await space.SaveChangesAsync();
                body = create with { BasedOnRunId = original.Id, ExpectedBasedOnRunRowVersion = Convert.ToBase64String(original.RowVersion) };
                space.ChangeTracker.Clear();
            }
        }
        else
        {
            var input = await PrepareSourceProcessingInput(host, actor, space, writer.User, version.Id, floor.LogicalId, operation);
            (path, body, command) = (input.Path, input.Body, input.Key!);
        }

        using var first = await Send(host, actor, command, body);
        Assert.True(first.StatusCode == HttpStatusCode.Accepted, await OperationsFailure(first));
        var accepted = (await first.Content.ReadFromJsonAsync<JsonObject>())!;
        var readPath = (ai ? accepted["links"]!["self"]
            : accepted[operation == "excel" ? "previewUrl" : "parseStatusUrl"])!.GetValue<string>();
        await Freezer(writer).FreezeAsync(await ReadyInput(writer, space, site, version.Id));
        Assert.Empty(await space.EditLeases.AsNoTracking().ToArrayAsync());
        var before = await Snapshot();
        using var read = await host.Send(OperationsRequest(actor, HttpMethod.Get, readPath));
        Assert.True(read.StatusCode == HttpStatusCode.OK, await OperationsFailure(read));
        using var replay = await Send(host, actor, command, body);
        Assert.True(replay.StatusCode == HttpStatusCode.Accepted, await OperationsFailure(replay));
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotent-Replay")));
        accepted["idempotentReplay"] = true;
        Assert.True(JsonNode.DeepEquals(accepted, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        using var fresh = await Send(host, actor, Guid.NewGuid().ToString("N"), body);
        Assert.Equal(HttpStatusCode.Conflict, fresh.StatusCode);
        Assert.Contains("SOURCE_VERSION_FROZEN", await fresh.Content.ReadAsStringAsync());
        var changed = body switch
        {
            StartSpaceExcelPreflightRequest excel => excel with { MappingProfileVersion = 2 },
            StartSpaceCadParseRequest cad => cad with { PreparationId = Guid.NewGuid() },
            CreateSpaceAiGenerationRunRequest run => run with { ExpectedContentRevision = run.ExpectedContentRevision + 1 },
            _ => (object?)null
        };
        if (changed is not null)
        {
            using var conflict = await Send(host, actor, command, changed);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Contains(SpaceErrorCodes.IdempotencyConflict, await conflict.Content.ReadAsStringAsync());
        }

        settings["Space__Compatibility__Sites__0__Mode"] = "Legacy";
        settings["Space__Compatibility__Sites__0__CutoverState"] = "LegacyOpen";
        await using var legacy = await AuthenticationApiProcess.Start(connection, settings);
        var sameUser = await Login(legacy, writer);
        using var denied = await legacy.Send(OperationsRequest(sameUser, HttpMethod.Get, readPath));
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        var reason = (await denied.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(SpaceErrorCodes.DesignApiDisabled, reason["code"]!.GetValue<string>());
        using var hit = await Send(legacy, sameUser, command, body);
        Assert.Equal(denied.StatusCode, hit.StatusCode);
        var problem = (await hit.Content.ReadFromJsonAsync<JsonObject>())!;
        foreach (var field in new[] { "code", "title", "status", "detail", "recovery" })
            Assert.True(JsonNode.DeepEquals(reason[field], problem[field]), field);
        using var miss = await Send(legacy, sameUser, Guid.NewGuid().ToString("N"), body);
        Assert.Equal(hit.StatusCode, miss.StatusCode);
        Assert.Equal(await hit.Content.ReadAsByteArrayAsync(), await miss.Content.ReadAsByteArrayAsync());
        if (changed is not null)
        {
            using var hidden = await Send(legacy, sameUser, command, changed);
            Assert.Equal(hit.StatusCode, hidden.StatusCode);
            Assert.Equal(await hit.Content.ReadAsByteArrayAsync(), await hidden.Content.ReadAsByteArrayAsync());
        }
        Assert.Equal(before, await Snapshot());

        async Task<HttpResponseMessage> Send(AuthenticationApiProcess api, Dictionary<string, string> user, string id, object? input)
        {
            using var request = OperationsRequest(user, HttpMethod.Post, path, input);
            request.Headers.Add("Idempotency-Key", id);
            if (ai) request.Headers.Add("If-Match", $"\"{match}\"");
            // 固定同一路径的诊断字段，逐字节比较命中、未命中和异体的拒绝正文。
            request.Headers.Add("traceparent", "00-1234567890abcdef1234567890abcdef-1234567890abcdef-01");
            request.Headers.Add("X-Correlation-ID", version.Id.ToString("D"));
            return await api.Send(request);
        }

        async Task<string> Snapshot() => JsonSerializer.Serialize(new
        {
            Sources = await SourceProcessingWriteSet(space, files),
            Runs = await space.GenerationRuns.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()
        });
    }
}
