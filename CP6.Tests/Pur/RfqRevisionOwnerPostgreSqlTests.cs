using System.Text;
using System.Text.Json;
using System.Net;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string RfqUri = "/api/pur/rfq/v1/";
    private static readonly string[] RfqActions = ["create", "revision.create", "draft.edit", "issue", "quote.edit", "quote.record", "quote.withdraw", "compare", "decision.edit", "approval.submit", "price.edit", "price.publish", "price.stop", "basis.prepare", "basis.freeze", "basis.release", "conversion.submit", "conversion.read", "command.read", "command.fence", "query"];

    private static async Task<RfqRevisionOwner> RfqSetup(Harness h, IDataProtectionProvider? protection = null,
        string evidenceMode = "SIMULATED", Guid? finance = null)
    {
        var menu = await h.Db.Sys_Menus.SingleOrDefaultAsync(m => m.MenuKey == "pur-rfq");
        if (menu == null)
        {
            menu = new() { MenuId = await h.Db.Sys_Menus.MaxAsync(m => m.MenuId) + 1, MenuKey = "pur-rfq", MenuName = "询价比价", Enable = true };
            h.Db.Sys_Menus.Add(menu);
        }
        foreach (var action in RfqActions)
        {
            if (!await h.Db.Sys_MenuActions.AnyAsync(x => x.MenuId == menu.MenuId && x.ActionCode == action))
                h.Db.Sys_MenuActions.Add(new() { MenuId = menu.MenuId, ActionCode = action, ActionName = action });
            h.Db.Sys_RoleActions.Add(new() { MenuId = menu.MenuId, RoleId = 72, ActionCode = action });
        }
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "pur-rfq", ScopeType = 5 });
        h.Db.Pub_DocSequences.Add(new() { BizKey = "RFQ", Prefix = "RFQ-", SeqLength = 12, ResetCycle = 0 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.site_access(tenant_id,subject,legal,site,evidence_mode,valid_until,finance_context)
            VALUES ({h.Tenant},{h.User},{UseLegal},'BPA',{evidenceMode},clock_timestamp()+interval '2 hours',{finance})
            """);
        return RfqOwner(h, protection ?? new EphemeralDataProtectionProvider());
    }

    private static RfqRevisionOwner RfqOwner(Harness h, IDataProtectionProvider protection)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterFields("pur-rfq", RfqRevisionOwner.PermissionFields);
        catalog.RegisterScope("pur-rfq", "询价比价", [1, 2, 3, 4, 5], 1);
        foreach (var domain in new[] { "product", "currency-policy" })
        {
            catalog.RegisterScope(domain, domain, [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(domain, []);
        }
        catalog.RegisterScope("erp-business-partner", "业务伙伴", [1, 2, 3, 4, 5], 5);
        catalog.RegisterFields("erp-business-partner", BusinessPartnerWorkspaceV1.PermissionFields);
        catalog.Seal();
        var http = new HttpContextAccessor { HttpContext = h.Http };
        var ops = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
        var finance = new ManufacturingFinanceScopeV1(h.Db, ScopeEnvironment.ToString("D"));
        var authorities = new CurrentPermissionContext(http, new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            h.Db, new PermissionAggregator(h.Db));
        var iam = new IamAdministrationV1(h.Db, authorities, protection);
        var masters = NativeMaster(h, ops);
        var financeReader = new BusinessPartnerFinanceReferenceReader(h.Db, ops, finance, masters);
        return new(h.Db, ops, http, PrOwner(h, h.Db, null, protection), UseWorkspace(h, h.Db, protection), protection, TimeProvider.System,
            financeReader, masters, new FxPublicationOwnerV1(h.Db, iam, finance))
        { Catalog = catalog.Capture };
    }

    private static byte[] RfqInput<T>(T body) => JsonSerializer.SerializeToUtf8Bytes(body, RfqCommercialWire.Json);
    private static RfqDraft Market(Harness h, params RfqRef[] attachments) =>
        new("MARKET", "BPA", h.User.ToString("D"), "模拟市场调查", null, null, [], [], attachments);
    private static JsonElement RfqJson(byte[] bytes) => JsonSerializer.Deserialize<JsonElement>(bytes);
    private static Task<RfqReply> RfqPost(RfqRevisionOwner o, string action, string path, Guid? id, object body, Guid? key = null) =>
        o.Command(action, id, RfqUri + path, "POST", key ?? Guid.NewGuid(), RfqInput(body), default);

    private static async Task RfqSource<T>(Harness h, string kind, string key, string version, string provider, T body, int generation = 1)
    {
        var bytes = RfqInput(body);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.source_versions SELECT tenant_id,legal,site,{kind},{key},{version},{generation},{bytes},{provider},evidence_mode
              FROM cp6_rfq_v1.site_access WHERE tenant_id={h.Tenant} AND subject={h.User} AND site='BPA';
            INSERT INTO cp6_rfq_v1.source_readers VALUES({h.Tenant},{UseLegal},'BPA',{kind},{key},{h.User},clock_timestamp()+interval '2 hours')
              ON CONFLICT DO NOTHING
            """);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_03_R1_draft_reference_order_preserves_the_approval_digest_but_content_change_does_not()
    {
        await using var h = await Seed();
        var owner = await RfqSetup(h);
        var a = new RfqRef("ATTACHMENT", "A", "1");
        var z = new RfqRef("ATTACHMENT", "Z", "1");
        foreach (var attachment in new[] { a, z })
            await RfqSource(h, attachment.Owner, attachment.Id, attachment.Version, "EVIDENCE", new { name = attachment.Id });
        var resource = RfqResource(await RfqPost(owner, "create", "rfqs", null, Market(h, a, z)));
        var before = UseElement(await owner.Detail(resource.Id, "RFQ_REVISION", default));
        var path = RfqUri + $"rfq-revisions/{resource.Id:D}";

        async Task<JsonElement> Edit(JsonElement previous, params RfqRef[] attachments)
        {
            var key = Guid.NewGuid();
            var raw = RfqInput(new { expectedVersion = previous.GetProperty("version").GetString(), attachmentRefs = attachments });
            var reply = await owner.Command("draft.edit", resource.Id, path, "PATCH", key, raw, default);
            Assert.Equal(reply.Body, (await owner.Original(key, default)).Body);
            return UseElement(await owner.Detail(resource.Id, "RFQ_REVISION", default));
        }

        var reordered = await Edit(before, z, a);
        Assert.Equal(before.GetProperty("data").GetRawText(), reordered.GetProperty("data").GetRawText());
        Assert.Equal(before.GetProperty("contentHash").GetString(), reordered.GetProperty("contentHash").GetString());
        Assert.NotEqual(before.GetProperty("version").GetString(), reordered.GetProperty("version").GetString());
        var changed = await Edit(reordered, z);
        Assert.NotEqual(before.GetProperty("contentHash").GetString(), changed.GetProperty("contentHash").GetString());

        var successor = RfqResource(await RfqPost(owner, "revision.create", $"rfqs/{before.GetProperty("rfqId").GetGuid():D}/revisions",
            before.GetProperty("rfqId").GetGuid(),
            new RfqNewRevision(resource.Id.ToString("D"), changed.GetProperty("version").GetString()!, "验证后继保留原件")));
        var inherited = UseElement(await owner.Detail(successor.Id, "RFQ_REVISION", default));
        Assert.Equal(changed.GetProperty("contentHash").GetString(), inherited.GetProperty("contentHash").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_03_current_source_read_controls_detail_and_exact_command_recovery()
    {
        await using var h = await Seed();
        var owner = await RfqSetup(h);
        var doc = new RfqRef("FILE", "模拟商业凭据", "01");
        await RfqSource(h, doc.Owner, doc.Id, doc.Version, "EVIDENCE", new { purpose = "询价" });
        var key = Guid.NewGuid();
        var raw = RfqInput(Market(h, doc));
        var stored = await owner.Command("create", null, RfqUri + "rfqs", "POST", key, raw, default);
        var id = RfqJson(stored.Body).GetProperty("resource").GetProperty("id").GetGuid();
        var policy = new RfqRef("RULE", "模拟读取策略", "1");
        await RfqSource(h, policy.Owner, policy.Id, policy.Version, "EVIDENCE", new { purpose = "读取证明" });
        await RfqApproveFact(h, owner, id, "RFQ_REVISION", "RFQ_ISSUE", policy);
        var approval = new RfqRef("APPROVAL", "RFQ_ISSUE/" + id.ToString("D"), "1");
        var otherKey = Guid.NewGuid();
        var indirect = await owner.Command("create", null, RfqUri + "rfqs", "POST", otherKey, RfqInput(Market(h, approval)), default);
        var controller = new RfqRevisionController(owner);
        async Task<ContentResult> Original(Guid k) => Assert.IsType<ContentResult>(await controller.Original(k.ToString("D"), default));
        var missing = await Original(Guid.NewGuid());
        Assert.Equal(404, missing.StatusCode);
        Assert.Equal(stored.Body, (await owner.Original(key, default)).Body);
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.Command("create", null, RfqUri + "rfqs", "POST",
            key, [32, .. raw], default));
        Assert.Equal("RFQ_COMMAND_CONTENT_CONFLICT", conflict.Message);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_rfq_v1.source_readers SET valid_until=clock_timestamp()-interval '1 second'
            WHERE tenant_id={h.Tenant} AND kind={doc.Owner} AND source_key={doc.Id}
            """);
        var hiddenProof = Assert.IsType<ContentResult>(await controller.Source("BPA", approval.Owner, approval.Id, approval.Version, default));
        Assert.Equal(missing.Content, hiddenProof.Content);
        Assert.Equal(missing.Content, (await Original(otherKey)).Content);
        var denied = await Original(key);
        Assert.Equal((missing.StatusCode, missing.Content), (denied.StatusCode, denied.Content));
        foreach (var probe in new[] { ("不可读", key), ("未命中", Guid.NewGuid()) })
        {
            var start = System.Diagnostics.Stopwatch.StartNew();
            var reply = await Original(probe.Item2);
            Assert.Equal((missing.StatusCode, missing.Content), (reply.StatusCode, reply.Content));
            Console.WriteLine($"404 {probe.Item1} {start.ElapsedMilliseconds} 毫秒");
            Assert.True(start.ElapsedMilliseconds >= 230);
        }
        Assert.Equal(missing.Content, Assert.IsType<ContentResult>(await controller.Revision(id.ToString("D"), default)).Content);
        Assert.Equal(missing.Content, Assert.IsType<ContentResult>(await controller.Source("BPA", doc.Owner, doc.Id, doc.Version, default)).Content);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_rfq_v1.source_readers SET valid_until=clock_timestamp()+interval '1 hour'
            WHERE tenant_id={h.Tenant} AND kind={doc.Owner} AND source_key={doc.Id}
            """);
        Assert.Equal(stored.Body, (await owner.Original(key, default)).Body);
        Assert.Equal(indirect.Body, (await owner.Original(otherKey, default)).Body);
        _ = await owner.SourceDetail("BPA", approval.Owner, approval.Id, approval.Version, default);
        var field = new CP6.Entity.DomainModels.Sys.Sys_RoleFieldPerm { RoleId = 72, ResourceKey = "pur-rfq", FieldName = "Result", Access = 3 };
        h.Db.Sys_RoleFieldPerms.Add(field);
        await h.Db.SaveChangesAsync();
        Assert.Equal(missing.Content, (await Original(key)).Content);
        Assert.Equal(missing.Content, (await Original(Guid.NewGuid())).Content);
        h.Db.Sys_RoleFieldPerms.Remove(field);
        await h.Db.SaveChangesAsync();
        Assert.Equal(stored.Body, (await owner.Original(key, default)).Body);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_rfq_v1.site_access SET valid_until=clock_timestamp()-interval '1 second'
              WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        Assert.Equal(missing.Content, (await Original(key)).Content);
        Assert.Equal(missing.Content, (await Original(Guid.NewGuid())).Content);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => RfqPost(owner, "create", "rfqs", null, Market(h)))).Status);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_rfq_v1.site_access SET valid_until=clock_timestamp()+interval '1 hour'
              WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        Assert.Equal(stored.Body, (await owner.Original(key, default)).Body);
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "pur-rfq");
        await h.Db.Sys_RoleActions.Where(x => x.RoleId == 72 && x.MenuId == menu.MenuId && x.ActionCode == "create").ExecuteDeleteAsync();
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => RfqPost(owner, "create", "rfqs", null, Market(h)))).Status);
        Assert.Equal(stored.Body, (await owner.Original(key, default)).Body);
        await h.Db.Sys_RoleActions.Where(x => x.RoleId == 72 && x.MenuId == menu.MenuId && x.ActionCode == "command.read").ExecuteDeleteAsync();
        Assert.Equal(missing.Content, (await Original(key)).Content);
        Assert.Equal(missing.Content, (await Original(Guid.NewGuid())).Content);
        h.Db.Sys_RoleActions.Add(new() { RoleId = 72, MenuId = menu.MenuId, ActionCode = "command.read" });
        await h.Db.SaveChangesAsync();
        Assert.Equal(stored.Body, (await owner.Original(key, default)).Body);
        await using var foreign = await Seed();
        var other = await RfqSetup(foreign);
        var hidden = await new RfqRevisionController(other).Original(key.ToString("D"), default);
        Assert.Equal(missing.Content, Assert.IsType<ContentResult>(hidden).Content);
        Assert.Equal("RFQ_NOT_FOUND", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => RfqPost(other, "revision.create",
            "rfqs/" + id + "/revisions", id, new RfqNewRevision(id.ToString("D"), "invalid", "模拟跨租户")))).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_03_fence_contends_with_the_original_command_and_permanently_closes_only_a_local_no_effect()
    {
        await using var h = await Seed();
        var owner = await RfqSetup(h);
        var original = Guid.NewGuid(); var fence = Guid.NewGuid();
        var raw = RfqInput(Market(h));
        byte[] Request(string path) => RfqInput(new
        {
            originalMethod = "POST",
            originalPath = path,
            originalRequestHash = RfqCommercialWire.Hash(RfqCommercialWire.CommandInput("POST", path, raw))
        });
        var request = Request(RfqUri + "rfqs");
        await using var peer = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
        await using (var tx = await peer.Database.BeginTransactionAsync())
        {
            await peer.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"cp6-rfq/{h.Tenant:D}/command/{original:D}"},0))");
            Assert.Equal("RFQ_COMMAND_BUSY", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.Fence(original, fence, request, default))).Message);
            await tx.RollbackAsync();
        }
        var receipt = await owner.Fence(original, fence, request, default);
        Assert.Equal("CANCELLED_NO_EFFECT", RfqJson(receipt.Body).GetProperty("outcome").GetString());
        Assert.Equal(receipt.Body, (await owner.Fence(original, fence, request, default)).Body);
        Assert.Equal(receipt.Body, (await owner.Original(original, default)).Body);
        Assert.Equal(410, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.Command("create", null, RfqUri + "rfqs",
            "POST", original, raw, default))).Status);
        var saved = Guid.NewGuid();
        await owner.Command("create", null, RfqUri + "rfqs", "POST", saved, raw, default);
        Assert.Equal("RFQ_COMMAND_ALREADY_OBSERVED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.Fence(saved,
            Guid.NewGuid(), request, default))).Message);
        Assert.Equal("RFQ_FENCE_LOCAL_ONLY", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.Fence(Guid.NewGuid(),
            Guid.NewGuid(), Request(RfqUri + "groups/" + Guid.NewGuid().ToString("D") + "/submit"), default))).Message);
        Assert.Equal(1, await h.Db.Pub_DocSequences.Where(s => s.BizKey == "RFQ").Select(s => s.CurrentValue).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_03_R1_fence_checks_readability_before_conflict_and_replays_without_write_actions()
    {
        await using var h = await Seed();
        var owner = await RfqSetup(h);
        var source = new RfqRef("ATTACHMENT", "封闭原件", "1");
        await RfqSource(h, source.Owner, source.Id, source.Version, "EVIDENCE", new { purpose = "模拟封闭读权" });
        var createKey = Guid.NewGuid();
        var draft = RfqResource(await RfqPost(owner, "create", "rfqs", null, Market(h, source), createKey));
        var original = Guid.NewGuid();
        var fenceKey = Guid.NewGuid();
        var originalPath = RfqUri + $"rfq-revisions/{draft.Id:D}";
        var originalRaw = RfqInput(new { expectedVersion = draft.Version, title = "模拟迟到补充" });
        var body = RfqInput(new
        {
            originalMethod = "PATCH",
            originalPath,
            originalRequestHash = RfqCommercialWire.Hash(RfqCommercialWire.CommandInput("PATCH", originalPath, originalRaw))
        });
        var receipt = await owner.Fence(original, fenceKey, body, default);

        async Task<IActionResult> SendFence(Guid target, Guid key, byte[] payload)
        {
            var http = new DefaultHttpContext();
            http.Request.Headers["Idempotency-Key"] = key.ToString("D");
            await using var stream = new MemoryStream(payload);
            http.Request.Body = stream;
            return await new RfqRevisionController(owner) { ControllerContext = new() { HttpContext = http } }
                .Fence(target.ToString("D"), default);
        }

        Task<int> ChangeSourceRead(bool readable) => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_rfq_v1.source_readers SET valid_until=clock_timestamp()+{(readable ? 3600 : -1)}*interval '1 second'
            WHERE tenant_id={h.Tenant} AND kind={source.Owner} AND source_key={source.Id}
            """);
        static (int?, string?, byte[]) AsBytes(IActionResult response)
        {
            var result = Assert.IsType<ContentResult>(response);
            return (result.StatusCode, result.ContentType, Encoding.UTF8.GetBytes(result.Content!));
        }

        await ChangeSourceRead(false);
        var absent = AsBytes(await SendFence(Guid.NewGuid(), Guid.NewGuid(), body));
        Assert.Equal(404, absent.Item1);
        foreach (var (target, key) in new[] { (Guid.NewGuid(), fenceKey), (Guid.NewGuid(), original), (Guid.NewGuid(), createKey), (original, fenceKey) })
        {
            var hidden = AsBytes(await SendFence(target, key, body));
            Assert.Equal((absent.Item1, absent.Item2), (hidden.Item1, hidden.Item2));
            Assert.Equal(absent.Item3, hidden.Item3);
        }

        await ChangeSourceRead(true);
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "pur-rfq");
        await h.Db.Sys_RoleActions.Where(x => x.RoleId == 72 && x.MenuId == menu.MenuId &&
            (x.ActionCode == "command.fence" || x.ActionCode == "draft.edit")).ExecuteDeleteAsync();
        Assert.Equal(receipt.Body, (await owner.Original(original, default)).Body);
        Assert.Equal(receipt.Body, (await owner.Original(fenceKey, default)).Body);
        Assert.Equal(receipt.Body, AsBytes(await SendFence(original, fenceKey, body)).Item3);
        foreach (var (target, key, bytes) in new[]
        {
            (original, fenceKey, new byte[] { 32 }.Concat(body).ToArray()),
            (Guid.NewGuid(), fenceKey, body), (Guid.NewGuid(), createKey, body)
        })
        {
            var conflict = Assert.IsType<JsonResult>(await SendFence(target, key, bytes));
            Assert.Equal(409, conflict.StatusCode);
            Assert.Equal("RFQ_COMMAND_CONTENT_CONFLICT", UseElement(conflict.Value!).GetProperty("code").GetString());
        }
        var denied = AsBytes(await SendFence(Guid.NewGuid(), Guid.NewGuid(), body));
        Assert.Equal(404, denied.Item1);
        Assert.Equal(absent.Item3, denied.Item3);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_03_actual_HTTP_uses_current_login_shared_numbering_and_preserves_the_original_bytes()
    {
        await using var h = await Seed();
        await RfqSetup(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var key = Guid.NewGuid();
        var raw = " " + Encoding.UTF8.GetString(RfqInput(Market(h))) + "\n";
        async Task<(HttpStatusCode Status, byte[] Body)> Send(HttpMethod method, string route, string? data = null)
        {
            using var request = OperationsRequest(cookies, method, "api/pur/rfq/v1/" + route);
            if (data != null)
            {
                request.Headers.TryAddWithoutValidation("Idempotency-Key", key.ToString("D"));
                request.Content = new StringContent(data, Encoding.UTF8, "application/json");
            }
            using var reply = await host.Send(request);
            return (reply.StatusCode, await reply.Content.ReadAsByteArrayAsync());
        }
        var saved = await Send(HttpMethod.Post, "rfqs", raw);
        Assert.True(saved.Status == HttpStatusCode.Created, Encoding.UTF8.GetString(saved.Body));
        var id = RfqJson(saved.Body).GetProperty("resource").GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "rfq-revisions/" + id)).Status);
        Assert.Equal(saved.Body, (await Send(HttpMethod.Get, "commands/" + key.ToString("D"))).Body);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post, "rfqs", raw.Trim())).Status);
        using var parsed = JsonDocument.Parse(raw);
        var reordered = JsonSerializer.Serialize(parsed.RootElement.EnumerateObject().Reverse().ToDictionary(x => x.Name, x => x.Value));
        Assert.Equal(HttpStatusCode.Conflict, (await Send(HttpMethod.Post, "rfqs", reordered)).Status);
        Assert.Equal(saved.Body, (await Send(HttpMethod.Get, "commands/" + key.ToString("D"))).Body);
        Assert.Equal(1, await h.Db.Pub_DocSequences.Where(s => s.BizKey == "RFQ").Select(s => s.CurrentValue).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_03_parallel_same_command_creates_one_revision_and_returns_the_same_bytes()
    {
        await using var h = await Seed();
        var protection = new EphemeralDataProtectionProvider();
        var owner = await RfqSetup(h, protection);
        await using var other = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
        var peer = RfqOwner(h with { Db = other }, protection);
        var key = Guid.NewGuid();
        var input = Market(h);
        var results = await Task.WhenAll(RfqPost(owner, "create", "rfqs", null, input, key), RfqPost(peer, "create", "rfqs", null, input, key));
        Assert.Equal(results[0].Body, results[1].Body);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_rfq_v1.records WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_03_serialization_retry_uses_original_key_and_draft_revision_allocates_once()
    {
        var conflict = new PrCommitConflict();
        await using var h = await Seed(conflict);
        var owner = await RfqSetup(h);
        var key = Guid.NewGuid();
        conflict.Remaining = 1;
        var result = await RfqPost(owner, "create", "rfqs", null, Market(h), key);
        Assert.Equal(1, conflict.Hits);
        Assert.Equal(result.Body, (await owner.Original(key, default)).Body);
        Assert.Equal(1, await h.Db.Pub_DocSequences.Where(s => s.BizKey == "RFQ").Select(s => s.CurrentValue).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_03_raw_http_bytes_and_lost_commit_acknowledgement_recover_one_result()
    {
        var fault = new PrLostAcknowledgment();
        await using var h = await Seed(fault);
        var owner = await RfqSetup(h);
        var controller = new RfqRevisionController(owner) { ControllerContext = new() { HttpContext = h.Http } };
        var key = Guid.NewGuid();
        h.Http.Request.Headers["Idempotency-Key"] = key.ToString("D");
        var raw = RfqInput(Market(h));
        h.Http.Request.Body = new MemoryStream([32, .. raw, 10]);
        fault.Armed = true;
        var unknown = Assert.IsType<JsonResult>(await controller.Create(default));
        Assert.Equal(503, unknown.StatusCode);
        Assert.Contains("RFQ_OUTCOME_UNKNOWN", JsonSerializer.Serialize(unknown.Value));
        var original = Assert.IsType<ContentResult>(await controller.Original(key.ToString("D"), default));
        Assert.Equal(201, original.StatusCode);
        h.Http.Request.Body = new MemoryStream([32, .. raw, 10]);
        Assert.Equal(original.Content, Assert.IsType<ContentResult>(await controller.Create(default)).Content);
        h.Http.Request.Body = new MemoryStream(raw);
        Assert.Equal(409, Assert.IsType<JsonResult>(await controller.Create(default)).StatusCode);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM cp6_rfq_v1.rfqs WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }
}
