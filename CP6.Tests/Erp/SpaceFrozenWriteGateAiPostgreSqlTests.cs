using System.Net;
using System.Net.Http.Json;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceFrozen_reviewed_ai_apply_replays_queue_but_rejects_commit_and_retry()
    {
        await using var h = await Seed();
        var (site, _, _, _) = await SourceOriginal(h);
        await GrantSpaceDesignActions(h, "model:read", "model:publish", "model:edit", "model:review-ai", "model:generate-ai");
        var connection = h.Db.Database.GetConnectionString()!;
        var execution = new SpaceDesignExecution(h.Tenant, h.User);
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (version, floor, _) = await SeedSpaceDesignDraft(db, execution, site);
        db.Attach(floor);
        floor.ConfigureBoundary("""{"schemaVersion":1,"kind":"polygon","points":[[0,0],[10000,0],[10000,8000],[0,8000]]}""", "RH_Z_UP_MM");
        // 模拟已审阅的专业输入。使用实际作业表，生成作业安排在本测试窗口外，不调用外部服务。
        var source = SpaceModelSource.CreateInlineSource(h.Tenant, version.Id, SpaceSourceType.Editor,
            "SIMULATED/normalized-features", SpaceDesignSampleHash);
        var build = SpaceJob.CreateQueued(h.Tenant, SpaceJobType.BuildScene, SpaceJobSubjectType.ModelVersion,
            version.Id, new string('b', 64), SpaceDesignSampleHash, 50, 3, h.User, DateTime.UtcNow.AddHours(1), Guid.NewGuid());
        var run = SpaceGenerationRun.Create(new SpaceGenerationRunDefinition(h.Tenant, site, version.Id,
            source.Id, SpaceDesignSampleHash, version.ContentRevision, new string('c', 64), new string('d', 64),
            null, Guid.NewGuid(), Guid.NewGuid(), "rules-1", SpaceAiPolicySnapshot.StructuredFeatures,
            Guid.NewGuid(), "1.0", build.Id, floor.LogicalId));
        run.BeginPreparing();
        run.BeginInferring();
        run.RecordProviderResult("SIMULATED", "warehouse-v1", "1.0");
        run.BeginValidating();
        run.MarkAwaitingReview();
        run.MarkReviewCompleted(DateTime.UtcNow);
        const string geometry = """{"kind":"Polygon","points":[{"x":1000,"y":1000,"z":0},{"x":4000,"y":1000,"z":0},{"x":4000,"y":3000,"z":0},{"x":1000,"y":3000,"z":0}]}""";
        const string attributes = """{"name":"模拟存储区","zoneCode":"AI-ZONE-1","zonePurpose":"Storage"}""";
        var proposal = SpaceGenerationProposal.Create(new SpaceGenerationProposalDefinition(h.Tenant, run.Id,
            version.Id, version.ContentRevision, SpaceDesignSampleHash, "zone-ai-1", "Zone", geometry, attributes,
            "{}", "[]", "[]", "{}", 0.97m, SpaceConfidenceBand.High, false));
        proposal.Accept();
        var snapshot = $$$"""{"proposalType":"Zone","geometry":{{{geometry}}},"attributes":{{{attributes}}},"relations":{}}""";
        var decision = SpaceProposalDecision.Create(h.Tenant, run.Id, proposal.Id, SpaceProposalDecisionType.Accept,
            snapshot, snapshot, null, "REVIEWED", "模拟已核对输入", Guid.NewGuid());
        db.AddRange(source, build, run, proposal, decision);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var signals = NewUnderlayFileRoot();
        Directory.CreateDirectory(signals);
        var settings = SpaceDesignSettings(h.Tenant, site);
        settings["Space__Files__RootPath"] = Path.Combine(signals, "files");
        settings["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = "CP6.Tests";
        settings["DOTNET_STARTUP_HOOKS"] = typeof(SpaceSourceMetadataWorkerFixture).Assembly.Location;
        settings[SpaceSourceMetadataWorkerFixture.RootVariable] = signals;
        settings[SpaceSourceMetadataWorkerFixture.PhaseVariable] = SpaceGenerationApplyJobSteps.CommitDraft;
        await using var host = await AuthenticationApiProcess.Start(connection, settings);
        var actor = await Login(host, h);
        var path = $"{SpaceDesignPath}/generation-runs/{run.Id:D}";
        using var read = await host.Send(OperationsRequest(actor, HttpMethod.Get, path + "/review"));
        Assert.True(read.IsSuccessStatusCode, await OperationsFailure(read));
        var review = (await read.Content.ReadFromJsonAsync<SpaceAiGenerationReviewDto>())!;
        var body = new CreateSpaceAiAtomicApplyRequest(review.BaseContentRevision, review.RunRowVersion, review.ReviewEtag);
        var key = Guid.NewGuid().ToString("N");
        Task<HttpResponseMessage> Send(string route, object requestBody, string operation)
        {
            var request = OperationsRequest(actor, HttpMethod.Post, path + route, requestBody);
            request.Headers.Add("Idempotency-Key", operation);
            return host.Send(request);
        }
        using var accepted = await Send("/apply", body, key);
        Assert.True(accepted.StatusCode == HttpStatusCode.Accepted, await OperationsFailure(accepted));
        var processing = RunSourceMetadataWorker(signals, 1);
        try
        {
            await SpaceArtifactWorkerFixture.ReadAsync<Guid>(signals, 1, "at-step");
            var input = await ReadyInput(h, db, site, version.Id);
            await Freezer(h).FreezeAsync(input);
        }
        finally
        {
            SpaceArtifactWorkerFixture.Write(signals, 1, "release", true);
        }
        var result = await processing;
        Assert.Null(result.Error);
        var job = await db.Jobs.AsNoTracking().SingleAsync(x => x.JobType == SpaceJobType.ApplyGeneration);
        Assert.Equal(1, result.Processed);
        Assert.Equal(SpaceJobStatus.Failed, job.Status);
        var finalRun = await db.GenerationRuns.AsNoTracking().SingleAsync(x => x.Id == run.Id);
        Assert.Equal(SpaceGenerationRunStatus.Applying, finalRun.Status);
        Assert.Equal("NotCommitted", SpaceAiRunRecoveryClassifier.Classify(finalRun, job, false).ApplyCommitState);
        Assert.Equal("SOURCE_VERSION_FROZEN", job.LastErrorCode);
        Assert.Empty(await db.ElementCommandBatches.AsNoTracking().ToArrayAsync());
        Assert.Empty(await db.ZoneRevisions.AsNoTracking().ToArrayAsync());
        Assert.Equal(version.ContentRevision, (await db.Versions.AsNoTracking().SingleAsync(x => x.Id == version.Id)).ContentRevision);
        using var replay = await Send("/apply", body, key);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.True((await replay.Content.ReadFromJsonAsync<SpaceAiAtomicApplyAcceptedDto>())!.IdempotentReplay);
        using var blocked = await Send("/apply", body, Guid.NewGuid().ToString("N"));
        Assert.Contains("SOURCE_VERSION_FROZEN", await blocked.Content.ReadAsStringAsync());
        using var retry = await Send("/retry", new SpaceAiRunActionRequest(review.RunRowVersion), Guid.NewGuid().ToString("N"));
        Assert.Contains("SOURCE_VERSION_FROZEN", await retry.Content.ReadAsStringAsync());
        Assert.Equal(1, await db.Jobs.CountAsync(x => x.JobType == SpaceJobType.ApplyGeneration));
    }
}
