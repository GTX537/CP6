using System.Net;
using System.Net.Http.Json;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Compatibility_LegacyCreate_requires_current_published_and_replays_only_the_original_reservation()
    {
        await using var h = await Seed();
        var (site, _, _, _) = await SourceOriginal(h);
        await GrantSpaceDesignActions(h, "model:read", "model:edit", "model:publish");
        var execution = new SpaceDesignExecution(h.Tenant, h.User);
        var connection = h.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (model, published) = await SeedSpaceDesignPublished(db, execution, site);
        var (_, otherPublished) = await SeedSpaceDesignPublished(db, execution, Guid.NewGuid());
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);

        Task<HttpResponseMessage> Create(CreateSpaceVersionRequest body, string? operation = null)
        {
            var path = $"{SpaceDesignPath}/sites/{site.ToString("D").ToUpperInvariant()}/versions";
            var request = OperationsRequest(actor, HttpMethod.Post, path, body);
            request.Headers.Add("Idempotency-Key", operation ?? Guid.NewGuid().ToString("N"));
            return host.Send(request);
        }

        // 走正常创建和封存服务，使同一模型同时有旧发布版及已释放活动槽的冻结 Ready 版。
        using var blank = await Create(new("待封存草稿", null, "Blank"));
        Assert.True(blank.StatusCode == HttpStatusCode.Accepted, await OperationsFailure(blank));
        var readyId = (await blank.Content.ReadFromJsonAsync<CreateSpaceVersionResponse>())!.Id;
        var freeze = await ReadyInput(h, db, site, readyId);
        var binding = await Freezer(h).FreezeAsync(freeze);
        Assert.Equal(readyId, binding.VersionId);
        var ready = await db.Versions.AsNoTracking().SingleAsync(x => x.Id == readyId);
        Assert.Equal(SpaceVersionStatus.Ready, ready.Status);
        var empty = await db.Models.AsNoTracking().SingleAsync(x => x.Id == model.Id);
        Assert.Null(empty.ActiveDraftVersionId);
        Assert.Equal(published.Id, empty.CurrentPublishedVersionId);

        var before = await SpaceVersionWriteSet(db);
        foreach (var id in new[] { readyId, otherPublished.Id, Guid.NewGuid() })
        {
            using var wrong = await Create(new("错误来源", id, "PublishedVersion"));
            Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        }
        foreach (var mode in new[] { "FrozenSourceVersion", "SourceStopSuccessor", "Unknown" })
        {
            using var wrong = await Create(new("不支持的创建方式", null, mode));
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
            Assert.Contains(SpaceErrorCodes.RequestInvalid, await wrong.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, await SpaceVersionWriteSet(db));

        var command = new CreateSpaceVersionRequest("从当前发布版创建", published.Id, "PublishedVersion");
        var original = Guid.NewGuid().ToString("N");
        using var first = await Create(command, original);
        Assert.True(first.StatusCode == HttpStatusCode.Accepted, await OperationsFailure(first));
        var reserved = (await first.Content.ReadFromJsonAsync<CreateSpaceVersionResponse>())!;
        Assert.False(reserved.IdempotentReplay);
        var draft = await db.Versions.AsNoTracking().SingleAsync(x => x.Id == reserved.Id);
        Assert.Equal(SpaceVersionCreationSource.PublishedVersion, draft.CreationSource);
        Assert.Equal(published.Id, draft.BasedOnVersionId);
        Assert.Equal(SpaceVersionStatus.Initializing, draft.Status);
        var occupied = await db.Models.AsNoTracking().SingleAsync(x => x.Id == model.Id);
        Assert.Equal(draft.Id, occupied.ActiveDraftVersionId);
        Assert.Equal(published.Id, occupied.CurrentPublishedVersionId);
        var after = await SpaceVersionWriteSet(db);
        using var replay = await Create(command, original);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(reserved with { IdempotentReplay = true },
            await replay.Content.ReadFromJsonAsync<CreateSpaceVersionResponse>());
        using var another = await Create(command);
        Assert.Equal(HttpStatusCode.Conflict, another.StatusCode);
        Assert.Equal(after, await SpaceVersionWriteSet(db));
        Assert.Equal(binding, await Freezer(h).FreezeAsync(freeze));
    }
}
