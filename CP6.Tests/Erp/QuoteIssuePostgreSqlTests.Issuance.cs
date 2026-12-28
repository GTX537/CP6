using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static QuoteIssueInputV1 IssueInput(QuotePreviewV1 plan) =>
        new(plan.PlanId, plan.Request.Template, plan.Sha256, plan.ByteLength);

    private static async Task<QuotePreviewV1> PreviewForIssue(Harness h, DirectQuote f, TemplateFixture templates)
    {
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "document.read");
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "audit.read");
        return await Generate(f, templates, Guid.NewGuid(), await Templates(f, templates));
    }

    private static async Task<QuoteIssuedV1> IssueDocument(DirectQuote f, TemplateFixture templates,
        QuotePreviewV1 plan, Guid key)
    {
        var controller = DocumentController(f.Quote, key, plan.ControlTag, templates);
        var response = await controller.Issue(f.Quote.Root, 1, IssueInput(plan), default);
        Assert.True(response is OkObjectResult, JsonSerializer.Serialize((response as ObjectResult)?.Value));
        return DocumentData<QuoteIssuedV1>(response, controller);
    }

    private static async Task AssertDraft(Harness h, int events = 0)
    {
        Assert.Equal(0, await UseReceiptCount(h));
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT NOT EXISTS(SELECT FROM cp6_quote_v1.issued_documents WHERE tenant_id={h.Tenant})
               AND NOT EXISTS(SELECT FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant} AND status<>'DRAFT')
               AND NOT EXISTS(SELECT FROM cp6_quote_v1.document_plans WHERE tenant_id={h.Tenant} AND state='REFERENCED')
               AND (SELECT count(*) FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant})={events} AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Manual_issue_retries_atomically_recovers_after_lost_commit_and_downloads_original()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var source = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, source);
        var q = f.Quote;
        var key = Guid.NewGuid();
        var c = DocumentController(q, key, plan.ControlTag, source);
        var input = IssueInput(plan);
        var check = DocumentData<QuoteIssueCheckV1>(await c.CheckIssue(q.Root, 1, input, default), c);
        Assert.Equal("NOT_OBSERVED", check.Knowledge);
        Assert.Equal(input, check.Attempt!.Request);
        await AssertDraft(h);
        var bytes = await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_quote_v1.document_plans WHERE plan_id={plan.PlanId}
            """).SingleAsync();
        await ParseQuotation(bytes, f.Seal.State.Version!.Content);
        var missing = Assert.IsType<ObjectResult>(await c.Document(q.Root, plan.PlanId, default));
        Assert.Equal(404, missing.StatusCode);
        var absent = Assert.IsType<ObjectResult>(await c.Document(q.Root, Guid.NewGuid(), default));
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(missing.Value), JsonSerializer.SerializeToUtf8Bytes(absent.Value));
        probe.Armed = true;
        var lost = Assert.IsType<ObjectResult>(await c.Issue(q.Root, 1, input, default));
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN", JsonSerializer.Serialize(lost.Value));
        Assert.Equal(2, probe.Attempts);
        var issued = DocumentData<QuoteIssuedV1>(await c.Recover(key, default), c);
        Assert.Equal(issued, await IssueDocument(f, source, plan, key));
        Assert.Equal(issued, DocumentData<QuoteIssueCheckV1>(await c.CheckIssue(q.Root, 1, input, default), c).Result);
        Assert.Equal("ISSUED", issued.Status);
        Assert.Equal(input, issued.Request);
        Assert.NotEqual(plan.PlanId, issued.DocumentId);
        Assert.Equal(1, await UseReceiptCount(h));
        Assert.Equal(409, Assert.IsType<ObjectResult>(await c.Issue(q.Root, 1, input with { ByteLength = 9 }, default)).StatusCode);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_quote_v1.issued_documents d JOIN cp6_quote_v1.controls c
              USING(tenant_id,quote_id,version_no,revision) JOIN cp6_quote_v1.document_plans p USING(tenant_id,plan_id)
              WHERE d.tenant_id={h.Tenant} AND c.status='ISSUED' AND p.state='REFERENCED'
              AND NOT EXISTS(SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant})
            """).SingleAsync());
        Assert.Single(DocumentData<QuotePublicDocumentV1[]>(await c.History(q.Root, new(1), default), c));
        if (Environment.GetEnvironmentVariable("WP0441_ARTIFACTS") is { } folder)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "serialized-issue.json"),
                JsonSerializer.Serialize(new { plan, issued, tag = f.Seal.ETag }, JsonSerializerOptions.Web));
            await File.WriteAllBytesAsync(Path.Combine(folder, "issued.pdf"), bytes);
        }
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode != "query" &&
            a.ActionCode != "document.read").ExecuteDeleteAsync();
        var access = DocumentData<QuoteDownloadAccessV1>(await c.Document(q.Root, issued.DocumentId, default), c);
        var body = JsonSerializer.Serialize(access.Document, JsonSerializerOptions.Web);
        foreach (var field in new[] { "digest", "versionDigest", "cost", "notes", "actorId", "reason", "useKey" })
            Assert.DoesNotContain(field, body, StringComparison.OrdinalIgnoreCase);
        var file = Assert.IsType<FileContentResult>(await c.Download(q.Root, issued.DocumentId, new(access.Ticket), default));
        Assert.Equal(bytes, file.FileContents);
        Assert.Equal("application/pdf", file.ContentType);
        Assert.Equal(404, Assert.IsType<ObjectResult>(await c.Download(q.Root, plan.PlanId, new(access.Ticket), default)).StatusCode);
        Assert.Equal(404, Assert.IsType<ObjectResult>(await c.Download(q.Root, issued.DocumentId, new("invalid"), default)).StatusCode);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.issued_documents SET payload=set_byte(payload,0,1) WHERE document_id={issued.DocumentId}
            """);
        Assert.Contains("UNAVAILABLE", JsonSerializer.Serialize(Assert.IsType<ObjectResult>(
            await c.Download(q.Root, issued.DocumentId, new(access.Ticket), default)).Value));
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "document.read").ExecuteDeleteAsync();
        foreach (var response in new[] { await c.Document(q.Root, issued.DocumentId, default),
            await c.Download(q.Root, issued.DocumentId, new(access.Ticket), default), await c.Recover(key, default) })
        {
            var denied = Assert.IsType<ObjectResult>(response);
            Assert.Equal(404, denied.StatusCode);
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(absent.Value), JsonSerializer.SerializeToUtf8Bytes(denied.Value));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Issue_collision_preserves_refusal_and_rolls_back_before_registration()
    {
        await using var h = await Seed();
        var sealKey = Guid.NewGuid();
        async Task<QuoteReceiptV1> Seal(DemoQuote quote, QuoteReceiptV1 approved)
        {
            await quote.Owner.WriteOfferAsync(sealKey, approved.ETag, SealRequest(approved));
            return await quote.Owner.ReadAsync(quote.Root);
        }
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: Seal);
        var q = f.Quote;
        var source = new TemplateFixture();
        var prior = await PreviewForIssue(h, f, source);
        var plan = await Generate(f, source, Guid.NewGuid(), await Templates(f, source));
        var key = prior.CommandKey;
        var input = IssueInput(plan);
        async Task<byte[]> Reject(Guid id, QuoteIssueInputV1 request, int status, string code)
        {
            var c = DocumentController(q, id, plan.ControlTag, source);
            var result = Assert.IsType<ObjectResult>(await c.Issue(q.Root, 1, request, default));
            Assert.Equal(status, result.StatusCode);
            Assert.Equal("no-store", c.Response.Headers.CacheControl.ToString());
            var bytes = JsonSerializer.SerializeToUtf8Bytes(result.Value);
            Assert.Contains(code, System.Text.Encoding.UTF8.GetString(bytes));
            return bytes;
        }
        await Reject(sealKey, input, 409, "COMMAND_KEY_REUSED");
        await Reject(key, input, 409, "COMMAND_KEY_REUSED");
        // 只改变前序预览的占号和可见范围，签发目标始终是当前环境的末计划。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.document_plans SET environment_id={Guid.NewGuid()}, command_key={Guid.NewGuid()}
            WHERE plan_id={prior.PlanId}
            """);
        var changed = input with { ByteLength = input.ByteLength + 1 };
        var empty = await Reject(key, changed, 409, "QUOTE_PREVIEW_CHANGED");
        Assert.True(JsonDocument.Parse(empty).RootElement.GetProperty("noEffectProven").GetBoolean());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.document_plans SET command_key={key} WHERE plan_id={prior.PlanId}
            """);
        Assert.Equal(empty, await Reject(key, changed, 409, "QUOTE_PREVIEW_CHANGED"));
        var check = DocumentController(q, key, plan.ControlTag, source);
        Assert.Equal("NOT_OBSERVED", DocumentData<QuoteIssueCheckV1>(
            await check.CheckIssue(q.Root, 1, input, default), check).Knowledge);
        await Reject(key, input, 404, "RESOURCE_NOT_FOUND");
        await AssertDraft(h);
        var issued = await IssueDocument(f, source, plan, Guid.NewGuid());
        var save = new QuoteOfferRequestV1("SAVE", q.Root, "核对签发编号", q.Body, "invalid");
        await AssertOfferRejection(q, issued.CommandKey, f.Seal.ETag, save, "COMMAND_KEY_REUSED", 409, false);
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "document.read")
            .ExecuteDeleteAsync() > 0);
        await AssertOfferRejection(q, issued.CommandKey, f.Seal.ETag, save, "QUOTE_CONTEXT_STALE", 412);
        await AssertOfferCheck(q, issued.CommandKey, f.Seal.ETag, save, "QUOTE_CONTEXT_STALE");
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Issue_checks_bound_control_latest_template_bytes_and_real_registration()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var source = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, source);
        async Task Reject(QuotePreviewV1 p, string code, string? tag = null)
        {
            var c = DocumentController(f.Quote, Guid.NewGuid(), tag ?? p.ControlTag, source);
            var result = Assert.IsType<ObjectResult>(await c.Issue(f.Quote.Root, 1, IssueInput(p), default));
            Assert.Contains(code, JsonSerializer.Serialize(result.Value));
            await AssertDraft(h);
        }
        await Reject(plan, "QUOTE_STALE", plan.ControlTag.Replace(f.Quote.Root.ToString("D"), Guid.NewGuid().ToString("D")));
        await Reject(plan, "QUOTE_COMMAND_INVALID", "W/" + plan.ControlTag);
        await Reject(plan, "QUOTE_COMMAND_INVALID", plan.ControlTag + "," + plan.ControlTag);
        await Reject(plan with { PlanId = Guid.NewGuid() }, "RESOURCE_NOT_FOUND");
        await Reject(plan with { ByteLength = 11 }, "QUOTE_PREVIEW_CHANGED");
        var next = await Generate(f, source, Guid.NewGuid(), await Templates(f, source));
        await Reject(plan, "QUOTE_PREVIEW_CHANGED");
        source.Withdrawn = true;
        await Reject(next, "QUOTE_TEMPLATE_CHANGED");
        source.Withdrawn = false;
        probe.Omit = "cp6_quote_v1.issued_documents";
        await Reject(next, "DOCUMENT_NOT_REGISTERED");
        probe.Omit = null;
        probe.FinalClock = next.ExpiresAt;
        await Reject(next, "QUOTE_PREVIEW_EXPIRED");
        probe.FinalClock = null;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.document_plans SET payload=set_byte(payload,0,1) WHERE plan_id={next.PlanId}
            """);
        await Reject(next, "QUOTE_PREVIEW_CORRUPT");
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Ordinary_member_issues_then_loses_access_after_group_revoke()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var source = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, source);
        var group = "issuer_" + Guid.NewGuid().ToString("N");
        var member = "operator_" + Guid.NewGuid().ToString("N");
        var grants = QuoteGroupGrants(group, member) + $"""
            GRANT UPDATE(state,payload) ON cp6_quote_v1.document_plans TO {group};
            GRANT INSERT ON main_bp.use_receipts TO {group};
            """;
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        await using var business = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await business.Database.OpenConnectionAsync();
        var change = $"SET ROLE {member}";
        await business.Database.ExecuteSqlRawAsync(change);
        try
        {
            var restricted = f with { Quote = f.Quote with { Owner = DirectOwner(h with { Db = business }, f) } };
            var issued = await IssueDocument(restricted, source, plan, Guid.NewGuid());
            Assert.Equal("ISSUED", issued.Status);
            Assert.Equal(1, await UseReceiptCount(h));
            var revoke = $"REVOKE {group} FROM {member}";
            await h.Db.Database.ExecuteSqlRawAsync(revoke);
            Assert.False(await business.Database.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,'cp6_quote_v1','USAGE') AS "Value"
                """).SingleAsync());
        }
        finally { await business.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Real_intake_issues_second_event_replays_bytes_and_checks_directory_gap()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        var templates = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, templates);
        var key = Guid.NewGuid();
        var c = DocumentController(f.Quote, key, plan.ControlTag, templates);
        // 隔离库中使目录在最后登记时拒绝，随后仅恢复该租户的允许条件。
        var inject = $"""
            CREATE FUNCTION erp_integration.q41_issue_refuse() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF EXISTS(SELECT FROM cp6_quote_v1.issued_documents WHERE tenant_id=NEW.tenant_id)
              THEN RAISE EXCEPTION '拒绝登记' USING ERRCODE='23514'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER q41_issue_refuse BEFORE INSERT ON erp_integration.ic_result_v1
            FOR EACH ROW WHEN (NEW.contract='OPP-QUOTE/1' AND NEW.tenant_id='{h.Tenant:D}'::uuid)
            EXECUTE FUNCTION erp_integration.q41_issue_refuse()
            """;
        await h.Db.Database.ExecuteSqlRawAsync(inject);
        var rejected = Assert.IsType<ObjectResult>(await c.Issue(f.Quote.Root, 1, IssueInput(plan), default));
        Assert.Equal(503, rejected.StatusCode);
        await AssertDraft(h, 1);
        await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE erp_integration.ic_result_v1 DISABLE TRIGGER q41_issue_refuse");
        var issued = await IssueDocument(f, templates, plan, key);
        Assert.Equal(issued, DocumentData<QuoteIssuedV1>(await c.Recover(key, default), c));
        Assert.Equal(1, await UseReceiptCount(h));
        var query = new IcOriginalQueryV1("HO-ORIGINAL-QUERY/1", h.Tenant, "MAIN_INTAKE", DirectLegal,
            new("COMMERCIAL", source.Handoff, source.Source.RequestVersion, source.Source.IntentDigest), null, 100);
        var page = await source.Service.OriginalsAsync(source.Caller, query);
        var entries = page.Results.Where(x => x.Contract == CommercialOriginalV1.Quote).ToArray();
        Assert.Equal(new[] { "1", "2" }, entries.Select(x => x.Ordinal));
        var wire = CommercialOriginalV1.Capture(source.FrozenRoute!, entries[1].BodyHash, Convert.FromBase64String(entries[1].OriginalBodyBase64));
        var stream = new IcStreamIdentityV1(source.FrozenRoute!.Producer, CommercialOriginalV1.Quote, source.FrozenRoute.Epoch);
        var minimum = new IcMinimumV1(stream, f.Quote.Root.ToString("D"), "2", wire.Coordinates.BusinessDigest);
        var chain = await source.Service.QuoteChainAsync(source.Caller, query, minimum, default);
        Assert.Equal(entries.Select(x => x.BodyHash), chain.Select(x => x.BodyHash));
        using var first = JsonDocument.Parse(Convert.FromBase64String(chain[0].OriginalBodyBase64));
        using var second = JsonDocument.Parse(wire.OriginalBytes());
        var body = second.RootElement;
        Assert.Equal("ISSUED", body.GetProperty("quoteStatus").GetString());
        Assert.Equal("DRAFT", first.RootElement.GetProperty("quoteStatus").GetString());
        foreach (var name in new[] { "quoteVersion", "net", "supersedesQuoteVersion", "validUntil" })
            Assert.True(JsonElement.DeepEquals(first.RootElement.GetProperty(name), body.GetProperty(name)));
        foreach (var name in new[] { "tax", "gross" }) Assert.Equal(JsonValueKind.Null, body.GetProperty(name).ValueKind);
        var publisher = new QuoteResultPublisherV1(h.Db, new(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection));
        async Task<QuoteResultPublisherV1.Entry> Deliver(bool ack)
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var delivery = Assert.IsType<QuoteResultPublisherV1.Delivery>(await publisher.Lease(default));
            await publisher.Complete(delivery, ack, default);
            await tx.CommitAsync();
            return delivery.Original;
        }
        Assert.Equal(1, (await Deliver(true)).Ordinal);
        var attempt = await Deliver(false);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.deliveries SET due_at=clock_timestamp() WHERE tenant_id={h.Tenant}
            """);
        Assert.Equal(wire.OriginalBytes(), attempt.Body);
        Assert.Equal(Digest(attempt), Digest(await Deliver(true)));
        // 消费方要求第三序，权威目录只有两序。保持真实原件与不可变约束，不能拿第二序补缺。
        var gap = minimum with { Ordinal = "3", BusinessDigest = new string('b', 64) };
        Assert.Equal("INCOMPLETE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            source.Service.QuoteChainAsync(source.Caller, query, gap, default))).Code);
        Assert.Equal(2, (await source.Service.QuoteChainAsync(source.Caller, query, minimum, default)).Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Claim_and_source_revocation_never_leave_partial_issue()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        var templates = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, templates);
        var c = DocumentController(f.Quote, Guid.NewGuid(), plan.ControlTag, templates);
        f.Quote.Host.Enabled = false;
        var hidden = Assert.IsType<ObjectResult>(await c.Issue(f.Quote.Root, 1, IssueInput(plan), default));
        Assert.Equal(404, hidden.StatusCode);
        Assert.Equal("no-store", c.Response.Headers.CacheControl.ToString());
        f.Quote.Host.Enabled = true;
        foreach (var response in new[] { await c.Issue(Guid.NewGuid(), 1, IssueInput(plan), default),
            await c.Issue(f.Quote.Root, 7, IssueInput(plan), default),
            await c.Issue(f.Quote.Root, 1, IssueInput(plan) with { PlanId = Guid.NewGuid() }, default) })
        {
            var absent = Assert.IsType<ObjectResult>(response);
            Assert.Equal(404, absent.StatusCode);
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(hidden.Value), JsonSerializer.SerializeToUtf8Bytes(absent.Value));
        }
        await AssertDraft(h, 1);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM cp6_quote_v1.claims WHERE tenant_id={h.Tenant} AND quote_id={f.Quote.Root}
            """);
        Assert.Contains("SOURCE_OFFER_CLAIM_REQUIRED", JsonSerializer.Serialize(Assert.IsType<ObjectResult>(
            await c.Issue(f.Quote.Root, 1, IssueInput(plan), default)).Value));
        await AssertDraft(h, 1);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Estimate_and_engineering_withdrawal_block_issue()
    {
        foreach (var estimate in new[] { true, false })
        {
            await using var h = await Seed();
            var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
            var templates = new TemplateFixture();
            var plan = await PreviewForIssue(h, f, templates);
            var c = DocumentController(f.Quote, Guid.NewGuid(), plan.ControlTag, templates);
            if (estimate)
            {
                var target = Assert.Single(f.Seal.State.Version!.Usages).Version;
                await f.Estimate.Estimate.WithdrawAsync(target.EstimateId, target.VersionNo, Guid.NewGuid(),
                    EstimateVersionRulesV2.Tag(target, 1), new(target, 1, "WITHDRAW", "停止新采用"));
            }
            else await RealEngineering(h, f.Quote.Clock).SubmitAsync(new(Guid.NewGuid(), f.Quote.Technical.Finding,
                "撤回工程裁定", Withdraw: true));
            var denied = Assert.IsType<ObjectResult>(await c.Issue(f.Quote.Root, 1, IssueInput(plan), default));
            Assert.InRange(denied.StatusCode!.Value, 400, 499);
            await AssertDraft(h);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Two_operators_compete_for_one_effect_and_one_immutable_document()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var source = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, source);
        var colleague = new CP6.Entity.DomainModels.Sys.Sys_User { UserName = "quote-issuer", RoleId = 72 };
        h.Db.Sys_Users.Add(colleague);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        f.Quote.Host.AdditionalOperator = colleague.Id;
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var actor = DecisionActor(h with { Db = other }, colleague.Id);
        var second = f with { Quote = f.Quote with { Owner = DirectOwner(actor, f) } };
        var secondPlan = await Generate(second, source, Guid.NewGuid(), await Templates(second, source));
        var a = DocumentController(f.Quote, Guid.NewGuid(), plan.ControlTag, source);
        var b = DocumentController(second.Quote, Guid.NewGuid(), plan.ControlTag, source);
        Assert.Equal(404, Assert.IsType<ObjectResult>(await b.Issue(f.Quote.Root, 1, IssueInput(plan), default)).StatusCode);
        var replies = await Task.WhenAll(a.Issue(f.Quote.Root, 1, IssueInput(plan), default),
            b.Issue(f.Quote.Root, 1, IssueInput(secondPlan), default));
        Assert.Single(replies.OfType<OkObjectResult>());
        Assert.Single(replies.OfType<ObjectResult>(), r => r.StatusCode is 409 or 412);
        Assert.Equal(1, await UseReceiptCount(h));
        var doc = Assert.Single(DocumentData<QuotePublicDocumentV1[]>(await a.History(f.Quote.Root, new(1), default), a));
        var access = DocumentData<QuoteDownloadAccessV1>(await a.Document(f.Quote.Root, doc.DocumentId, default), a);
        Assert.Equal(404, Assert.IsType<ObjectResult>(await b.Download(f.Quote.Root, doc.DocumentId, new(access.Ticket), default)).StatusCode);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Partner_only_key_requires_original_read_before_conflict()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var source = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, source);
        var partner = DirectCommand(f);
        await Consume(f.Quote.Owner, partner);
        var c = DocumentController(f.Quote, partner.CommandKey, plan.ControlTag, source);
        var input = IssueInput(plan);
        var conflict = Assert.IsType<ObjectResult>(await c.Issue(f.Quote.Root, 1, input, default));
        Assert.Equal(409, conflict.StatusCode);
        Assert.DoesNotContain("noEffectProven", JsonSerializer.Serialize(conflict.Value));
        Assert.Equal("CONFLICT", DocumentData<QuoteIssueCheckV1>(await c.CheckIssue(f.Quote.Root, 1, input, default), c).Knowledge);
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "erp-business-partner");
        Assert.True(await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "profile-query")
            .ExecuteDeleteAsync() > 0);
        var denied = Assert.IsType<ObjectResult>(await c.Issue(f.Quote.Root, 1, input, default));
        Assert.Equal(404, denied.StatusCode);
        var empty = DocumentController(f.Quote, Guid.NewGuid(), plan.ControlTag, source);
        var absent = Assert.IsType<ObjectResult>(await empty.Issue(f.Quote.Root, 1, input, default));
        Assert.Equal(404, absent.StatusCode);
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(absent.Value), JsonSerializer.SerializeToUtf8Bytes(denied.Value));
        Assert.Equal(1, await UseReceiptCount(h));
        Assert.Empty(DocumentData<QuotePublicDocumentV1[]>(await c.History(f.Quote.Root, new(1), default), c));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C_Cleanup_before_issue_and_after_issue_uses_exact_plan()
    {
        foreach (var issueFirst in new[] { true, false })
        {
            await using var h = await Seed();
            var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
            await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            var cleaner = DirectOwner(h with { Db = other }, f);
            var source = new TemplateFixture();
            var expiry = DateTimeOffset.UtcNow.AddSeconds(issueFirst ? 12 : 5);
            source.Template = source.Template with { ExpiresAt = expiry };
            var plan = await PreviewForIssue(h, f, source);
            var c = DocumentController(f.Quote, Guid.NewGuid(), plan.ControlTag, source);
            QuoteIssuedV1? issued = null;
            if (issueFirst) issued = DocumentData<QuoteIssuedV1>(await c.Issue(f.Quote.Root, 1, IssueInput(plan), default), c);
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, (expiry - DateTimeOffset.UtcNow).TotalMilliseconds + 100)));
            if (issued != null)
            {
                Assert.Equal(0, await cleaner.CleanExpiredPreviewsAsync(100));
                var access = DocumentData<QuoteDownloadAccessV1>(await c.Document(f.Quote.Root, issued.DocumentId, default), c);
                var file = Assert.IsType<FileContentResult>(await c.Download(f.Quote.Root, issued.DocumentId, new(access.Ticket), default));
                Assert.Equal(plan.Sha256, QuotePdfV1.Sha(file.FileContents));
            }
            else
            {
                await using var tx = await other.Database.BeginTransactionAsync();
                Assert.Equal(1, await cleaner.CleanExpiredPreviewsAsync(100));
                var attempt = c.Issue(f.Quote.Root, 1, IssueInput(plan), default);
                await Task.Delay(150);
                await tx.CommitAsync();
                Assert.Equal(409, Assert.IsType<ObjectResult>(await attempt).StatusCode);
                await AssertDraft(h);
            }
        }
    }
}
