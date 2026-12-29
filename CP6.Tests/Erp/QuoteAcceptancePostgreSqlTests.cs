using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static Task<QuotePartnerCheckV1> InspectUse(FormalQuoteOwnerV1 owner, QuotePartnerCommandV1 cmd) =>
        owner.CheckPartnerAsync(cmd, new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, cmd.Action, cmd.EffectId));

    [CurrentPermissionPostgresFact]
    public async Task WP0411A_Offer_preview_and_issued_keys_exclude_independent_use()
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
        var plan = await PreviewForIssue(h, f, source);
        async Task Conflict(Guid key)
        {
            var cmd = DirectCommand(f, "ACCEPT") with { CommandKey = key };
            var check = await InspectUse(q.Owner, cmd);
            Assert.Equal(("CONFLICT", "COMMAND_KEY_REUSED"), (check.State, check.Reason));
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
            Assert.Equal((409, "COMMAND_KEY_REUSED"), (error.Status, error.Message));
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
        await Conflict(sealKey);
        await Conflict(plan.CommandKey);
        var issued = await IssueDocument(f, source, plan, Guid.NewGuid());
        await Conflict(issued.CommandKey);
        Assert.Equal(issued, await IssueDocument(f, source, plan, issued.CommandKey));
        Assert.Equal(issued, await q.Owner.RecoverCommand(issued.CommandKey, default));
        Assert.Equal(1, await UseReceiptCount(h));

        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "document.read")
            .ExecuteDeleteAsync() > 0);
        var unused = DirectCommand(f, "ACCEPT");
        var empty = await InspectUse(q.Owner, unused);
        Assert.Equal("NOT_OBSERVED", empty.State);
        await HiddenQuote(() => q.Owner.RecoverPartnerAsync(unused.CommandKey));
        foreach (var key in new[] { plan.CommandKey, issued.CommandKey })
        {
            var cmd = unused with { CommandKey = key };
            await HiddenQuote(() => q.Owner.RecoverPartnerAsync(key));
            Assert.Equal(empty, await InspectUse(q.Owner, cmd));
            await HiddenQuote(() => Consume(q.Owner, cmd));
        }
        Assert.Equal(1, await UseReceiptCount(h));
        Assert.Empty(await QuoteEffects(h.Db, unused.UseKey));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A_Partner_key_blocks_preview_and_save_only_discloses_readable_original()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "document.read");
        var q = f.Quote;
        var source = new TemplateFixture();
        var options = await Templates(f, source);
        var input = new QuotePreviewInputV1(options.Templates.Single(), null, false);
        var cmd = DirectCommand(f);
        var key = cmd.CommandKey;
        var prior = await Consume(q.Owner, cmd);
        Assert.Equal(Digest(prior), Digest(await Consume(q.Owner, cmd)));
        async Task<QuotePreviewCheckV1> Check(Guid id)
        {
            var c = DocumentController(q, id, options.ControlTag, source);
            return DocumentData<QuotePreviewCheckV1>(await c.CheckPreview(q.Root, 1, input, default), c);
        }
        async Task Reject(int status)
        {
            var c = DocumentController(q, key, options.ControlTag, source);
            var reply = Assert.IsType<ObjectResult>(await c.IssuePreview(q.Root, 1, input, default));
            Assert.Equal(status, reply.StatusCode);
            Assert.Equal("no-store", c.Response.Headers.CacheControl.ToString());
            Assert.Contains(status == 409 ? "COMMAND_KEY_REUSED" : "RESOURCE_NOT_FOUND", JsonSerializer.Serialize(reply.Value));
            Assert.Null((await Templates(f, source)).PreviousPlanId);
        }
        Assert.Equal("CONFLICT", (await Check(key)).Knowledge);
        await Reject(409);
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "erp-business-partner");
        var actions = await h.Db.Sys_RoleActions.AsNoTracking().Where(a => a.MenuId == menu.MenuId && a.ActionCode == "profile-query").ToListAsync();
        Assert.NotEmpty(actions);
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "profile-query").ExecuteDeleteAsync();
        var empty = await Check(Guid.NewGuid());
        Assert.Equal("NOT_OBSERVED", empty.Knowledge);
        Assert.Equal(empty with { Attempt = empty.Attempt! with { CommandKey = key } }, await Check(key));
        await Reject(404);
        h.Db.ChangeTracker.Clear();
        h.Db.Sys_RoleActions.AddRange(actions);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Seal, "REVISE"));
        var selected = await q.Owner.LookupOfferAsync(q.Root, draft.ETag, new("MANUAL", q.Body));
        var save = new QuoteOfferRequestV1("SAVE", q.Root, "检查原号", q.Body, selected.Context);
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.WriteOfferAsync(key, draft.ETag, save));
        Assert.Equal((409, "COMMAND_KEY_REUSED"), (error.Status, error.Message));
        Assert.Equal(draft.ETag, (await q.Owner.ReadAsync(q.Root)).ETag);
        Assert.Equal(Digest(prior), Digest(await q.Owner.RecoverPartnerAsync(key)));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    private sealed class PreviewGapProbe : DbTransactionInterceptor
    {
        internal Func<Task>? AfterRead;
        public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref AfterRead, null) is { } write) await write();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A_Partner_claim_between_preview_transactions_prevents_staging()
    {
        var probe = new PreviewGapProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "document.read");
        var source = new TemplateFixture();
        var options = await Templates(f, source);
        var cmd = DirectCommand(f);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var owner = DirectOwner(h with { Db = other }, f);
        probe.AfterRead = () => Consume(owner, cmd);
        var c = DocumentController(f.Quote, cmd.CommandKey, options.ControlTag, source);
        var response = await c.IssuePreview(f.Quote.Root, 1, new(options.Templates.Single(), null, false), default);
        Assert.Null(probe.AfterRead);
        Assert.Equal(1, await UseReceiptCount(h));
        Assert.Equal(409, Assert.IsType<ObjectResult>(response).StatusCode);
        Assert.Null((await Templates(f, source)).PreviousPlanId);
    }

    // 以真实封闭请求合同读取选证编号，覆盖旧客户端缺省字段。
    private static T WithProof<T>(T value, Guid proof)
    {
        var body = JsonSerializer.SerializeToNode(value, JsonSerializerOptions.Web)!;
        body["mappingRenewalId"] = proof.ToString("D").ToUpperInvariant();
        return body.Deserialize<T>(JsonSerializerOptions.Web)!;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411R1C_Renewal_api_hides_unreadable_and_refuses_changed_or_missing_source()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        var remote = new RenewalSource(h.Db, source.Mapping) { Alter = _ => null };
        var workspace = MappingService(h, h.Db, f.Quote.Protection, remote);
        var api = RenewalController(workspace);
        var request = RenewalFor(f, source);
        async Task<JsonElement> Write(BpMappingRenewalCommandV1 command, int status, bool upper = false)
        {
            api.Request.Headers["Idempotency-Key"] = command.CommandId.ToString("D");
            return RenewalResponse(api, await api.MappingRenewal(RenewalBody(command, upper), default), status);
        }
        async Task<string> Hidden(Guid key) =>
            RenewalResponse(api, await api.MappingRenewalResult(key.ToString("D"), DirectLegal, default), 404).GetRawText();
        var hidden = await Hidden(request.CommandId);
        await Write(request, 400, upper: true);
        await Write(request, 503);
        Assert.Equal(new[] { 0, 0, 0 }, await RenewalCounts(h.Db));
        remote.Alter = null;
        var saved = await Write(request, 200);
        Assert.Equal(saved.GetRawText(), (await Write(request, 200)).GetRawText());
        Assert.Equal(2, remote.Reads);
        await Write(request with { SemanticHash = new string('b', 64) }, 409);
        await QuoteIntake.Apply(workspace, await source.Preview(h, workspace, "UNLINK", null, null));
        await Write(request with { CommandId = Guid.NewGuid() }, 503);
        Assert.Equal(new[] { 1, 1, 1 }, await RenewalCounts(h.Db));
        Assert.True(await h.Db.Sys_RoleActions.Where(x => x.RoleId == 72 && x.MenuId == 212 && x.ActionCode == "mapping")
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.ActionCode, "inactive-mapping")) > 0);
        Assert.Equal(hidden, (await Write(request with { CommandId = Guid.NewGuid() }, 404)).GetRawText());
        Assert.True(await h.Db.Sys_RoleActions.Where(x => x.RoleId == 72 && x.MenuId == 212 && x.ActionCode == "mapping.read")
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.ActionCode, "inactive-mapping-read")) > 0);
        Assert.Equal(hidden, await Hidden(request.CommandId));
        Assert.Equal(hidden, await Hidden(Guid.NewGuid()));
        Assert.Equal(new[] { 1, 1, 1 }, await RenewalCounts(h.Db));
    }

    private static BusinessPartnerWorkspaceController RenewalController(BusinessPartnerWorkspaceV1 workspace) =>
        new(workspace) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };

    private static JsonElement RenewalBody(BpMappingRenewalCommandV1 request, bool upper = false) =>
        UseElement(new { request.LegalEntityKey, accountId = upper ? request.AccountId.ToString("D").ToUpperInvariant() :
            request.AccountId.ToString("D"), request.BpId, mappingRevision = request.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            request.SemanticHash });

    private static JsonElement RenewalResponse(BusinessPartnerWorkspaceController api, IActionResult response, int status = 200)
    {
        var result = Assert.IsType<JsonResult>(response);
        Assert.Equal("no-store", api.Response.Headers.CacheControl.ToString());
        Assert.Equal(status, result.StatusCode ?? 200);
        return JsonSerializer.SerializeToElement(result.Value, JsonSerializerOptions.Web);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411C1_Intake_renegotiation_pins_renewal_until_acceptance()
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var templates = new TemplateFixture();
        Guid? selected = null;
        async Task<QuoteReceiptV1> Seal(DemoQuote quote, QuoteReceiptV1 approval)
        {
            if (!selected.HasValue) return await SealOffer(quote, approval);
            var request = SealRequest(approval);
            var number = Guid.NewGuid();
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => quote.Owner.WriteOfferAsync(number, approval.ETag, request));
            Assert.Equal(approval.ETag, (await quote.Owner.ReadAsync(quote.Root)).ETag);
            var seal = await quote.Owner.WriteOfferAsync(number, approval.ETag, WithProof(request, selected.Value));
            Assert.Equal(Digest(seal), Digest(await quote.Owner.RecoverOfferAsync(number)));
            return await quote.Owner.ReadAsync(quote.Root);
        }
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: Seal);
        var first = await PublishOffer(h, f, templates);
        var q = f.Quote;
        var owner = DirectOwner(h, f, source: source, evidence: first.Source);
        first.Source.Reply("REJECT", first.Issued.IssuedAt);
        var c = AcceptanceApi(owner, Guid.NewGuid(), first.Issued.IssuedTag);
        var reject = await AcceptancePlan(first, c);
        AcceptanceData<QuoteActionReceiptV1>(c, await c.Accept(q.Root, 1, reject.Request, default));
        var next = AcceptanceApi(owner, Guid.NewGuid(), f.Seal.ETag);
        AcceptanceData<QuoteActionReceiptV1>(next, await next.Negotiate(q.Root, 1, new("跨日再谈"), default));
        var draft = await owner.ReadAsync(q.Root);
        var lookup = new QuoteOfferLookupV1("INTAKE", q.Body, source.Handoff);
        var old = await h.Db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT expires_at AS "Value" FROM main_bp.mapping_account_observations
            WHERE tenant_id={h.Tenant} AND observation_id={source.Observation}
            """).SingleAsync();
        // 跨日拒绝后将库时定位到旧证右端，模拟外部重新签认后的十分钟窗口。
        clock.FinalClock = old.AddDays(1);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.LookupOfferAsync(q.Root, draft.ETag, lookup));
        clock.FinalClock = old;
        var ws = MappingService(h, h.Db, q.Protection, new RenewalSource(h.Db, source.Mapping));
        var api = RenewalController(ws);
        var command = RenewalFor(f, source);
        var key = command.CommandId.ToString("D");
        var mapping = RenewalResponse(api, await api.Mapping(DirectLegal, source.Account.ToString("D"), default)).GetProperty("head");
        Assert.Equal("LINKED", mapping.GetProperty("state").GetString());
        Assert.Equal(command.BpId, mapping.GetProperty("bp").GetProperty("bpId").GetGuid());
        Assert.Equal(command.SemanticHash, mapping.GetProperty("semanticHash").GetString());
        Assert.Equal("1", mapping.GetProperty("mappingRevision").GetString());
        api.Request.Headers["Idempotency-Key"] = key;
        var issuedProof = RenewalResponse(api, await api.MappingRenewal(RenewalBody(command), default));
        var recovered = RenewalResponse(api, await api.MappingRenewalResult(key, DirectLegal, default));
        Assert.Equal(issuedProof.GetRawText(), recovered.GetRawText());
        var proof = await ws.RecoverMappingRenewalAsync(DirectLegal, command.CommandId);
        selected = recovered.GetProperty("proofId").GetGuid();
        Assert.Equal(proof.ProofId, selected);
        Assert.Equal(proof.ExpiresAt, recovered.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(command.CommandId, recovered.GetProperty("commandId").GetGuid());
        foreach (var field in RenewalBody(command).EnumerateObject())
            Assert.Equal(field.Value.GetRawText(), recovered.GetProperty(field.Name).GetRawText());
        Assert.Equal(8, recovered.EnumerateObject().Count());
        await SampleAction("renewal", recovered);
        var later = await ws.RenewMappingAsync(RenewalFor(f, source));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.LookupOfferAsync(q.Root, draft.ETag, lookup));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.LookupOfferAsync(q.Root, draft.ETag, WithProof(lookup, Guid.NewGuid())));
        var chosen = await owner.LookupOfferAsync(q.Root, draft.ETag, WithProof(lookup, selected.Value));
        var request = new QuoteOfferRequestV1("SAVE", q.Root, "指定续证", q.Body, chosen.Context);
        var number = Guid.NewGuid();
        Task<QuoteOfferResultV1> Save(Guid id) => owner.WriteOfferAsync(number, draft.ETag, WithProof(request, id));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Save(later.ProofId));
        clock.FinalClock = proof.ExpiresAt;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Save(selected.Value));
        Assert.Equal(draft.ETag, (await owner.ReadAsync(q.Root)).ETag);
        clock.FinalClock = old;
        var committed = await Save(selected.Value);
        Assert.Equal(Digest(committed), Digest(await owner.RecoverOfferAsync(number)));
        var saved = await owner.ReadAsync(q.Root);
        var review = await owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var seal = await f.Approve(review);
        var content = (await owner.ReadAsync(q.Root, 2)).State.Version!.Content;
        Assert.Equal(proof.ProofId, JsonSerializer.SerializeToElement(content, JsonSerializerOptions.Web)
            .GetProperty("mappingRenewalId").GetGuid());
        var list = DocumentController(q, Guid.NewGuid(), seal.ETag, templates);
        var options = DocumentData<QuoteTemplateReadV1>(await list.Templates(q.Root, new(2), default), list);
        var preview = DocumentController(q, Guid.NewGuid(), options.ControlTag, templates);
        var plan = DocumentData<QuotePreviewCheckV1>(await preview.IssuePreview(q.Root, 2,
            new(options.Templates.Single(), options.PreviousPlanId, false), default), preview).Plan!;
        var issue = DocumentController(q, Guid.NewGuid(), plan.ControlTag, templates);
        Assert.IsType<ObjectResult>(await issue.Issue(q.Root, 2, IssueInput(plan), default));
        Assert.Equal(1, await UseReceiptCount(h));
        var issued = DocumentData<QuoteIssuedV1>(await issue.Issue(q.Root, 2, WithProof(IssueInput(plan), proof.ProofId), default), issue);
        Assert.Equal(issued, await owner.RecoverCommand(issued.CommandKey, default));
        var doc = DocumentData<QuotePublicDocumentV1>(await issue.VersionDocument(q.Root, 2, default), issue);
        var basis = QuoteAcceptanceStoreV1.Basis(seal.State.Version!, doc);
        var reply = new CustomerReply(new(new("CustomerEvidenceOwner", Guid.NewGuid(), "1", Digest(basis), "ACCEPT"),
            basis, Guid.NewGuid(), "ACCEPT", "WHOLE_VERSION", false, issued.IssuedAt, issued.IssuedAt));
        var consumer = DirectOwner(h, f with { Seal = seal }, source: source, evidence: reply);
        var accept = AcceptanceApi(consumer, Guid.NewGuid(), issued.IssuedTag);
        var read = AcceptanceData<QuoteEvidenceReadV1>(accept, await accept.Evidence(q.Root, new(2, reply.Value!.Reference.Id), default));
        var decision = AcceptanceData<QuoteAcceptancePlanV1>(accept, await accept.Preview(q.Root, 2, new(read, proof.ProofId), default));
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(accept, await accept.Accept(q.Root, 2, decision.Request, default));
        Assert.Equal((2L, "ACCEPTED", 3), (accepted.VersionNo, accepted.Status, await UseReceiptCount(h)));
        Assert.Equal(Digest(f.Seal.State), Digest((await owner.ReadAsync(q.Root, 1)).State));

        // 先拿到有效选源，再撤销原有关系。保存不能仅凭选源票沿用旧关系。
        var edit = AcceptanceApi(consumer, Guid.NewGuid(), seal.ETag);
        AcceptanceData<QuoteActionReceiptV1>(edit, await edit.Negotiate(q.Root, 2, new("继续讨论"), default));
        var third = await owner.ReadAsync(q.Root);
        var ticket = await owner.LookupOfferAsync(q.Root, third.ETag, WithProof(lookup, proof.ProofId));
        clock.FinalClock = null;
        await QuoteIntake.Apply(ws, await source.Preview(h, ws, "UNLINK", null, null));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.WriteOfferAsync(Guid.NewGuid(), third.ETag,
            WithProof(request with { Context = ticket.Context }, proof.ProofId)));
        Assert.Equal(third.ETag, (await owner.ReadAsync(q.Root)).ETag);
        Assert.Equal(3, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411C1_Manual_and_independent_issue_cannot_select_a_renewal()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var templates = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, templates);
        var issue = DocumentController(f.Quote, Guid.NewGuid(), plan.ControlTag, templates);
        Assert.IsType<ObjectResult>(await issue.Issue(f.Quote.Root, 1, WithProof(IssueInput(plan), Guid.NewGuid()), default));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            Consume(f.Quote.Owner, DirectCommand(f) with { MappingRenewalId = Guid.NewGuid() }));
        await AssertDraft(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Intake_rejection_continues_exact_chain_and_preserves_net()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        var offer = await PublishOffer(h, f, new());
        var owner = DirectOwner(h, f, source: source, evidence: offer.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), offer.Issued.IssuedTag);
        offer.Source.Reply("REJECT", offer.Issued.IssuedAt);
        var plan = await AcceptancePlan(offer, c);
        var result = AcceptanceData<QuoteActionReceiptV1>(c, await c.Accept(offer.Root, 1, plan.Request, default));
        Assert.Equal(result, await owner.RecoverCommand(result.CommandKey, default));
        var query = new IcOriginalQueryV1("HO-ORIGINAL-QUERY/1", h.Tenant, "MAIN_INTAKE", DirectLegal,
            new("COMMERCIAL", source.Handoff, source.Source.RequestVersion, source.Source.IntentDigest), null, 100);
        var entries = (await source.Service.OriginalsAsync(source.Caller, query)).Results
            .Where(x => x.Contract == CommercialOriginalV1.Quote).ToArray();
        Assert.Equal(new[] { "1", "2", "3" }, entries.Select(x => x.Ordinal));
        var bodies = entries.Select(x => JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(x.OriginalBodyBase64))).ToArray();
        Assert.Equal(new[] { "DRAFT", "ISSUED", "REJECTED" }, bodies.Select(x => x.GetProperty("quoteStatus").GetString()));
        foreach (var field in new[] { "quoteVersion", "net", "validUntil", "source", "supersedesQuoteVersion" })
            Assert.True(JsonElement.DeepEquals(bodies[1].GetProperty(field), bodies[2].GetProperty(field)));
        var previous = CommercialOriginalV1.Capture(source.FrozenRoute!, entries[1].BodyHash,
            Convert.FromBase64String(entries[1].OriginalBodyBase64));
        Assert.Equal(previous.Coordinates.BusinessDigest, bodies[2].GetProperty("sequence").GetProperty("previousBusinessDigest").GetString());
        var q = f.Quote;
        var negotiate = AcceptanceApi(owner, Guid.NewGuid(), f.Seal.ETag);
        var start = AcceptanceData<QuoteActionReceiptV1>(negotiate,
            await negotiate.Negotiate(offer.Root, 1, new("拒绝后继续协商"), default));
        var draft = await q.Owner.ReadAsync(q.Root);
        Assert.Equal(start.DraftTag, draft.ETag);
        var saved = await SaveOffer(q with { Created = draft });
        var review = await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var next = await f.Approve(review);
        Assert.Equal(2, next.State.VersionNo);
        var latest = (await source.Service.OriginalsAsync(source.Caller, query)).Results
            .Where(x => x.Contract == CommercialOriginalV1.Quote).ToArray();
        Assert.Equal(entries.Select(x => x.BodyHash), latest.Take(3).Select(x => x.BodyHash));
        Assert.Equal(4, latest.Length);
        var successor = JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(latest[3].OriginalBodyBase64));
        Assert.Equal("2", successor.GetProperty("quoteVersion").GetString());
        Assert.Equal("1", successor.GetProperty("supersedesQuoteVersion").GetString());
        Assert.Equal("DRAFT", successor.GetProperty("quoteStatus").GetString());
        Assert.Equal(result, await owner.RecoverCommand(result.CommandKey, default));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A3_Intake_requires_explicit_renewal_and_publishes_one_linked_acceptance()
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        var offer = await PublishOffer(h, f, new());
        var issuedEvent = await h.Db.Database.SqlQuery<string>($"""
            SELECT body_hash AS "Value" FROM cp6_quote_v1.outbox
            WHERE tenant_id={h.Tenant} AND quote_id={offer.Root} AND ordinal=2
            """).SingleAsync();
        Assert.True(Hash(issuedEvent));
        var owner = DirectOwner(h, f, source: source, evidence: offer.Source);
        var key = Guid.NewGuid();
        var c = AcceptanceApi(owner, key, offer.Issued.IssuedTag);
        var capture = new RenewalSource(h.Db, source.Mapping);
        var ws = MappingService(h, h.Db, f.Quote.Protection, capture);
        var old = await h.Db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT expires_at AS "Value" FROM main_bp.mapping_account_observations
            WHERE tenant_id={h.Tenant} AND observation_id={source.Observation}
            """).SingleAsync();
        clock.FinalClock = old;
        async Task RefuseImplicit()
        {
            var read = AcceptanceData<QuoteEvidenceReadV1>(c, await c.Evidence(offer.Root, offer.Query, default));
            var response = Assert.IsType<ObjectResult>(await c.Preview(offer.Root, 1, new(read), default));
            Assert.Contains("OWNER_PARTICIPANT_UNPROVEN", JsonSerializer.Serialize(response.Value));
            await AssertNoDecision(h);
        }
        await RefuseImplicit();
        await QuoteIntake.Apply(ws, await source.Preview(h, ws, "CONFIRM", f.Quote.Body.Customer!.Id, null));
        await RefuseImplicit();
        var group = "qa_intake_group_" + Guid.NewGuid().ToString("N");
        var member = "qa_intake_member_" + Guid.NewGuid().ToString("N");
        var grants = QuoteGroupGrants(group, member) + $"""
            GRANT USAGE ON SCHEMA erp_integration TO {group};
            GRANT SELECT ON erp_integration.ic_handoff_v1,erp_integration.ic_inbox_v1,erp_integration.ic_slot_v1,
                erp_integration.ic_request_v1,erp_integration.ic_generation_v1,erp_integration.ic_result_v1,
                erp_integration.ic_decision_v1,erp_integration.ic_intake_v1,erp_integration.ic_command_v1,
                erp_integration.ic_execution_v1 TO {group};
            GRANT INSERT,UPDATE ON erp_integration.ic_generation_v1 TO {group};
            GRANT INSERT ON erp_integration.ic_result_v1 TO {group};
            GRANT SELECT,INSERT ON erp_integration.ic_source_control_v1,erp_integration.ic_source_publication_v1 TO {group};
            GRANT UPDATE(watermark) ON erp_integration.ic_source_control_v1 TO {group};
            GRANT UPDATE(tenant_id) ON main_bp.mapping_slots,main_bp.mapping_reverse_claims,
                main_bp.mapping_use_guards,main_bp.mapping_authorities TO {group};
            GRANT INSERT ON main_bp.mapping_renewals,main_bp.mapping_renewal_commands,main_bp.mapping_renewal_audit,
                main_bp.use_receipts TO {group};
            """;
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        await h.Db.Database.OpenConnectionAsync();
        var change = $"SET ROLE {member}";
        await h.Db.Database.ExecuteSqlRawAsync(change);
        try
        {
            var command = RenewalFor(f, source);
            var proof = await ws.RenewMappingAsync(command);
            Assert.Equal(proof, await ws.RecoverMappingRenewalAsync(DirectLegal, command.CommandId));
            var later = await ws.RenewMappingAsync(RenewalFor(f, source));
            await RefuseImplicit();
            var plan = await AcceptancePlan(offer, c, proof.ProofId);
            Assert.Equal(proof.ProofId, plan.Request.MappingRenewalId);
            clock.Late = () => clock.FinalClock = proof.ExpiresAt;
            var late = Assert.IsType<ObjectResult>(await c.Accept(offer.Root, 1, plan.Request, default));
            Assert.Equal(proof.ExpiresAt, clock.FinalClock);
            Assert.Contains("OWNER_PARTICIPANT_UNPROVEN", JsonSerializer.Serialize(late.Value));
            clock.Late = null;
            clock.FinalClock = old;
            await AssertNoDecision(h);
            var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(offer.Root, 1, plan.Request, default));
            Assert.Equal(accepted, await owner.RecoverCommand(key, default));
            Assert.Equal(accepted, AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(offer.Root, 1, plan.Request, default)));
            Assert.Equal(2, await UseReceiptCount(h));
            var receipt = await h.Db.Database.SqlQuery<string>($"""
                SELECT receipt::text AS "Value" FROM main_bp.use_receipts
                WHERE tenant_id={h.Tenant} AND purpose='SALES_CONFIRM' AND use_key={accepted.UseKey}
                """).SingleAsync();
            Assert.Contains(proof.ProofId.ToString("D"), receipt);
            Assert.DoesNotContain(later.ProofId.ToString("D"), receipt);
            Assert.Equal("KNOWN", AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(offer.Root, new(1), default)).Knowledge);
            await using var admin = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            var revoke = $"REVOKE {group} FROM {member}";
            await admin.Database.ExecuteSqlRawAsync(revoke);
            Assert.False(await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,'cp6_quote_v1','USAGE') AS "Value"
                """).SingleAsync());
        }
        finally { await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
        var query = new IcOriginalQueryV1("HO-ORIGINAL-QUERY/1", h.Tenant, "MAIN_INTAKE", DirectLegal,
            new("COMMERCIAL", source.Handoff, source.Source.RequestVersion, source.Source.IntentDigest), null, 100);
        var entries = (await source.Service.OriginalsAsync(source.Caller, query)).Results
            .Where(x => x.Contract == CommercialOriginalV1.Quote).ToArray();
        Assert.Equal(new[] { "1", "2", "3" }, entries.Select(x => x.Ordinal));
        var wire = CommercialOriginalV1.Capture(source.FrozenRoute!, entries[2].BodyHash,
            Convert.FromBase64String(entries[2].OriginalBodyBase64));
        var stream = new IcStreamIdentityV1(source.FrozenRoute!.Producer, CommercialOriginalV1.Quote, source.FrozenRoute.Epoch);
        var minimum = new IcMinimumV1(stream, offer.Root.ToString("D"), "3", wire.Coordinates.BusinessDigest);
        var chain = await source.Service.QuoteChainAsync(source.Caller, query, minimum, default);
        Assert.Equal(entries.Select(x => x.BodyHash), chain.Select(x => x.BodyHash));
        using var prior = JsonDocument.Parse(Convert.FromBase64String(chain[1].OriginalBodyBase64));
        Assert.Equal(issuedEvent, chain[1].BodyHash);
        Assert.True(JsonElement.DeepEquals(prior.RootElement.GetProperty("validUntil"),
            JsonSerializer.SerializeToElement(f.Seal.State.Body.ValidUntilUtc, CommercialCanonicalV1.Json)));
        using var current = JsonDocument.Parse(wire.OriginalBytes());
        Assert.Equal("ACCEPTED", current.RootElement.GetProperty("quoteStatus").GetString());
        foreach (var name in new[] { "quoteVersion", "net", "supersedesQuoteVersion", "validUntil", "source" })
            Assert.True(JsonElement.DeepEquals(prior.RootElement.GetProperty(name), current.RootElement.GetProperty(name)));
        foreach (var name in new[] { "tax", "gross" }) Assert.Equal(JsonValueKind.Null, current.RootElement.GetProperty(name).ValueKind);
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
        Assert.Equal(2, (await Deliver(true)).Ordinal);
        var attempt = await Deliver(false);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.deliveries SET due_at=clock_timestamp() WHERE tenant_id={h.Tenant}
            """);
        Assert.Equal(wire.OriginalBytes(), attempt.Body);
        Assert.Equal(Digest(attempt), Digest(await Deliver(true)));
    }
}
