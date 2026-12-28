using System.Net;
using System.Text.Json;
using CP6.Core.Services.Space;
using CP6.Space.Domain;
using CP6.Tests.Platform;
using CP6.WebApi.Seed;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string PublicationPath = "api/space/publications/v1/";

    [CurrentPermissionPostgresFact]
    public async Task SpacePubPreview_full_set_cursor_concurrent_reservation_and_current_read_recovery()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        await using var other = await SeedForDatabase(database);
        other.Db.Sys_RoleActions.Add(new() { RoleId = 72, MenuId = 900, ActionCode = "source:publish" });
        await other.Db.SaveChangesAsync();
        await SpaceAuditPermissionSeed.EnsureSeededAsync(h.Db);
        await SpaceAuditPermissionSeed.EnsureSeededAsync(h.Db);
        h.Db.ChangeTracker.Clear();
        Assert.False(await other.Db.Sys_MenuActions.AnyAsync(x => x.MenuId == 900 && x.ActionCode == "source:publish"));
        Assert.True(await h.Db.Sys_MenuActions.AnyAsync(x => x.MenuId == 900 && x.ActionCode == "source:publish"));
        Assert.False(await h.Db.Sys_RoleActions.AnyAsync(x => x.MenuId == 900 && x.ActionCode == "source:publish"));
        var (site, warehouse, source, input) = await SourceOriginal(h);
        var cut = await SourceApproval(h, warehouse, source);
        var prior = await Identities(h).RecordAsync(input with { Decision = cut.Members.Single().MappingDecision });
        Assert.Equal(900, await GrantSpaceDesignActions(h, "model:read", "source:publish"));
        var connection = h.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, new(h.Tenant, h.User));
        await db.Database.MigrateAsync();
        var model = SpaceModel.Create(h.Tenant, site);
        var published = SpaceModelVersion.CreateDraft(h.Tenant, model.Id, 1, "既有正式版");
        var old = published.Id;
        var version = SpaceModelVersion.CreateDraft(h.Tenant, model.Id, 2, "模拟改稿", old);
        var floor = SpaceFloorRevision.Create(h.Tenant, version.Id, Guid.NewGuid(), site, 1, "F1", "现楼层", 0, 3000);
        db.AddRange(model, published, version, floor);
        var outside = Guid.NewGuid();
        var missing = Guid.NewGuid();
        db.AddRange(
            SpaceLocationRevision.Create(h.Tenant, version.Id, source, floor.LogicalId, null, prior.LocationCode, 1, 1, 1, 100, 100, 100),
            SpaceLocationRevision.Create(h.Tenant, version.Id, outside, floor.LogicalId, null, "OUTSIDE", 2, 1, 1, 100, 100, 100),
            SpaceFloorRevision.Create(h.Tenant, old, floor.LogicalId, site, 1, "F1", "原楼层", 0, 3000),
            SpaceLocationRevision.Create(h.Tenant, old, missing, floor.LogicalId, null, "OLD", 3, 1, 1, 100, 100, 100));
        var scenario = SpaceModelVersion.CreateInitializingPlanningScenario(h.Tenant, version.ModelId, 3, "模拟情景", old, Guid.NewGuid());
        scenario.CompleteInitialization(0);
        db.Add(scenario);
        await db.SaveChangesAsync();
        published.BeginValidation();
        published.MarkReady(SpaceDesignSampleHash, "模拟旧规则", SpaceDesignSampleHash);
        published.BeginPublishing();
        published.MarkPublished(h.User, DateTime.UtcNow);
        model.BeginCutover(Guid.NewGuid());
        model.MarkFrozen();
        model.MarkBootstrapping();
        model.MarkVerified(published);
        model.ActivateDesignV1();
        model.ReserveDraft(version);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);
        var target = new { warehouseId = warehouse, targetId = cut.TargetId, cut.Definition.Version, cut.Definition.Digest };
        object Request(Guid id, long revision = 0, string kind = "FULL_SNAPSHOT") => new
        {
            siteId = site, modelId = version.ModelId, versionId = id.ToString("D").ToUpperInvariant(),
            expectedContentRevision = revision, expectedPublishedVersionId = old.ToString("D").ToUpperInvariant(),
            targetDefinitionRef = target, manifestKind = kind
        };
        async Task<byte[]> Send(string path, object? body = null, HttpStatusCode status = HttpStatusCode.OK)
        {
            using var response = await host.Send(OperationsRequest(actor, body == null ? HttpMethod.Get : HttpMethod.Post,
                PublicationPath + path, body));
            Assert.True(status == response.StatusCode, await OperationsFailure(response));
            return await response.Content.ReadAsByteArrayAsync();
        }
        async Task<JsonElement> Read(string path, object? body = null) =>
            JsonSerializer.Deserialize<JsonElement>(await Send(path, body));
        static string Text(JsonElement value, string name) => value.GetProperty(name).GetString()!;
        static object Reserve(JsonElement preview) => new
        {
            previewId = Text(preview, "previewId"), previewDigest = Text(preview, "previewDigest")
        };
        async Task<string> State() => JsonSerializer.Serialize(new
        {
            design = await SpaceDesignWriteSet(db),
            model = await db.Models.AsNoTracking().SingleAsync(),
            locations = await h.Db.Space_Locations.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
            bins = await h.Db.WmsBins.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
            targets = await db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM cp6_wms_space_target_v1.definitions""").SingleAsync(),
            bindings = await db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM cp6_space_gate_v1.bindings""").SingleAsync()
        });
        var before = await State();
        var request = Request(version.Id);
        JsonElement first;
        // 独立连接保持租户目标锁，带历史映射、无前检的诊断须在释放前完成。
        await using (var blocker = await h.Db.Database.BeginTransactionAsync())
        {
            await SpaceSourceIdentityService.HoldTargetAsync(h.Db, default);
            first = await Read("previews?limit=1", request).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Contains(first.GetProperty("issues").EnumerateArray(),
                x => Text(x, "code") == "TARGET_PRECHECK_MISSING");
            await blocker.RollbackAsync();
        }
        Assert.False(first.GetProperty("canPublish").GetBoolean());
        Assert.True(first.GetProperty("requiresSourceApproval").GetBoolean());
        Assert.Equal("Draft", Text(first, "status"));
        Assert.Equal("CURRENT", Text(first, "targetState"));
        var total = first.GetProperty("totalItems").GetInt32();
        Assert.Equal(4, total);
        var issues = first.GetProperty("totalIssues").GetInt32();
        Assert.True(issues > 0);
        var digest = Text(first, "previewDigest");
        var all = await Read("previews?limit=200", request);
        Assert.Equal(digest, Text(all, "previewDigest"));
        var rows = all.GetProperty("items").EnumerateArray().ToArray();
        var native = rows.Single(x => x.GetProperty("logicalId").GetGuid() == source);
        Assert.Equal("3", Text(native, "legacyPublishVersion"));
        Assert.Equal("7", Text(native, "sourceLocationVersion"));
        Assert.True(native.GetProperty("versionsDiffer").GetBoolean());
        Assert.Equal("REVIEW_REQUIRED", Text(rows.Single(x => x.GetProperty("logicalId").GetGuid() == missing), "action"));
        var unknown = rows.Single(x => x.GetProperty("logicalId").GetGuid() == outside);
        Assert.Equal("UNKNOWN", Text(unknown, "sourceState"));
        Assert.True(unknown.GetProperty("blocking").GetBoolean());
        var filtered = await Read("previews?objectType=Floor", request);
        Assert.Single(filtered.GetProperty("items").EnumerateArray());
        Assert.Equal(issues, filtered.GetProperty("totalIssues").GetInt32());
        Assert.Equal(total, filtered.GetProperty("totalItems").GetInt32());
        Assert.False(filtered.GetProperty("canPublish").GetBoolean());
        var delta = await Read("previews", Request(version.Id, kind: "DELTA"));
        Assert.Equal("KEEP", Text(delta.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("logicalId").GetGuid() == missing), "action"));
        var pagePath = $"previews/{Text(first, "previewId")}/items?limit=1&cursor=";
        var cursor = Text(first, "nextCursor");
        var next = await Read(pagePath + cursor);
        Assert.Equal(rows[1].GetRawText(), next.GetProperty("items")[0].GetRawText());
        await Send(pagePath + cursor + "&objectType=Floor", status: HttpStatusCode.PreconditionFailed);
        await Send($"previews/{Text(delta, "previewId")}/items?limit=1&cursor={cursor}", status: HttpStatusCode.PreconditionFailed);
        await Send("previews?limit=0", request, HttpStatusCode.BadRequest);
        await Send("previews?limit=201", request, HttpStatusCode.BadRequest);
        var planning = await Read("previews", Request(scenario.Id));
        Assert.False(planning.GetProperty("productionEligible").GetBoolean());
        await Send("reservations", Reserve(planning), HttpStatusCode.UnprocessableEntity);
        await Send("reservations", new { previewId = Text(first, "previewId"), previewDigest = Text(delta, "previewDigest") },
            HttpStatusCode.PreconditionFailed);
        Assert.Equal(0, await ReservationCount());
        // 序列递增不随回滚撤销，首笔必定在插入时收到 40001，后续须从事务根重试。
        await db.Database.ExecuteSqlRawAsync("""
            CREATE SEQUENCE cp6_space_publication_v1.retry_probe;
            CREATE FUNCTION cp6_space_publication_v1.fail_first() RETURNS trigger LANGUAGE plpgsql AS $probe$
            BEGIN
              IF nextval('cp6_space_publication_v1.retry_probe')=1 THEN
                RAISE EXCEPTION 'SIMULATED_SERIALIZATION' USING ERRCODE='40001';
              END IF;
              RETURN NEW;
            END $probe$;
            CREATE TRIGGER fail_first BEFORE INSERT ON cp6_space_publication_v1.reservations
              FOR EACH ROW EXECUTE FUNCTION cp6_space_publication_v1.fail_first();
            """);
        // 在宿主完成提交后、客户端解读首个响应前丢弃回包。并发请求使用独立 HTTP 请求和数据库连接。
        async Task LoseResponse()
        {
            using var reply = await host.Send(OperationsRequest(actor, HttpMethod.Post,
                PublicationPath + "reservations", Reserve(first)));
            Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
            throw new IOException("模拟提交回包丢失");
        }
        var lost = Assert.ThrowsAsync<IOException>(LoseResponse);
        var results = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(i => Read("reservations", Reserve(i % 2 == 0 ? first : all))));
        await lost;
        Assert.True(await db.Database.SqlQueryRaw<long>(
            """SELECT last_value AS "Value" FROM cp6_space_publication_v1.retry_probe""").SingleAsync() >= 2);
        var id = results[0].GetProperty("identity").GetProperty("publicationId").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.All(results, x => Assert.Equal(results[0].GetProperty("identity").GetRawText(), x.GetProperty("identity").GetRawText()));
        Assert.Equal(1, await ReservationCount());
        Assert.Equal(before, await State());
        var lookup = $"versions/{version.Id:D}/reservation";
        Assert.Equal(id, (await Read(lookup)).GetProperty("publicationId").GetGuid());
        var absent = await Send($"versions/{Guid.NewGuid():D}/reservation", status: HttpStatusCode.NotFound);
        Assert.Equal(absent, await Send($"versions/{scenario.Id:D}/reservation", status: HttpStatusCode.NotFound));
        await GrantSpaceDesignActions(other, "model:read");
        actor = await Login(host, other);
        Assert.Equal(absent, await Send(lookup, status: HttpStatusCode.NotFound));
        Assert.Equal(absent, await Send(pagePath + cursor, status: HttpStatusCode.NotFound));
        Assert.Equal(absent, await Send("reservations", Reserve(first), HttpStatusCode.NotFound));
        actor = await Login(host, h);

        var changed = await db.Versions.SingleAsync(x => x.Id == version.Id);
        changed.TouchContent();
        await db.SaveChangesAsync();
        await Send(pagePath + cursor, status: HttpStatusCode.PreconditionFailed);
        await Send("reservations", Reserve(first), HttpStatusCode.PreconditionFailed);
        var revised = await Read("previews", Request(version.Id, 1));
        Assert.NotEqual(digest, Text(revised, "previewDigest"));
        var same = await Read("reservations", Reserve(revised));
        Assert.Equal(id, same.GetProperty("identity").GetProperty("publicationId").GetGuid());
        Assert.NotEqual(Text(results[0], "contextRef"), Text(same, "contextRef"));
        Assert.Equal(1, await ReservationCount());
        await RevokeTransferAction(h, "space", "source:publish");
        Assert.Equal(id, (await Read(lookup)).GetProperty("publicationId").GetGuid());
        Assert.Equal(Text(revised, "previewDigest"), Text(await Read("previews", Request(version.Id, 1)), "previewDigest"));
        Assert.Equal(absent, await Send("reservations", Reserve(revised), HttpStatusCode.NotFound));
        await RevokeTransferAction(h, "wms-location", "query");
        var restricted = await Read("previews", Request(version.Id, 1));
        Assert.Equal("UNKNOWN", Text(restricted, "targetState"));
        Assert.False(restricted.GetProperty("canPublish").GetBoolean());
        Assert.Equal(id, (await Read(lookup)).GetProperty("publicationId").GetGuid());
        await RevokeTransferAction(h, "space", "model:read");
        Assert.Equal(absent, await Send(lookup, status: HttpStatusCode.NotFound));
        Assert.Equal(absent, await Send(pagePath + cursor, status: HttpStatusCode.NotFound));
        Assert.Equal(absent, await Send("previews", request, HttpStatusCode.NotFound));

        Task<int> ReservationCount() => db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_space_publication_v1.reservations WHERE tenant_id={h.Tenant}
            """).SingleAsync();
    }
}
