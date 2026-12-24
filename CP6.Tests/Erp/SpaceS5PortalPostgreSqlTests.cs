using System.Data.Common;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Space;
using CP6.WebApi.Middleware;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const SpaceResourceType SceneType = SpaceResourceType.PublishedScene;
    private const SpaceAccessAction ReadPortal = SpaceAccessAction.Read;
    private sealed record ExternalActor(Guid TenantId, Guid ActorId, Guid? OrganizationContextId) : ISpaceExecutionContext
    {
        public bool IsExternal => true;
    }

    private sealed record PortalFixture(Harness Main, SpaceContext Space, Guid Site, Guid Version, Guid Org,
        Guid Policy, Guid Grant, SpaceS5AuthorizationBindingService Bindings, SpaceExternalPortalController Controller,
        SimulatedScene Scene, ServiceProvider Services, OperationsHttp Http) : IAsyncDisposable
    {
        public Task<SpaceS5Read> Capture(SpaceResourceType type = SceneType, SpaceAccessAction action = ReadPortal) =>
            Bindings.CaptureAsync(Site, type, action);
        public Task<SpaceS5Read> Check(Guid id) => Bindings.RecheckAsync(id, Site, SceneType, ReadPortal);
        public async Task<string> Original(Guid id) => await Space.Database.SqlQuery<string>($"""
            SELECT original AS "Value" FROM cp6_space_s5_v1.bindings WHERE tenant_id={Main.Tenant} AND binding_id={id}
            """).SingleAsync();
        public async Task<(int Status, byte[] Body)> Get(Guid site)
        {
            var context = new DefaultHttpContext { User = Main.Http.User };
            context.Request.Method = "GET";
            context.Request.Path = $"/api/space/portal/v1/sites/{site:D}/published-scene";
            context.Response.Headers["X-Trace-ID"] = "simulated-trace";
            context.Response.Headers["X-Correlation-ID"] = "simulated-request";
            using var body = new MemoryStream();
            context.Response.Body = body;
            Http.HttpContext = context;
            var errors = new SpaceDesignProblemDetailsMiddleware(async c =>
            {
                var response = await Controller.GetPortalPublishedScene(site, c.RequestAborted);
                await c.Response.WriteAsJsonAsync(response, c.RequestAborted);
            }, NullLogger<SpaceDesignProblemDetailsMiddleware>.Instance);
            await errors.InvokeAsync(context);
            return (context.Response.StatusCode, body.ToArray());
        }

        public async ValueTask DisposeAsync()
        {
            await Services.DisposeAsync();
            await Space.DisposeAsync();
            await Main.DisposeAsync();
        }
    }

    private async Task<PortalFixture> PortalSeed(bool incomplete = false, IInterceptor? interceptor = null,
        bool includeRuntime = false)
    {
        var main = await Seed();
        await RegisterScope(main);
        var tenant = main.Tenant;
        var db = main.Db;
        var user = await db.Sys_Users.SingleAsync(u => u.Id == main.User);
        user.Password = new BCryptPasswordHasher(4).Hash(AuthenticationFixtureSessionV1.Password);
        db.Sys_Roles.Add(new() { RoleId = 73, RoleName = "模拟附加角色" });
        db.Sys_UserRoles.Add(new() { UserId = user.Id, RoleId = 73 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var jti = Guid.NewGuid().ToString("D");
        var options = Options.Create(new SecurityOptions());
        var tenantContext = new TenantContext { CurrentTenantId = tenant };
        var subject = await db.Sys_Users.AsNoTracking().SingleAsync(u => u.Id == main.User);
        await AuthenticationFixtureSessionV1.IssueAsync(db, new RefreshTokenService(db, options, tenantContext), subject, jti: jti);
        db.ChangeTracker.Clear();
        var org = SpaceExternalOrganization.Create(tenant, SpaceExternalOrganizationType.Customer, "SIM", "模拟客户");
        var actor = new ExternalActor(tenant, main.User, org.Id);
        var identity = (ClaimsIdentity)main.Http.User.Identity!;
        identity.AddClaims([
            new("subject_type", "external"), new("organization_context_id", org.Id.ToString("D").ToUpperInvariant()),
            new("jti", jti), new("cp6_auth_version", AuthSessionVersion.For(subject)),
            new("must_change_password", "false"), new("exp", DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds().ToString())
        ]);
        main.Http.Request.Method = "GET";
        var http = new OperationsHttp { HttpContext = main.Http };
        var services = new ServiceCollection().AddScoped<ITenantContext, TenantContext>()
            .AddScoped(p => server.Context(p.GetRequiredService<ITenantContext>()))
            .AddSingleton(options).AddScoped<AuthenticationPolicyServiceV1>()
            .AddSingleton(Options.Create(new ScopeAuthorizationOptionsV1 { EnvironmentId = ScopeEnvironment }))
            .AddScoped<ScopeAuthorizationFenceV1>().AddDistributedMemoryCache()
            .AddScoped<ITokenBlacklistService, CacheTokenBlacklistService>().BuildServiceProvider();
        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var resource in Enum.GetValues<SpaceResourceType>())
        {
            var fields = SpaceS5FieldMap.Definitions(resource);
            catalog.RegisterFields(SpaceS5FieldMap.Resource(resource), incomplete ? fields[1..] : fields);
        }
        catalog.Seal();
        var clock = new SystemSpaceClock();
        var database = new DatabaseOptions(DatabaseProvider.PostgreSql);
        var profile = DatabaseMigrationProfile.For(database, DatabaseContextKind.Space);
        var builder = DatabaseContextOptions.Configure(new DbContextOptionsBuilder<SpaceContext>(), database,
            db.Database.GetConnectionString()!, profile.MigrationsAssembly, profile.HistoryTable, profile.HistorySchema);
        if (interceptor != null) builder.AddInterceptors(interceptor);
        var space = new SpaceContext(builder.Options, actor, clock);
        await space.Database.MigrateAsync();
        var site = Guid.NewGuid();
        var model = SpaceModel.Create(tenant, site);
        var version = SpaceModelVersion.CreateDraft(tenant, model.Id, 1, "模拟发布版本");
        var floor = Guid.NewGuid();
        var zone = Guid.NewGuid();
        var rack = Guid.NewGuid();
        var location = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var policy = SpaceFieldPolicy.Create(tenant, "模拟可见字段", org.Type, true);
        SpaceExternalGrant Grant(Guid target, Guid? policyId, bool export) => SpaceExternalGrant.Create(
            tenant, org.Id, target, policyId, export, now.AddDays(-1), null, SpaceExternalGrantStatus.Active);
        var grant = Grant(site, policy.Id, false);
        var shared = Grant(Guid.NewGuid(), policy.Id, true);
        var noPolicy = Grant(site, null, true);
        space.AddRange(org, SpaceExternalMembership.Create(tenant, org.Id, main.User, SpaceExternalMembershipRole.Viewer,
            now.AddDays(-1), null, SpaceExternalMembershipStatus.Active, null, now), grant, shared, noPolicy, policy,
            model, version, SpaceFloorRevision.Create(tenant, version.Id, floor, site, 1, "F1", "模拟一楼", 0, 3000));
        foreach (var field in SpacePortalFieldCatalog.All)
            space.Add(SpaceFieldPolicyField.Create(tenant, policy.Id, (SpaceFieldPolicyResourceType)field.ResourceType,
                field.FieldName, field.FieldName == "floor.name" ? SpaceFieldMaskingRule.Partial : SpaceFieldMaskingRule.None));
        if (includeRuntime)
        {
            var shelf = SpaceRackRevision.Create(tenant, version.Id, rack, floor, zone, "SIM-R");
            shelf.ConfigureGeometry(0, 0, 0, 0, 1000, 1000, 2000);
            space.AddRange(SpaceZoneRevision.Create(tenant, version.Id, zone, floor, "SIM-Z", 1), shelf,
                SpaceLocationRevision.Create(tenant, version.Id, location, floor, rack, "SIM-L", 1, 1, 1, 1000, 1000, 1000));
        }
        await space.SaveChangesAsync();
        version.BeginValidation();
        version.MarkReady(SpaceDesignSampleHash, "SIMULATED/v1", SpaceDesignSampleHash);
        version.BeginPublishing();
        version.MarkPublished(main.User, now);
        model.SetPublishedVersion(version, SpaceDesignSampleHash);
        await space.SaveChangesAsync();
        space.ChangeTracker.Clear();
        var evaluator = new SpaceAccessEvaluator(space, actor, clock);
        var authority = new SpaceS5CurrentAuthority(http, services.GetRequiredService<IServiceScopeFactory>(), catalog.Capture);
        var bindings = new SpaceS5AuthorizationBindingService(space, actor, clock, evaluator, authority);
        var scene = new SimulatedScene(site, version.Id, floor, zone, rack, location);
        var portal = new SpaceExternalPortalService(space, actor, clock, evaluator, scene, scene, bindings);
        return new(main, space, site, version.Id, org.Id, policy.Id, grant.Id, bindings, new(portal), scene, services, http);
    }

    private sealed class SimulatedScene(Guid site, Guid version, Guid floor, Guid zone, Guid rack, Guid location)
        : ISpacePublishedSceneReader, ISpaceWmsRuntimeService
    {
        public Func<Task>? DuringRead { get; set; }
        public Func<SpaceDesignSceneDto, SpaceDesignSceneDto>? ProjectScene { get; set; }
        public Func<SpaceWmsRuntimeInventoryItemDto, SpaceWmsRuntimeInventoryItemDto[]>? StockRows { get; set; }
        public Func<SpaceWmsRuntimeTaskItemDto, SpaceWmsRuntimeTaskItemDto[]>? TaskRows { get; set; }
        public async Task<SpaceDesignSceneDto> GetSceneAsync(Guid versionId, Guid floorLogicalId, CancellationToken ct)
        {
            Assert.Equal(version, versionId);
            Assert.Equal(floor, floorLogicalId);
            if (DuringRead is not null) await DuringRead();
            static SpaceSceneRevisionDto Revision(Guid id) => new(Guid.NewGuid(), id, Guid.NewGuid(), "SIMULATED", "Active", "rv");
            var scene = new SpaceDesignSceneDto(1, "DesignRevision", false, version, site, "Published", 1, SpaceDesignSampleHash,
                new(Revision(floor), site, 1, "F1", "模拟一楼", 0, 3000, "[]", "LOCAL", Guid.NewGuid(),
                    Guid.NewGuid(), 1, 0, 0, 0, 8),
                [new(Revision(zone), floor, "SIM-Z", "模拟区域", 1, "[]", "#fff", "all")], [],
                [new(Revision(rack), floor, zone, null, "SIM-R", "模拟货架", "Selective", null,
                    10, 11, 12, 0, 1000, 1000, 2000)], [], [], [], []);
            return ProjectScene?.Invoke(scene) ?? scene;
        }

        private SpaceWmsRuntimeSourceDto Source(Guid requested, IReadOnlyCollection<Guid>? ids)
        {
            Assert.Equal(site, requested);
            Assert.Equal(location, Assert.Single(ids!));
            var now = DateTimeOffset.UtcNow;
            return new("Simulated", "SIMULATED/v1", "SIM-WMS", now, now, 0, 0, true, true);
        }

        public Task<SpaceWmsRuntimeInventoryResponse> QueryInventoryAsync(Guid requested,
            IReadOnlyCollection<Guid>? ids, CancellationToken ct)
        {
            var row = new SpaceWmsRuntimeInventoryItemDto(location, location, "SIM-L", "SIM-L", true,
                floor, "F1", "模拟一楼", 1, 8, 2, "SIM-M", null, null, "SIM-B");
            return Task.FromResult(new SpaceWmsRuntimeInventoryResponse(
                site, version, "SIM", Source(requested, ids), StockRows?.Invoke(row) ?? [row]));
        }

        public Task<SpaceWmsRuntimeTaskResponse> QueryTasksAsync(Guid requested,
            IReadOnlyCollection<Guid>? ids, CancellationToken ct)
        {
            var row = new SpaceWmsRuntimeTaskItemDto("SIM-T", "Pick", "Released", 1, location, location,
                "SIM-L", "SIM-L", true, floor, "F1", "模拟一楼", 1, zone, "SIM-Z", rack, "SIM-R", 10, 11, 12, 1, "SIM-M");
            return Task.FromResult(new SpaceWmsRuntimeTaskResponse(
                site, version, "SIM", Source(requested, ids), TaskRows?.Invoke(row) ?? [row]));
        }

        public Task<SpaceWmsRuntimeInventoryLocateResponse> LocateInventoryAsync(Guid requested,
            SpaceWmsInventoryLocateCriteria criteria, CancellationToken ct) => throw new NotSupportedException();
        public Task<SpaceWmsRuntimeTaskPathResponse> GetTaskPathAsync(Guid requested, string taskId,
            CancellationToken ct) => throw new NotSupportedException();
        public Task<SpaceWmsRuntimeWarehouseOverviewResponse> GetWarehouseOverviewAsync(Guid requested,
            int days, CancellationToken ct) => throw new NotSupportedException();
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceS5_actual_MIN_complete_registry_and_composite_omission_on_portal_GET()
    {
        await using var h = await PortalSeed();
        var db = h.Main.Db;
        var resource = SpaceS5FieldMap.Resource(SceneType);
        void Row(int role, string name, int access) =>
            db.Sys_RoleFieldPerms.Add(new() { RoleId = role, ResourceKey = resource, FieldName = name, Access = access });
        Row(73, "rack.position", 3);
        Row(73, "floor.code", 2);
        Row(72, "rack.code", 2);
        Row(73, "rack.code", 3);
        Row(73, "floor.name", 3);
        await db.SaveChangesAsync();
        var proof = await h.Capture();
        Assert.Equal(SpaceS5Status.ALLOW_READ, proof.Status);
        Assert.False(proof.CanWrite);
        var values = proof.Fields.ToDictionary(f => f.Name, f => f.Access);
        Assert.Equal(3, values["rack.position"]);
        Assert.Equal(2, values["floor.code"]);
        Assert.Equal(2, values["rack.code"]);
        Assert.Equal(1, values["floor.height"]);
        var row = new SpaceResource(h.Main.Tenant, SceneType, h.Site);
        Task<bool> Allows(string path, SpaceS5Use use) => h.Bindings.AllowsAsync(proof.BindingId, row, path, use);
        foreach (var use in Enum.GetValues<SpaceS5Use>())
        {
            Assert.False(await Allows("floors[*].newMember", use));
            foreach (var path in SpaceS5FieldMap.Fields(SceneType).Single(x => x.Name == "rack.position").Paths)
                Assert.False(await Allows(path, use));
            Assert.Equal(use != SpaceS5Use.Export, await Allows("floors[*].code", use));
        }
        Assert.False(await h.Bindings.AllowsAsync(proof.BindingId, row with { TenantId = Guid.NewGuid() },
            "floors[*].code", SpaceS5Use.Read));
        var response = await h.Get(h.Site);
        Assert.Equal(200, response.Status);
        using var document = JsonDocument.Parse(response.Body);
        var floor = document.RootElement.GetProperty("floors")[0];
        Assert.False(floor.TryGetProperty("name", out _));
        Assert.Equal("F1", floor.GetProperty("code").GetString());
        var rack = floor.GetProperty("racks")[0];
        Assert.Equal("SIM-R", rack.GetProperty("code").GetString());
        foreach (var name in new[] { "x", "y", "z" }) Assert.False(rack.TryGetProperty(name, out _));
        Assert.Equal(1000, rack.GetProperty("width").GetInt32());
        Assert.Equal(SpaceS5Status.DENY, (await h.Capture(SceneType, SpaceAccessAction.Export)).Status);
        Assert.Equal(SpaceS5Status.ALLOW_READ, (await h.Check(proof.BindingId)).Status);
        Assert.Equal(SpaceS5Status.DENY, (await h.Check(Guid.NewGuid())).Status);
        Assert.Equal(SpaceS5Status.DENY, (await h.Bindings.RecheckAsync(proof.BindingId, h.Site, SpaceResourceType.Task, ReadPortal)).Status);
        Row(73, "floor.height", 3);
        await db.SaveChangesAsync();
        Assert.Equal(SpaceS5Status.STALE, (await h.Check(proof.BindingId)).Status);
        Assert.False(await Allows("floors[*].code", SpaceS5Use.Sort));
        Row(73, "unregistered", 3);
        await db.SaveChangesAsync();
        Assert.Equal(SpaceS5Status.UNAVAILABLE, (await h.Capture()).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceS5_three_resources_require_the_same_clause_and_recheck_export_and_current_source()
    {
        await using var h = await PortalSeed(includeRuntime: true);
        var site = Assert.Single(await h.Controller.GetPortalSites(default));
        Assert.True(site.CanViewScene && site.CanViewStock && site.CanViewTasks);
        Assert.False(site.CanExport);
        Assert.Single(await h.Controller.GetPortalOrganizations(default));
        var db = h.Space;
        var tenant = h.Main.Tenant;
        var row = new SpaceResource(tenant, SpaceResourceType.Stock, h.Site, OwnerId: "SIM-A");
        var restricted = SpaceExternalGrant.Create(tenant, h.Org, h.Site, h.Policy, true,
            DateTime.UtcNow.AddDays(-1), null, SpaceExternalGrantStatus.Active);
        db.AddRange(restricted, SpaceExternalGrantOwner.Create(tenant, restricted.Id, "SIM-B"));
        await db.SaveChangesAsync();
        var export = await h.Capture(SpaceResourceType.Stock, SpaceAccessAction.Export);
        Assert.Equal(SpaceS5Status.ALLOW_READ, export.Status);
        const string path = "items[*].physicalQuantity";
        Assert.False(await h.Bindings.AllowsAsync(export.BindingId, row, path, SpaceS5Use.Export));
        var own = row with { OwnerId = "SIM-B" };
        Assert.True(await h.Bindings.AllowsAsync(export.BindingId, own, path, SpaceS5Use.Export));
        Assert.False(await h.Bindings.AllowsAsync(export.BindingId, own, path, SpaceS5Use.Search));
        Assert.False(await h.Bindings.AllowsAsync(export.BindingId, own with { SiteId = Guid.NewGuid() }, path, SpaceS5Use.Export));
        var core = h.Main.Db;
        var resource = SpaceS5FieldMap.Resource(SpaceResourceType.Stock);
        core.Sys_RoleFieldPerms.Add(new() { RoleId = 73, ResourceKey = resource, FieldName = "physicalQuantity", Access = 3 });
        core.Sys_RoleFieldPerms.Add(new() { RoleId = 73, ResourceKey = SpaceS5FieldMap.Resource(SpaceResourceType.Task),
            FieldName = "anchor", Access = 3 });
        await core.SaveChangesAsync();
        Assert.False(await h.Bindings.AllowsAsync(export.BindingId, own, path, SpaceS5Use.Export));
        var stock = JsonSerializer.SerializeToElement(await h.Controller.GetPortalStock(h.Site, default), JsonSerializerOptions.Web);
        var task = JsonSerializer.SerializeToElement(await h.Controller.GetPortalTasks(h.Site, default), JsonSerializerOptions.Web);
        Assert.False(stock.GetProperty("items")[0].TryGetProperty("physicalQuantity", out _));
        Assert.Equal(2, stock.GetProperty("items")[0].GetProperty("allocatedQuantity").GetDecimal());
        foreach (var axis in new[] { "X", "Y", "Z" })
            Assert.False(task.GetProperty("items")[0].TryGetProperty("anchor" + axis + "Millimeters", out _));
        Assert.Equal("SIM-T", task.GetProperty("items")[0].GetProperty("taskId").GetString());
        await core.Sys_RoleFieldPerms.Where(f => f.ResourceKey == resource).ExecuteUpdateAsync(s => s.SetProperty(f => f.Access, 4));
        Assert.Equal(SpaceS5Status.UNAVAILABLE, (await h.Capture(SpaceResourceType.Stock)).Status);
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM cp6_authentication_v1.identity_admission_revisions WHERE tenant_id={tenant} AND object_key='role:73'
            """);
        Assert.Equal(SpaceS5Status.UNAVAILABLE, (await h.Capture(SpaceResourceType.Task)).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceS5_exact_original_shared_policy_null_policy_grant_insert_delete_and_ABA()
    {
        await using var h = await PortalSeed();
        var db = h.Space;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_ExternalGrant" SET "GrantVersion"=9223372036854775807 WHERE "Id"={h.Grant}
            """);
        var first = await h.Capture();
        Assert.Equal(SpaceS5Status.ALLOW_READ, first.Status);
        var raw = await h.Original(first.BindingId);
        using var doc = JsonDocument.Parse(raw);
        var binding = doc.RootElement;
        Assert.False(binding.GetProperty("externalWriteAllowed").GetBoolean());
        Assert.Equal("SPACE-S5-AUTHORIZATION/1", binding.GetProperty("schema").GetString());
        var vector = binding.GetProperty("spaceVersions");
        var grants = vector.GetProperty("grants").EnumerateArray().ToArray();
        Assert.Equal(3, grants.Length);
        Assert.Equal(grants.Select(g => g.GetProperty("grantId").GetGuid()).Order(),
            binding.GetProperty("grantClauses").EnumerateArray().Select(c => c.GetProperty("grantId").GetGuid()));
        foreach (var key in new[] { "organization", "membership" })
            Assert.Equal(8, vector.GetProperty(key).GetProperty("rowVersion").GetBytesFromBase64().Length);
        Assert.All(grants, g => Assert.Equal(8, g.GetProperty("grantRowVersion").GetBytesFromBase64().Length));
        Assert.Contains(grants, g => g.GetProperty("grantVersion").GetString() == long.MaxValue.ToString());
        var shared = grants.Where(g => g.GetProperty("fieldPolicyId").ValueKind != JsonValueKind.Null).ToArray();
        Assert.Equal(2, shared.Length);
        foreach (var key in new[] { "fieldPolicyId", "fieldPolicyVersion", "fieldPolicyRowVersion" })
            Assert.Equal(shared[0].GetProperty(key).GetString(), shared[1].GetProperty(key).GetString());
        var empty = grants.Single(g => g.GetProperty("fieldPolicyId").ValueKind == JsonValueKind.Null);
        Assert.Equal("0", empty.GetProperty("fieldPolicyVersion").GetString());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("fieldPolicyRowVersion").ValueKind);
        var membership = vector.GetProperty("grantSetMembershipRef");
        var bytes = membership.GetProperty("canonicalReferenceBase64").GetBytesFromBase64();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), membership.GetProperty("rawSha256").GetString());
        using var members = JsonDocument.Parse(bytes);
        Assert.Equal(3, members.RootElement.GetProperty("grantIds").GetArrayLength());
        Assert.Equal(first.BindingId, members.RootElement.GetProperty("bindingId").GetGuid());
        var foreign = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_s5_v1.bindings
                (tenant_id,binding_id,actor_id,organization_id,membership_id,site_id,resource,purpose,original,content_digest,valid_until)
            SELECT tenant_id,{foreign},actor_id,organization_id,membership_id,site_id,resource,purpose,original,
                   sha256(uuid_send({foreign})),valid_until
                FROM cp6_space_s5_v1.bindings WHERE tenant_id={h.Main.Tenant} AND binding_id={first.BindingId}
            """);
        Assert.Equal(SpaceS5Status.STALE, (await h.Check(foreign)).Status);

        await using var other = SpaceDesignContext(db.Database.GetConnectionString()!, new(h.Main.Tenant, h.Main.User));
        var extra = SpaceExternalGrant.Create(h.Main.Tenant, h.Org, Guid.NewGuid(), null, false,
            DateTime.UtcNow.AddHours(-1), null, SpaceExternalGrantStatus.Active);
        await using (var tx = await other.Database.BeginTransactionAsync())
        {
            other.Add(extra);
            await other.SaveChangesAsync();
            var pending = h.Check(first.BindingId);
            await Task.Delay(100);
            Assert.False(pending.IsCompleted);
            await tx.CommitAsync();
            Assert.Equal(SpaceS5Status.STALE, (await pending).Status);
        }
        var second = await h.Capture();
        Assert.Equal(SpaceS5Status.ALLOW_READ, second.Status);
        await other.Database.ExecuteSqlInterpolatedAsync($"""DELETE FROM public."Space_ExternalGrant" WHERE "Id"={extra.Id}""");
        Assert.Equal(SpaceS5Status.STALE, (await h.Check(second.BindingId)).Status);
        Assert.Equal(SpaceS5Status.STALE, (await h.Check(first.BindingId)).Status);
        Assert.Equal(raw, await h.Original(first.BindingId));
        var fresh = await h.Capture();
        await other.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_FieldPolicyField" SET "MaskingRule"="MaskingRule" WHERE "PolicyId"={h.Policy}
            """);
        Assert.Equal(SpaceS5Status.STALE, (await h.Check(fresh.BindingId)).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceS5_missing_registry_is_unavailable_without_default_or_original()
    {
        await using var h = await PortalSeed(incomplete: true);
        Assert.Equal(SpaceS5Status.UNAVAILABLE, (await h.Capture()).Status);
        Assert.Equal(503, (await h.Get(h.Site)).Status);
        Assert.Equal(0, await h.Space.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_space_s5_v1.bindings WHERE tenant_id={h.Main.Tenant}
            """).SingleAsync());
    }

    private sealed class PortalCommitFault : DbTransactionInterceptor
    {
        internal int Phase;
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Phase != 1) return new(result);
            Phase++;
            throw new Npgsql.PostgresException("模拟整笔回滚", "ERROR", "ERROR", "40001");
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (Phase != 2) return Task.CompletedTask;
            Phase++;
            throw new IOException("模拟提交回包丢失");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceS5_serialization_retry_and_unknown_commit_recover_only_one_original()
    {
        var fault = new PortalCommitFault();
        await using var h = await PortalSeed(interceptor: fault);
        fault.Phase = 1;
        var read = await h.Capture();
        Assert.Equal(3, fault.Phase);
        Assert.Equal(SpaceS5Status.ALLOW_READ, read.Status);
        // 命中旧原件时丢失本次提交回包，也必须按真正命中的编号恢复。
        fault.Phase = 2;
        var reused = await h.Capture();
        Assert.Equal(3, fault.Phase);
        Assert.Equal(SpaceS5Status.ALLOW_READ, reused.Status);
        Assert.Equal(read.BindingId, reused.BindingId);
        Assert.Equal(read.BindingId, await h.Space.Database.SqlQuery<Guid>($"""
            SELECT binding_id AS "Value" FROM cp6_space_s5_v1.bindings WHERE tenant_id={h.Main.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceS5_mid_read_revoke_is_identical_to_not_found_and_savepoint_cannot_issue()
    {
        await using var h = await PortalSeed();
        var db = h.Space;
        var first = await h.Capture();
        Assert.Equal(SpaceS5Status.ALLOW_READ, first.Status);
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("before_change");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."Space_ExternalMembership" SET "Status"=2 WHERE "OrganizationId"={h.Org}
                """);
            Assert.Equal(SpaceS5Status.UNAVAILABLE, (await h.Check(first.BindingId)).Status);
            await tx.RollbackToSavepointAsync("before_change");
            Assert.Equal(SpaceS5Status.UNAVAILABLE, (await h.Capture()).Status);
            await tx.ReleaseSavepointAsync("before_change");
            Assert.Equal(SpaceS5Status.UNAVAILABLE, (await h.Capture()).Status);
            await tx.RollbackAsync();
        }
        Assert.Equal(SpaceS5Status.ALLOW_READ, (await h.Check(first.BindingId)).Status);
        var absent = await h.Get(Guid.NewGuid());
        Assert.Equal(404, absent.Status);
        h.Scene.DuringRead = async () =>
        {
            Assert.Null(db.Database.CurrentTransaction);
            await h.Main.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."Space_ExternalMembership" SET "Status"=2 WHERE "OrganizationId"={h.Org}
                """);
        };
        var revoked = await h.Get(h.Site);
        Assert.Equal(404, revoked.Status);
        Assert.Equal(absent.Body, revoked.Body);
        Assert.Equal(SpaceS5Status.DENY, (await h.Check(first.BindingId)).Status);
        Assert.Equal(revoked.Body, (await h.Get(h.Site)).Body);
    }
}
