using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Space.Compatibility;
using CP6.Core.Services.Space.Observability;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.WebApi.Controllers.Space;
using CP6.WebApi.Filters;
using CP6.WebApi.Middleware;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Review1304_HiddenZoneCodeDoesNotOrderPublishedObjects()
    {
        await using var h = await PortalSeed();
        var db = h.Space;
        var t = h.Main.Tenant;
        var actor = new ExternalActor(t, h.Main.User, h.Org);
        var clock = new SystemSpaceClock();
        var gate = new CompatibilitySpaceDesignAccessEvaluator(actor, Options.Create(new SpaceCompatibilityOptions
        {
            DesignApiEnabled = true,
            Sites = [new SpaceSiteCompatibilityOptions
            {
                TenantId = t, SiteId = h.Site, Mode = SpaceSiteMode.DesignV1, CutoverState = SpaceCutoverState.DesignV1,
                Evidence = new SpaceCutoverEvidence
                {
                    BootstrapVerified = true, WmsIdentityVerified = true, RuntimeHashVerified = true
                }
            }]
        }));
        var design = new SpaceDesignV1Service(db, actor, clock, null!, gate, null!, null!);
        var portal = new SpaceExternalPortalService(db, actor, clock, new SpaceAccessEvaluator(db, actor, clock),
            new SpacePublishedSceneReader(design), h.Scene, h.Bindings);
        var model = await db.Models.SingleAsync(m => m.SiteId == h.Site);
        var previous = await db.Versions.SingleAsync(v => v.Id == h.Version);
        model.BeginCutover(Guid.NewGuid());
        model.MarkFrozen();
        model.MarkBootstrapping();
        model.MarkVerified(previous);
        model.ActivateDesignV1();
        await db.SaveChangesAsync();
        var resource = SpaceS5FieldMap.Resource(SceneType);
        var roles = h.Main.Db.Sys_RoleFieldPerms;
        roles.Add(new() { RoleId = 73, ResourceKey = resource, FieldName = "zone.code", Access = 3 });
        roles.Add(new() { RoleId = 72, ResourceKey = resource, FieldName = "floor.level", Access = 1 });
        roles.Add(new() { RoleId = 73, ResourceKey = resource, FieldName = "floor.level", Access = 3 });
        await h.Main.Db.SaveChangesAsync();
        var proof = await h.Capture();
        Assert.Equal(SpaceS5Status.ALLOW_READ, proof.Status);
        Assert.False(proof.CanWrite);
        Assert.Equal(1, proof.Fields.Single(f => f.Name == "floor.level").Access);
        var floor = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var path = SpaceS5FieldMap.Fields(SceneType).Single(f => f.Name == "zone.code").Paths.Single();
        Assert.False(await h.Bindings.AllowsAsync(proof.BindingId, new(t, SceneType, h.Site, floor, a), path, SpaceS5Use.Sort));
        async Task<string[]> ReadVersion(int n, string codeA, string codeB)
        {
            var version = SpaceModelVersion.CreateDraft(t, model.Id, n, "模拟分区调整");
            db.AddRange(version, SpaceFloorRevision.Create(t, version.Id, floor, h.Site, 1, "F1", "一楼", 0, 3000),
                SpaceZoneRevision.Create(t, version.Id, a, floor, codeA, 1, "甲区"),
                SpaceZoneRevision.Create(t, version.Id, b, floor, codeB, 1, "乙区"));
            await db.SaveChangesAsync();
            version.BeginValidation();
            version.MarkReady(SpaceDesignSampleHash, "SIMULATED/v1", SpaceDesignSampleHash);
            version.BeginPublishing();
            previous.MarkSuperseded();
            await db.SaveChangesAsync();
            version.MarkPublished(h.Main.User, DateTime.UtcNow);
            model.SetPublishedVersion(version, SpaceDesignSampleHash);
            await db.SaveChangesAsync();
            previous = version;
            var response = await portal.GetPublishedSceneAsync(h.Site);
            Assert.Equal(version.Id, response.PublishedVersionId);
            var zones = Assert.Single(response.Floors).Zones;
            Assert.Equal(2, zones.Count);
            Assert.All(zones, z => Assert.False(JsonSerializer.SerializeToElement(z, JsonSerializerOptions.Web).TryGetProperty("code", out _)));
            return zones.Select(z => z.LogicalId == a ? "A" : z.LogicalId == b ? "B" : "未知").ToArray();
        }
        var first = await ReadVersion(2, "Z01", "Z02");
        var second = await ReadVersion(3, "Z02", "Z01");
        output.WriteLine("同一楼层和两个逻辑区域，隐藏编码换位。排序授权为拒绝，编码均已省略。前后顺序 {0} / {1}",
            string.Join(",", first), string.Join(",", second));
        Assert.Equal(first, second);
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304_GrantChildrenRevertedAndExpiryDuringRead()
    {
        await using var h = await PortalSeed();
        var db = h.Space;
        var first = await h.Capture();
        Assert.Equal(SpaceS5Status.ALLOW_READ, first.Status);
        var child = SpaceExternalGrantFloor.Create(h.Main.Tenant, h.Grant, Guid.NewGuid());
        db.Add(child);
        await db.SaveChangesAsync();
        Assert.Equal(SpaceS5Status.STALE, (await h.Check(first.BindingId)).Status);
        await db.ExternalGrantFloors.Where(x => x.GrantId == h.Grant).ExecuteDeleteAsync();
        Assert.Equal(SpaceS5Status.STALE, (await h.Check(first.BindingId)).Status);
        var missing = await h.Get(Guid.NewGuid());
        Assert.Equal(404, missing.Status);
        var until = DateTime.UtcNow.AddSeconds(4);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_ExternalGrant" SET "ValidToUtc"={until} WHERE "Id"={h.Grant}
            """);
        var timed = await h.Capture();
        Assert.Equal(SpaceS5Status.ALLOW_READ, timed.Status);
        Assert.True(Math.Abs((timed.ValidUntilUtc-until).Ticks) < 10);
        var taken = false;
        h.Scene.DuringRead = async () =>
        {
            Assert.Null(db.Database.CurrentTransaction);
            taken = true;
            var remaining = until - DateTime.UtcNow;
            Assert.True(remaining > TimeSpan.Zero);
            await Task.Delay(remaining + TimeSpan.FromMilliseconds(50));
        };
        var expired = await h.Get(h.Site);
        Assert.True(taken);
        Assert.Equal(404, expired.Status);
        Assert.Equal(missing.Body, expired.Body);
        Assert.Equal(SpaceS5Status.DENY, (await h.Check(timed.BindingId)).Status);
        output.WriteLine("授权子项新增及恢复均为 STALE。锁外取数跨到期时点，404 正文与不存在一致，按原号复核为 DENY。");
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304_SiteRefreshFootprintAndUnavailableStorage()
    {
        await using var h = await PortalSeed();
        var db = h.Space;
        async Task<long> Count() => await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_space_s5_v1.bindings WHERE tenant_id={h.Main.Tenant}
            """).SingleAsync();
        var before = await Count();
        for (var i = 1; i <= 4; ++i)
        {
            Assert.Single(await h.Controller.GetPortalSites(default));
            var after = await Count();
            var bytes = await db.Database.SqlQuery<long>($"""
                SELECT sum(octet_length(original))::bigint AS "Value" FROM cp6_space_s5_v1.bindings WHERE tenant_id={h.Main.Tenant}
                """).SingleAsync();
            output.WriteLine("同一站点第 {0} 次刷新，累计新增 {1} 份，原件文本共 {2} 字节。", i, after-before, bytes);
        }
        var saved = await Count();
        Assert.Equal(3, saved - before);
        var ran = false;
        h.Scene.DuringRead = () => { ran = true; return Task.CompletedTask; };
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION cp6_space_s5_v1.review_refuse() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN RAISE EXCEPTION '模拟原件不可写' USING ERRCODE='53100'; END $body$;
            CREATE TRIGGER review_refuse BEFORE INSERT ON cp6_space_s5_v1.bindings
                FOR EACH ROW EXECUTE FUNCTION cp6_space_s5_v1.review_refuse();
            """);
        try
        {
            var response = await h.Get(h.Site);
            Assert.Equal(503, response.Status);
            Assert.False(ran);
            Assert.Equal(saved, await Count());
            output.WriteLine("原件写入失败返回 503，未调用场景来源，未保存半份原件。");
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER review_refuse ON cp6_space_s5_v1.bindings;
                DROP FUNCTION cp6_space_s5_v1.review_refuse();
                """);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304_NestedCollectionsAndSameLocationRowsIgnoreHiddenOrder()
    {
        await using var h = await PortalSeed(includeRuntime: true);
        var roles = h.Main.Db.Sys_RoleFieldPerms;
        void Hide(SpaceResourceType type, string name) => roles.Add(new()
        {
            RoleId = 73, ResourceKey = SpaceS5FieldMap.Resource(type), FieldName = name, Access = 3
        });
        foreach (var name in new[] { "zone.code", "aisle.code", "rack.code", "rackLevel.geometry",
                     "location.code", "element.businessCode" }) Hide(SceneType, name);
        Hide(SpaceResourceType.Stock, "lotNumber");
        Hide(SpaceResourceType.Task, "taskId");
        await h.Main.Db.SaveChangesAsync();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var reversed = false;
        int[] Order() => reversed ? [1, 0] : [0, 1];
        string Code(int i) => (reversed ? 1 - i : i).ToString();
        h.Scene.ProjectScene = scene =>
        {
            var zone = scene.Zones.Single();
            var rack = scene.Racks.Single();
            var floor = rack.FloorLogicalId;
            SpaceSceneRevisionDto Revision(int i) => zone.Revision with { LogicalId = ids[i] };
            return scene with
            {
                Zones = Order().Select(i => zone with { Revision = Revision(i), ZoneCode = Code(i) }).ToArray(),
                Aisles = Order().Select(i => new SpaceSceneAisleDto(Revision(i), ids[i], Code(i), "模拟",
                    "[]", "[]", 1)).ToArray(),
                Racks = Order().Select(i => rack with { Revision = Revision(i), ZoneLogicalId = ids[i],
                    RackCode = Code(i) }).ToArray(),
                RackLevels = Order().Select(i => new SpaceSceneRackLevelDto(Revision(i), ids[i],
                    reversed ? 2 - i : i + 1, 0, 1000, 1, 1, 1000, 1000, 30, 1)).ToArray(),
                Locations = Order().Select(i => new SpaceSceneLocationDto(Revision(i), floor, ids[i], Code(i),
                    1, 1, 1, 1000, 1000, 1000, 1, "SIM", "SIM")).ToArray(),
                Elements = Order().Select(i => new SpaceSceneElementDto(Revision(i), floor, null, "SIM", "[]",
                    null, null, 0, 0, 0, 0, 100, 100, 100, Code(i), null, null, false, 1, null, null)).ToArray()
            };
        };
        h.Scene.StockRows = row => Order().Select(i => row with { LotNumber = Code(i), MaterialNumber = $"M{i}" }).ToArray();
        h.Scene.TaskRows = row => Order().Select(i => row with { TaskId = Code(i), MaterialNumber = $"M{i}" }).ToArray();
        async Task<string[]> Read()
        {
            var floor = Assert.Single((await h.Controller.GetPortalPublishedScene(h.Site, default)).Floors);
            var stock = (await h.Controller.GetPortalStock(h.Site, default)).Items;
            var tasks = (await h.Controller.GetPortalTasks(h.Site, default)).Items;
            Assert.All(stock, row => Assert.Null(row.LotNumber));
            Assert.All(tasks, row => Assert.Null(row.TaskId));
            object[] lists = [floor.Zones, floor.Aisles, floor.Racks, floor.RackLevels, floor.Locations,
                floor.Elements, stock, tasks];
            return lists.Select(list =>
            {
                var json = JsonSerializer.SerializeToElement(list, JsonSerializerOptions.Web);
                Assert.Equal(2, json.GetArrayLength());
                return json.GetRawText();
            }).ToArray();
        }
        var first = await Read();
        reversed = true;
        Assert.Equal(first, await Read());
    }

    private sealed class PortalAuditDatabase(Func<CP6Context> create) : ISpaceAuditDbContextFactory
    {
        public CP6Context CreateDbContext() => create();
    }

    private sealed class PortalRootCounter : DbCommandInterceptor
    {
        public readonly Dictionary<Guid, int> Holds = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("cp6_space_s5_v1.hold(", StringComparison.Ordinal))
            {
                var tx = eventData.Context!.Database.CurrentTransaction!.TransactionId;
                Holds[tx] = Holds.GetValueOrDefault(tx) + 1;
            }
            return new(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceS5_site_disclosure_shares_one_root_and_audits_all_three_originals_per_request()
    {
        var counter = new PortalRootCounter();
        await using var h = await PortalSeed(interceptor: counter);
        for (var i = 0; i < 2; ++i)
        {
            counter.Holds.Clear();
            var response = await AuditedPortal(h, nameof(h.Controller.GetPortalSites),
                async () => await h.Controller.GetPortalSites(default));
            Assert.Equal(200, response.Status);
            // 三次独立捕获，服务返回前与 MVC 输出前各一次整组复核。
            Assert.Equal(5, counter.Holds.Count);
            Assert.All(counter.Holds.Values, count => Assert.Equal(1, count));
        }
        var counts = await h.Space.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_space_s5_v1.binding_references
            WHERE tenant_id={h.Main.Tenant} GROUP BY binding_id
            """).ToArrayAsync();
        // 两次请求各有开始、输出完成两个事件，均关联同一组三份原件。
        Assert.Equal(new[] { 4, 4, 4 }, counts);
    }

    // 让真实审计 INSERT 等待另一连接的表锁，直到授权或发布事实已经改变。
    private async Task<(int Status, byte[] Body)> AuditedPortal(PortalFixture h, string method,
        Func<Task<object>> read, Func<Task>? duringAudit = null, CancellationToken aborted = default,
        Func<object, ObjectResult>? resultFactory = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddControllers();
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider, User = h.Main.Http.User };
        http.RequestAborted = aborted;
        h.Http.HttpContext = http;
        http.Request.Method = "GET";
        var sites = "/api/space/portal/v1/sites";
        http.Request.Path = method switch
        {
            nameof(h.Controller.GetPortalPublishedScene) => $"{sites}/{h.Site:D}/published-scene",
            nameof(h.Controller.GetPortalStock) => $"{sites}/{h.Site:D}/stock",
            nameof(h.Controller.GetPortalTasks) => $"{sites}/{h.Site:D}/tasks",
            _ => sites
        };
        http.Response.Headers["X-Trace-ID"] = "simulated-trace";
        http.Response.Headers["X-Correlation-ID"] = "simulated-request";
        using var stream = new MemoryStream();
        http.Response.Body = stream;
        var accessor = new SpaceExecutionContextAccessor();
        using var execution = accessor.Push(SpaceExecutionContext.ForUser(h.Main.Tenant, h.Main.User.ToString(),
            "模拟用户", Guid.NewGuid(), "simulated-trace", h.Org.ToString()));
        var writer = new SpaceAuditWriter(new PortalAuditDatabase(() =>
            server.Context(new TenantContext { CurrentTenantId = h.Main.Tenant })), accessor,
            NullLogger<SpaceAuditWriter>.Instance);
        var filter = new SpaceAuditActionFilter(writer);
        var middleware = new SpaceDesignProblemDetailsMiddleware(async c =>
        {
            var action = new ActionContext(c, new RouteData(), new ControllerActionDescriptor
            {
                MethodInfo = typeof(SpaceExternalPortalController).GetMethod(method)!
            });
            var executing = new ActionExecutingContext(action, [], new Dictionary<string, object?>
                { ["siteId"] = h.Site }, h.Controller);
            var executed = new ActionExecutedContext(action, [], h.Controller);
            await filter.OnActionExecutionAsync(executing, async () =>
            {
                var value = await read();
                executed.Result = resultFactory?.Invoke(value) ?? new ObjectResult(value);
                return executed;
            });
            await executed.Result!.ExecuteResultAsync(action);
        }, NullLogger<SpaceDesignProblemDetailsMiddleware>.Instance);
        if (duringAudit is null)
            await middleware.InvokeAsync(http);
        else
        {
            var db = h.Main.Db.Database;
            await using var blocker = await db.BeginTransactionAsync();
            await db.ExecuteSqlRawAsync("""LOCK TABLE public."Space_AuditEvent" IN SHARE MODE""");
            var response = middleware.InvokeAsync(http);
            try
            {
                var waiting = false;
                for (var i = 0; i < 500 && !response.IsCompleted; ++i)
                {
                    waiting = await db.SqlQuery<bool>($"""
                        SELECT EXISTS (SELECT 1 FROM pg_locks WHERE relation='public."Space_AuditEvent"'::regclass
                            AND NOT granted AND pg_backend_pid()=ANY(pg_blocking_pids(pid))) AS "Value"
                        """).SingleAsync();
                    if (waiting) break;
                    await Task.Delay(20);
                }
                Assert.True(waiting);
                Assert.Equal(0, stream.Length);
                Assert.Null(h.Space.Database.CurrentTransaction);
                await duringAudit();
            }
            finally
            {
                await blocker.CommitAsync();
                try { await response; }
                catch (OperationCanceledException) when (aborted.IsCancellationRequested)
                {
                    Assert.Equal(0, stream.Length);
                    throw;
                }
            }
        }
        Assert.Null(h.Space.Database.CurrentTransaction);
        return (http.Response.StatusCode, stream.ToArray());
    }

    [CurrentPermissionPostgresFact]
    public Task SpaceS5_failed_audit_reference_rolls_back_event_and_discards_tasks() =>
        AssertReferenceFailure(afterOutput: false);

    [CurrentPermissionPostgresFact]
    public Task Review1304R2_FailedFinalReferenceLeavesOnlyStarted() =>
        AssertReferenceFailure(afterOutput: true);

    private async Task AssertReferenceFailure(bool afterOutput)
    {
        await using var h = await PortalSeed(includeRuntime: true);
        var db = h.Space.Database;
        await db.ExecuteSqlRawAsync("""
            CREATE FUNCTION cp6_space_s5_v1.refuse_link() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                IF TG_NARGS > 0 AND EXISTS (SELECT 1 FROM public."Space_AuditEvent"
                           WHERE "Id"=NEW.reference_id AND "Outcome"='Started') THEN RETURN NEW; END IF;
                RAISE EXCEPTION '模拟审计引用写入失败' USING ERRCODE='53100';
            END $body$;
            """);
        await db.ExecuteSqlRawAsync(afterOutput
            ? "CREATE TRIGGER refuse_link BEFORE INSERT ON cp6_space_s5_v1.binding_references FOR EACH ROW EXECUTE FUNCTION cp6_space_s5_v1.refuse_link('final')"
            : "CREATE TRIGGER refuse_link BEFORE INSERT ON cp6_space_s5_v1.binding_references FOR EACH ROW EXECUTE FUNCTION cp6_space_s5_v1.refuse_link()");
        try
        {
            var result = await AuditedPortal(h, nameof(h.Controller.GetPortalTasks),
                async () => await h.Controller.GetPortalTasks(h.Site, default));
            Assert.Equal(afterOutput ? 200 : 503, result.Status);
            Assert.Equal(afterOutput, System.Text.Encoding.UTF8.GetString(result.Body).Contains("SIM-T"));
            var events = await h.Main.Db.SpaceAuditEvents.Where(a => a.TenantId == h.Main.Tenant).ToListAsync();
            if (afterOutput) Assert.Equal(SpaceAuditOutcome.Started, Assert.Single(events).Outcome);
            else Assert.Empty(events);
            Assert.Equal(afterOutput ? 1 : 0, await db.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_space_s5_v1.binding_references WHERE tenant_id={h.Main.Tenant}
                """).SingleAsync());
        }
        finally
        {
            await db.ExecuteSqlRawAsync("""
                DROP TRIGGER refuse_link ON cp6_space_s5_v1.binding_references;
                DROP FUNCTION cp6_space_s5_v1.refuse_link();
                """);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304_RevokeWhileAuditWaitsDiscardsScene()
    {
        await using var h = await PortalSeed();
        var missing = await h.Get(Guid.NewGuid());
        var denied = await AuditedPortal(h, nameof(h.Controller.GetPortalPublishedScene),
            async () => await h.Controller.GetPortalPublishedScene(h.Site, default),
            () => h.Space.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."Space_ExternalMembership" SET "Status"=2 WHERE "OrganizationId"={h.Org}
                """));
        Assert.Equal(404, denied.Status);
        Assert.Equal(missing.Body, denied.Body);
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304_ExpiredWhileAuditWaitsDiscardsAllSites()
    {
        await using var h = await PortalSeed();
        var missing = await h.Get(Guid.NewGuid());
        var until = DateTime.UtcNow.AddSeconds(9);
        await h.Space.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_ExternalGrant" SET "ValidToUtc"={until} WHERE "Id"={h.Grant}
            """);
        var denied = await AuditedPortal(h, nameof(h.Controller.GetPortalSites),
            async () => await h.Controller.GetPortalSites(default), async () =>
            {
                var remaining = until - DateTime.UtcNow;
                Assert.True(remaining > TimeSpan.Zero);
                await Task.Delay(remaining + TimeSpan.FromMilliseconds(50));
            });
        Assert.Equal(404, denied.Status);
        Assert.Equal(missing.Body, denied.Body);
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304_PublishChangeWhileAuditWaitsDiscardsStock()
    {
        await using var h = await PortalSeed(includeRuntime: true);
        var missing = await h.Get(Guid.NewGuid());
        var denied = await AuditedPortal(h, nameof(h.Controller.GetPortalStock),
            async () => await h.Controller.GetPortalStock(h.Site, default),
            () => h.Space.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."Space_Model" SET "CurrentPublishedVersionId"=NULL WHERE "SiteId"={h.Site}
                """));
        Assert.Equal(404, denied.Status);
        Assert.Equal(missing.Body, denied.Body);
    }

    [CurrentPermissionPostgresFact]
    public async Task Review1304_RetentionProtectsAuditedOriginalAndBoundsExpiredCleanup()
    {
        await using var h = await PortalSeed(includeRuntime: true);
        var db = h.Space.Database;
        var tenant = h.Main.Tenant;
        var until = DateTime.UtcNow.AddSeconds(12);
        await db.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_ExternalGrant" SET "ValidToUtc"={until} WHERE "Id"={h.Grant}
            """);
        var task = await h.Capture(SpaceResourceType.Task);
        Assert.Equal(SpaceS5Status.ALLOW_READ, task.Status);
        var original = await h.Original(task.BindingId);
        var scene = await h.Capture();
        var stock = await h.Capture(SpaceResourceType.Stock);
        Assert.Equal(SpaceS5Status.ALLOW_READ, scene.Status);
        Assert.Equal(SpaceS5Status.ALLOW_READ, stock.Status);
        for (var i = 0; i < 2; ++i)
        {
            var result = await AuditedPortal(h, nameof(h.Controller.GetPortalTasks),
                async () => await h.Controller.GetPortalTasks(h.Site, default));
            Assert.Equal(200, result.Status);
            Assert.Contains("SIM-T", System.Text.Encoding.UTF8.GetString(result.Body));
        }
        Assert.Equal(task.BindingId, (await h.Capture(SpaceResourceType.Task)).BindingId);
        Assert.Equal(4, await db.SqlQuery<int>($"""
            SELECT count(DISTINCT a."Id")::int AS "Value" FROM cp6_space_s5_v1.binding_references r
            JOIN public."Space_AuditEvent" a ON a."TenantId"=r.tenant_id AND a."Id"=r.reference_id
            WHERE r.tenant_id={tenant} AND r.binding_id={task.BindingId}
            """).SingleAsync());
        Task<int> Prune(int limit) => db.SqlQuery<int>($"""
            SELECT cp6_space_s5_v1.prune({tenant},{limit}) AS "Value"
            """).SingleAsync();
        Assert.Equal(0, await Prune(100));
        var excessive = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Prune(101));
        Assert.Equal("22023", excessive.SqlState);
        var remaining = until - DateTime.UtcNow;
        Assert.True(remaining > TimeSpan.Zero);
        await Task.Delay(remaining + TimeSpan.FromMilliseconds(100));
        Assert.Equal(1, await Prune(1));
        Assert.Equal(1, await Prune(100));
        Assert.Equal(0, await Prune(100));
        Assert.Equal(original, await h.Original(task.BindingId));
        Assert.Equal(SpaceS5Status.DENY, (await h.Check(scene.BindingId)).Status);
        Assert.Equal(SpaceS5Status.DENY, (await h.Bindings.RecheckAsync(stock.BindingId, h.Site,
            SpaceResourceType.Stock, ReadPortal)).Status);
    }
}
