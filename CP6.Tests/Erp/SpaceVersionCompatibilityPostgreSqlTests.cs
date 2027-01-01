using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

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

    private static string CompatibilityPath(Guid id) =>
        $"{SpaceDesignPath}/versions/{id.ToString("D").ToUpperInvariant()}/compatibility";

    [CurrentPermissionPostgresFact]
    public async Task Compatibility_CurrentAndFrozen_separates_binding_slot_and_current_without_writes()
    {
        await using var h = await Seed();
        var (site, _, _, _) = await SourceOriginal(h);
        await GrantSpaceDesignActions(h, "model:read", "model:edit", "model:publish");
        var execution = new SpaceDesignExecution(h.Tenant, h.User);
        var connection = h.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (source, _, _) = await SeedSpaceDesignDraft(db, execution, site, storeLease: false);
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);

        async Task<JsonElement> Read(Guid id)
        {
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Get, CompatibilityPath(id)));
            Assert.True(response.StatusCode == HttpStatusCode.OK, await OperationsFailure(response));
            Assert.True(response.Headers.CacheControl?.NoStore);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(id, body.GetProperty("versionId").GetGuid());
            Assert.Equal(site, body.GetProperty("siteId").GetGuid());
            Assert.Equal(source.ModelId, body.GetProperty("modelId").GetGuid());
            Assert.False(body.TryGetProperty("wmsApplied", out _));
            Assert.False(body.TryGetProperty("runtimeReady", out _));
            return body;
        }

        async Task<string> Snapshot() => JsonSerializer.Serialize(new
        {
            Design = await SpaceVersionWriteSet(db),
            Plans = await db.PublishPlans.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
            Attempts = await db.PublishAttempts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
            Adoption = await db.WmsAdoptions.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
            Gates = await db.Database.SqlQuery<string>($"""
                SELECT row_to_json(h)::text AS "Value" FROM cp6_space_gate_v1.heads h
                WHERE tenant_id={h.Tenant} ORDER BY version_id
                """).ToArrayAsync(),
            Bindings = await db.Database.SqlQuery<string>($"""
                SELECT row_to_json(b)::text AS "Value" FROM cp6_space_gate_v1.bindings b
                WHERE tenant_id={h.Tenant} ORDER BY version_id
                """).ToArrayAsync()
        });

        var before = await Snapshot();
        var draft = await Read(source.Id);
        Assert.Equal("PublishedVersion", draft.GetProperty("creationSource").GetString());
        Assert.Equal("EDITABLE", draft.GetProperty("compatibilityCode").GetString());
        Assert.Equal("Unfrozen", draft.GetProperty("freezeState").GetString());
        Assert.Equal(before, await Snapshot());
        var input = await ReadyInput(h, db, site, source.Id);
        var binding = await Freezer(h).FreezeAsync(input);
        var request = OperationsRequest(actor, HttpMethod.Post, $"{SpaceDesignPath}/sites/{site:D}/versions",
            new CreateSpaceVersionRequest("独立空白稿", null, "Blank"));
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        using var created = await host.Send(request);
        Assert.True(created.StatusCode == HttpStatusCode.Accepted, await OperationsFailure(created));
        var active = (await created.Content.ReadFromJsonAsync<CreateSpaceVersionResponse>())!.Id;
        var current = source.BasedOnVersionId!.Value;
        before = await Snapshot();
        var frozen = await Read(source.Id);
        Assert.Equal("Ready", frozen.GetProperty("status").GetString());
        Assert.Equal("Frozen", frozen.GetProperty("freezeState").GetString());
        Assert.Equal(binding.BindingId, frozen.GetProperty("frozenBindingId").GetGuid());
        Assert.Equal(input.ContentRevision, frozen.GetProperty("contentRevision").GetInt64());
        Assert.Equal("SOURCE_VERSION_FROZEN", frozen.GetProperty("compatibilityCode").GetString());
        var published = await Read(current);
        Assert.Equal("Published", published.GetProperty("status").GetString());
        Assert.Equal("VERSION_NOT_EDITABLE", published.GetProperty("compatibilityCode").GetString());
        var blank = await Read(active);
        Assert.Equal("Blank", blank.GetProperty("creationSource").GetString());
        Assert.Equal("EDITABLE", blank.GetProperty("compatibilityCode").GetString());
        foreach (var view in new[] { frozen, published, blank })
        {
            Assert.Equal(active, view.GetProperty("activeDraftVersionId").GetGuid());
            Assert.Equal(current, view.GetProperty("currentPublishedVersionId").GetGuid());
        }
        Assert.Equal(before, await Snapshot());
    }

    [CurrentPermissionPostgresFact]
    public async Task Compatibility_Disclosure_hides_absent_foreign_unconfigured_and_revoked_versions_identically()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        await using var other = await SeedForDatabase(database);
        var menu = await GrantSpaceDesignActions(h, "model:read");
        await GrantSpaceDesignActions(other, "model:read");
        var site = Guid.NewGuid();
        var execution = new SpaceDesignExecution(h.Tenant, h.User);
        var connection = h.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (draft, _, _) = await SeedSpaceDesignDraft(db, execution, site, storeLease: false);
        var (_, outside) = await SeedSpaceDesignPublished(db, execution, Guid.NewGuid());
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);
        var outsider = await Login(host, other);
        async Task<byte[]> Hidden(Guid id, Dictionary<string, string>? user = null)
        {
            using var response = await host.Send(OperationsRequest(user ?? actor, HttpMethod.Get, CompatibilityPath(id)));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        async Task Visible()
        {
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Get, CompatibilityPath(draft.Id)));
            Assert.True(response.StatusCode == HttpStatusCode.OK, await OperationsFailure(response));
        }

        await Visible();
        var absent = await Hidden(Guid.NewGuid());
        Assert.NotEmpty(absent);
        Assert.Equal(absent, await Hidden(Guid.Empty));
        Assert.Equal(absent, await Hidden(outside.Id));
        Assert.Equal(absent, await Hidden(draft.Id, outsider));
        Assert.Equal(absent, await Hidden(Guid.NewGuid(), outsider));
        var dbMenu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuId == menu);
        dbMenu.Enable = false;
        await h.Db.SaveChangesAsync();
        Assert.Equal(absent, await Hidden(draft.Id));
        dbMenu.Enable = true;
        await h.Db.SaveChangesAsync();
        await Visible();
        var grant = await h.Db.Sys_RoleActions.SingleAsync(x =>
            x.MenuId == menu && x.ActionCode == "model:read" && x.RoleId == 72);
        h.Db.Sys_RoleActions.Remove(grant);
        await h.Db.SaveChangesAsync();
        Assert.Equal(absent, await Hidden(draft.Id));
        Assert.Equal(absent, await Hidden(Guid.NewGuid()));
        h.Db.Sys_RoleActions.Add(grant);
        await h.Db.SaveChangesAsync();
        await Visible();
        // 夹具默认经主角色授权，换为无设计权主角色，再单独验证附加组授予与撤组。
        h.Db.Sys_Roles.Add(new() { RoleId = 73, RoleName = "无设计读权" });
        await h.Db.SaveChangesAsync();
        await h.Db.Sys_Users.Where(x => x.Id == h.User).ExecuteUpdateAsync(s => s.SetProperty(x => x.RoleId, 73));
        h.Db.Sys_UserRoles.Add(new() { UserId = h.User, RoleId = 72 });
        await h.Db.SaveChangesAsync();
        await Visible();
        var membership = await h.Db.Sys_UserRoles.SingleAsync(x => x.UserId == h.User && x.RoleId == 72);
        h.Db.Sys_UserRoles.Remove(membership);
        await h.Db.SaveChangesAsync();
        Assert.Equal(absent, await Hidden(draft.Id));
        Assert.Equal(absent, await Hidden(Guid.NewGuid()));
    }

    [CurrentPermissionPostgresFact]
    public async Task Compatibility_CommitBoundary_excludes_own_savepoint_and_other_uncommitted_binding()
    {
        await using var h = await Seed();
        var (site, _, _, _) = await SourceOriginal(h);
        await GrantSpaceDesignActions(h, "model:read", "model:edit", "model:publish");
        var execution = new SpaceDesignExecution(h.Tenant, h.User);
        var connection = h.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (draft, _, _) = await SeedSpaceDesignDraft(db, execution, site, storeLease: false);
        var input = await ReadyInput(h, db, site, draft.Id);
        var ready = await db.Versions.AsNoTracking().SingleAsync(x => x.Id == draft.Id);
        var freezer = Freezer(h);
        // 只探测产品读取绑定的同一条查询，不为内部探针开放绕过 HTTP 授权的服务入口。
        var method = typeof(SpaceDesignV1Service).GetMethod("ReadCompatibilityGateAsync",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        Task<(string State, Guid? Binding)> Gate(SpaceContext context, Guid targetSite) =>
            (Task<(string, Guid?)>)method.Invoke(null, [context, ready, targetSite, CancellationToken.None])!;

        var owner = LocationDraftAuthority(h);
        var rolledBack = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            owner.ExecuteAsync<SpaceFrozenBindingV1>(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await using var same = SpaceDesignContext(connection, execution);
                same.Database.SetDbConnection(h.Db.Database.GetDbConnection(), contextOwnsConnection: false);
                await same.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
                await tx.CreateSavepointAsync("before_freeze", ct);
                await freezer.FreezeOwnedAsync(access, input, ct);
                Assert.Equal(("Unknown", (Guid?)null), await Gate(same, site));
                Assert.Equal(("Unfrozen", (Guid?)null), await Gate(db, site));
                await tx.RollbackToSavepointAsync("before_freeze", ct);
                Assert.Equal(("Unfrozen", (Guid?)null), await Gate(same, site));
                throw new InvalidOperationException("模拟外层回滚");
            }));
        Assert.Equal("模拟外层回滚", rolledBack.Message);
        Assert.Equal(("Unfrozen", (Guid?)null), await Gate(db, site));
        var committed = await freezer.FreezeAsync(input);
        Assert.Equal(("Frozen", (Guid?)committed.BindingId), await Gate(db, site));
        Assert.Equal(("Conflict", (Guid?)null), await Gate(db, Guid.NewGuid()));
        // 更改传入的内存快照，不改库中版本或绑定。相同标识和修订下的错内容也不能认作已冻结。
        ready.BeginValidation();
        ready.MarkReady(new string('c', 64), "模拟另一内容", SpaceDesignSampleHash);
        Assert.Equal(("Conflict", (Guid?)null), await Gate(db, site));
        var missing = SpaceModelVersion.CreateDraft(h.Tenant, draft.ModelId, 3, "尚未持久化的版本");
        var absent = (Task<(string, Guid?)>)method.Invoke(null, [db, missing, site, CancellationToken.None])!;
        Assert.Equal(("Unknown", (Guid?)null), await absent);
    }

    [CurrentPermissionPostgresFact]
    public async Task Compatibility_ZeroSites_hides_same_tenant_version_and_does_not_grant_a_lease()
    {
        await using var h = await Seed();
        await GrantSpaceDesignActions(h, "model:read");
        var site = Guid.NewGuid();
        var execution = new SpaceDesignExecution(h.Tenant, h.User);
        var connection = h.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (draft, _, _) = await SeedSpaceDesignDraft(db, execution, site, storeLease: false);
        var before = await SpaceVersionWriteSet(db);
        var path = CompatibilityPath(draft.Id);
        await using (var configured = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site)))
        {
            var actor = await Login(configured, h);
            using var allowed = await configured.Send(OperationsRequest(actor, HttpMethod.Get, path));
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            var view = await allowed.Content.ReadFromJsonAsync<SpaceVersionCompatibilityDto>();
            Assert.Equal(draft.Id, view!.VersionId);
            Assert.Equal(site, view.SiteId);
        }

        // 同一租户、用户、站点和版本，只改变宿主的模拟站点配置。本租户没有任何已核实站点。
        await using var empty = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(Guid.NewGuid(), site));
        var reader = await Login(empty, h);
        using var denied = await empty.Send(OperationsRequest(reader, HttpMethod.Get, path));
        using var absent = await empty.Send(OperationsRequest(reader, HttpMethod.Get, CompatibilityPath(Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.Equal(absent.StatusCode, denied.StatusCode);
        Assert.True(denied.Headers.CacheControl?.NoStore);
        Assert.True(absent.Headers.CacheControl?.NoStore);
        Assert.Equal(await absent.Content.ReadAsByteArrayAsync(), await denied.Content.ReadAsByteArrayAsync());
        Assert.Equal(new SpaceVersionCompatibilityHidden(404, "RESOURCE_NOT_FOUND"),
            await denied.Content.ReadFromJsonAsync<SpaceVersionCompatibilityHidden>());
        Assert.Equal(before, await SpaceVersionWriteSet(db));
    }
}
