using CP6.Core.Services.Erp;
using CP6.Space.Application;
using CP6.Space.Domain;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpaceFrozen_queued_apply_rechecks_frozen_or_revoked_at_the_worker(bool revoke)
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        var menu = await GrantSpaceDesignActions(writer, "model:edit", "model:read", "model:publish");
        var connection = writer.Db.Database.GetConnectionString()!;
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        var root = NewUnderlayFileRoot();
        var files = Path.Combine(root, "files");
        var signals = Path.Combine(root, "signals");
        Directory.CreateDirectory(signals);
        await using var space = SpaceDesignContext(connection, execution);
        await space.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(space, execution, site);
        var settings = SpaceDesignSettings(writer.Tenant, site);
        // 模拟已具备导入资格，只在作业排队后冻结版本或撤销编辑权。
        settings[ImportFixtureStartup.Flag] = "1";
        settings["Space__Files__RootPath"] = files;
        settings["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = "CP6.Tests";
        settings["DOTNET_STARTUP_HOOKS"] = typeof(SpaceSourceMetadataWorkerFixture).Assembly.Location;
        settings[SpaceSourceMetadataWorkerFixture.RootVariable] = signals;
        settings[SpaceSourceMetadataWorkerFixture.PhaseVariable] = SpaceExcelCadApplyJobProcessor.ApplyConfirmedArtifact;
        await using var host = await AuthenticationApiProcess.Start(connection, settings);
        var actor = await Login(host, writer);
        var fixture = await PrepareExcelCadWorkerApply(host, actor, space, execution, version, floor, lease, files, signals);
        var before = await ReadExcelCadApplySnapshot(space, files, fixture);
        var atCommit = before;
        Assert.Equal(SpaceJobStatus.Queued, before.Job.Status);
        var running = RunSourceMetadataWorker(signals, 2);
        var attempt = await SpaceArtifactWorkerFixture.ReadAsync<Guid>(signals, 1, "at-step");
        try
        {
            if (revoke)
            {
                Assert.Equal(1, await writer.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM public."Sys_RoleAction" WHERE "TenantId"={writer.Tenant} AND "RoleId"=72
                      AND "MenuId"={menu} AND "ActionCode"='model:edit'
                    """));
            }
            else
            {
                var input = await ReadyInput(writer, space, site, version.Id);
                var result = await Freezer(writer).FreezeAsync(input);
                Assert.Equal(version.Id, result.VersionId);
                atCommit = await ReadExcelCadApplySnapshot(space, files, fixture);
                Assert.Equal(SpaceVersionStatus.Ready, atCommit.Version.Status);
            }
        }
        finally
        {
            SpaceArtifactWorkerFixture.Write(signals, 1, "release", true);
        }
        var work = await running;
        Assert.Null(work.Error);
        Assert.Equal(1, work.Processed);
        var after = await ReadExcelCadApplySnapshot(space, files, fixture);
        Assert.Equal(attempt, Assert.Single(after.Attempts).Id);
        Assert.Equal(revoke ? "SPACE_DESIGN_ACCESS_REVOKED" : "SOURCE_VERSION_FROZEN", after.Job.LastErrorCode);
        Assert.Equal(before.Source.State, after.Source.State);
        Assert.Equal(before.Version.ContentRevision, after.Version.ContentRevision);
        Assert.Equal(revoke ? SpaceVersionStatus.Draft : SpaceVersionStatus.Ready, after.Version.Status);
        AssertNoExcelCadApplyEffect(atCommit, after);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceFrozen_unknown_attempt_survives_reclaim_and_blocks_freeze()
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        await GrantSpaceDesignActions(writer, "model:edit", "model:read", "model:publish");
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        await using var space = SpaceDesignContext(writer.Db.Database.GetConnectionString()!, execution);
        await space.Database.MigrateAsync();
        var (draft, _, _) = await SeedSpaceDesignDraft(space, execution, site);
        var now = DateTime.UtcNow;
        var source = SpaceModelSource.CreateInlineSource(writer.Tenant, draft.Id, SpaceSourceType.Editor,
            "SIMULATED/unknown-source", SpaceDesignSampleHash);
        space.Sources.Add(source);
        await space.SaveChangesAsync();
        var job = SpaceJob.CreateQueued(writer.Tenant, SpaceJobType.Import, SpaceJobSubjectType.ModelSource,
            source.Id, SpaceDesignSampleHash, SpaceDesignSampleHash, 1, 3, writer.User, now, Guid.NewGuid());
        space.Jobs.Add(job);
        await space.SaveChangesAsync();
        var first = job.Claim("worker-A", "1", now, TimeSpan.FromMinutes(1));
        space.JobAttempts.Add(first);
        await space.SaveChangesAsync();
        first.Fail(SpaceJobFailureKind.Transient, "SPACE_ARTIFACT_COMMIT_UNKNOWN", "回包丢失", now);
        job.Fail(first.Id, first.WorkerId, SpaceJobFailureKind.Transient, "SPACE_ARTIFACT_COMMIT_UNKNOWN",
            "回包丢失", new(SpaceJobStatus.Queued, now), now);
        await space.SaveChangesAsync();
        var input = await ReadyInput(writer, space, site, draft.Id);
        var pending = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freezer(writer).FreezeAsync(input));
        Assert.Equal("CONTENT_MUTATION_UNRESOLVED", pending.Message);
        var current = await space.Jobs.SingleAsync(x => x.Id == job.Id);
        var second = current.Claim("worker-B", "1", now.AddSeconds(1), TimeSpan.FromMinutes(1));
        space.JobAttempts.Add(second);
        await space.SaveChangesAsync();
        Assert.NotEqual(first.Id, current.ActiveAttemptId);
        Assert.True(current.LeaseRevision > job.LeaseRevision);
        var retry = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freezer(writer).FreezeAsync(input));
        Assert.Equal("CONTENT_MUTATION_UNRESOLVED", retry.Message);
        Assert.Equal("SPACE_ARTIFACT_COMMIT_UNKNOWN", (await space.Jobs.AsNoTracking().SingleAsync()).LastErrorCode);
        Assert.Equal(draft.Id, (await space.Models.AsNoTracking().SingleAsync()).ActiveDraftVersionId);
    }
}
