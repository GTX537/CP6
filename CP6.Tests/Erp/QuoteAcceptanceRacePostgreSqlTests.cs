using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 隔离 I08 只返回预置原件。不能按请求现造证据，也不向生产宿主注册。
    private sealed class CustomerReply(QuoteCustomerEvidenceV1 original) : IQuoteCustomerEvidenceV1
    {
        private readonly Guid originalId = original.Reference.Id;
        internal QuoteCustomerEvidenceV1? Value = original;
        internal bool Authorized = true;
        internal bool Held = true;
        internal bool Visible = true;
        internal DateTimeOffset Expires = DateTimeOffset.UtcNow.AddHours(1);
        internal int Holds;
        internal readonly Dictionary<Guid, QuoteCustomerEvidenceV1> Earlier = [];
        internal void Reply(string action, DateTimeOffset at)
        {
            var before = Value!;
            Earlier[before.Reference.Id] = before;
            Value = before with
            {
                Action = action, OccurredAt = at, ReceivedAt = at,
                Reference = before.Reference with { Id = Guid.NewGuid(), Purpose = action, Digest = Digest(new { action, at }) }
            };
        }
        public async Task<QuoteEvidenceObservationV1?> ReadAsync(CP6Context context, NpgsqlTransaction transaction,
            QuoteEvidenceLookupV1 request, bool hold, CancellationToken ct)
        {
            Assert.Same(context.Database.GetDbConnection(), transaction.Connection);
            Assert.Equal(context.CurrentTenantId, request.Tenant);
            Assert.NotEqual(Guid.Empty, request.Actor);
            if (!Visible || Value == null) return null;
            if (Earlier.TryGetValue(request.EvidenceId, out var earlier))
                return new(earlier, Authorized, false, Expires, "1");
            if (request.EvidenceId != (Earlier.Count == 0 ? originalId : Value.Reference?.Id)) return null;
            if (hold)
            {
                Interlocked.Increment(ref Holds);
                await context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({request.EvidenceId.ToString("D")},0))", ct);
            }
            return new(Value, Authorized, Held, Expires, "1");
        }
    }

    private sealed record PublishedOffer(DirectQuote Fixture, QuoteIssuedV1 Issued, CustomerReply Source)
    {
        internal Guid Root => Issued.QuoteId;
        internal QuoteEvidenceQueryV1 Query => new(1, Source.Value!.Reference.Id);
    }

    private static async Task<PublishedOffer> PublishOffer(Harness h, DirectQuote f, TemplateFixture templates)
    {
        var plan = await PreviewForIssue(h, f, templates);
        var issued = await IssueDocument(f, templates, plan, Guid.NewGuid());
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "customer.evidence.read");
        var c = DocumentController(f.Quote, Guid.NewGuid(), plan.ControlTag, templates);
        var doc = DocumentData<QuotePublicDocumentV1>(await c.VersionDocument(f.Quote.Root, 1, default), c);
        var basis = QuoteAcceptanceStoreV1.Basis(f.Seal.State.Version!, doc);
        var reply = new QuoteCustomerEvidenceV1(new("CustomerEvidenceOwner", Guid.NewGuid(), "1", Digest(basis), "ACCEPT"),
            basis, Guid.NewGuid(), "ACCEPT", "WHOLE_VERSION", false, issued.IssuedAt, issued.IssuedAt);
        return new(f, issued, new(reply));
    }

    private static QuoteAcceptanceController AcceptanceApi(FormalQuoteOwnerV1 owner, Guid key, string tag)
    {
        var c = new QuoteAcceptanceController(owner) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
        c.Request.Headers.IfMatch = tag;
        c.Request.Headers["Idempotency-Key"] = key.ToString("D").ToUpperInvariant();
        return c;
    }

    private static T AcceptanceData<T>(QuoteAcceptanceController c, IActionResult response)
    {
        Assert.Equal("no-store", c.Response.Headers.CacheControl.ToString());
        Assert.True(response is OkObjectResult, JsonSerializer.Serialize((response as ObjectResult)?.Value));
        return JsonSerializer.SerializeToElement(((OkObjectResult)response).Value, JsonSerializerOptions.Web)
            .GetProperty("data").Deserialize<T>(JsonSerializerOptions.Web)!;
    }

    private static string AcceptanceRefusal(QuoteAcceptanceController c, IActionResult response, int status)
    {
        var rejection = Assert.IsType<ObjectResult>(response);
        Assert.Equal("no-store", c.Response.Headers.CacheControl.ToString());
        Assert.Equal(status, rejection.StatusCode);
        return JsonSerializer.Serialize(rejection.Value);
    }

    private static async Task<QuoteAcceptancePlanV1> AcceptancePlan(PublishedOffer f,
        QuoteAcceptanceController c, Guid? renewal = null)
    {
        var read = AcceptanceData<QuoteEvidenceReadV1>(c, await c.Evidence(f.Root, f.Query, default));
        Assert.Equal(f.Source.Value, read.Evidence);
        return AcceptanceData<QuoteAcceptancePlanV1>(c, await c.Preview(f.Root, 1, new(read, renewal), default));
    }

    private static async Task AssertNoDecision(Harness h)
    {
        Assert.Equal(1, await UseReceiptCount(h));
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT NOT EXISTS(SELECT FROM cp6_quote_v1.customer_decisions WHERE tenant_id={h.Tenant})
                AND NOT EXISTS(SELECT FROM cp6_quote_v1.acceptance_facts WHERE tenant_id={h.Tenant})
                AND NOT EXISTS(SELECT FROM cp6_quote_v1.active_acceptances WHERE tenant_id={h.Tenant})
                AND NOT EXISTS(SELECT FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant} AND revision>2)
                AND NOT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                    AND owner='Main.Erp.QuoteAcceptance.v1') AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Reject_requires_exact_action_and_locks_out_prior_acceptance()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var key = Guid.NewGuid();
        var c = AcceptanceApi(owner, key, f.Issued.IssuedTag);
        var accept = await AcceptancePlan(f, c);
        f.Source.Reply("REVOKE_ACCEPTANCE", f.Issued.IssuedAt);
        AcceptanceRefusal(c, await c.Evidence(f.Root, f.Query, default), 409);
        f.Source.Reply("REJECT", f.Issued.IssuedAt);
        var vote = f.Source.Value!;
        f.Source.Value = vote with { Reference = vote.Reference with { Purpose = "ACCEPT" } };
        AcceptanceRefusal(c, await c.Evidence(f.Root, f.Query, default), 422);
        f.Source.Value = vote;
        var plan = await AcceptancePlan(f, c);
        var body = plan.Request;
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, body with { Evidence = null! }, default), 422);
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, body with { Evidence = vote with { ReceivedAt = vote.ReceivedAt.AddTicks(10) } }, default), 412);
        Assert.Equal("NOT_OBSERVED", AcceptanceData<JsonElement>(c, await c.Check(f.Root, 1, body, default)).GetProperty("knowledge").GetString());
        await AssertNoDecision(h);
        probe.Armed = true;
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN", AcceptanceRefusal(c, await c.Accept(f.Root, 1, body, default), 503));
        Assert.Equal(2, probe.Attempts);
        var receipt = AcceptanceData<JsonElement>(c, await c.Accept(f.Root, 1, body, default));
        await SampleAction("reject", receipt);
        Assert.Equal("REJECTED", receipt.GetProperty("status").GetString());
        Assert.Equal(key, receipt.GetProperty("commandKey").GetGuid());
        Assert.True(JsonElement.DeepEquals(receipt, JsonSerializer.SerializeToElement(await owner.RecoverCommand(key, default), JsonSerializerOptions.Web)));
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(c, await c.Accept(f.Root, 1, accept.Request, default), 409));
        var late = AcceptanceApi(owner, Guid.NewGuid(), accept.ControlTag);
        AcceptanceRefusal(late, await late.Accept(f.Root, 1, accept.Request, default), 412);
        Assert.Equal(1, await UseReceiptCount(h));
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*) FROM cp6_quote_v1.customer_decisions WHERE tenant_id={h.Tenant} AND action='REJECT')=1
              AND NOT EXISTS(SELECT FROM cp6_quote_v1.active_acceptances WHERE tenant_id={h.Tenant})
              AND NOT EXISTS(SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Revoke_preserves_original_fact_and_recovery_without_new_use()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        f.Source.Reply("REVOKE_ACCEPTANCE", first.RecordedAt.AddTicks(10));
        var stop = AcceptanceApi(owner, Guid.NewGuid(), first.ControlTag);
        var request = (await AcceptancePlan(f, stop)).Request;
        var original = f.Source.Value;
        f.Source.Value = null;
        AcceptanceRefusal(stop, await stop.Accept(f.Root, 1, request, default), 422);
        f.Source.Value = original;
        var response = AcceptanceData<JsonElement>(stop, await stop.Accept(f.Root, 1, request, default));
        await SampleAction("revoke", response);
        Assert.Equal("WITHDRAWN", response.GetProperty("status").GetString());
        Assert.NotEqual(first.DecisionId, response.GetProperty("decisionId").GetGuid());
        Assert.Equal(first, Assert.Single(await owner.AcceptanceHistory(f.Root, 1, default)));
        Assert.Equal(first, await owner.RecoverCommand(first.CommandKey, default));
        Assert.Equal(first, AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default)));
        Assert.Equal("UNKNOWN", (await owner.CurrentAcceptance(f.Root, 1, default)).Knowledge);
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*) FROM cp6_quote_v1.customer_decisions WHERE tenant_id={h.Tenant})=2
              AND (SELECT count(*) FROM cp6_quote_v1.acceptance_facts WHERE tenant_id={h.Tenant})=1
              AND NOT EXISTS(SELECT FROM cp6_quote_v1.active_acceptances WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
    }

    private static async Task SampleAction(string name, object value)
    {
        if (Environment.GetEnvironmentVariable("WP0411_SAMPLES") is { } samples)
            await File.WriteAllTextAsync(Path.Combine(samples, name + ".json"),
                JsonSerializer.Serialize(value, JsonSerializerOptions.Web));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Expired_and_frozen_still_allows_real_rejection_with_final_rollback()
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var ws = UseWorkspace(h, h.Db, f.Fixture.Quote.Protection);
        await ApplyUseStatus(ws, await PrepareUseStatus(ws, f.Fixture.Quote.Body.Customer!.Id, "FROZEN"), Guid.NewGuid());
        var end = f.Fixture.Seal.State.Body.ValidUntilUtc!.Value;
        var at = end.AddMinutes(1).AddTicks(-(end.Ticks % 10));
        clock.FinalClock = at;
        f.Source.Expires = at.AddHours(1);
        f.Source.Reply("REJECT", at.AddSeconds(-1));
        f.Fixture.Quote.Host.IsCurrent = false;
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        clock.Omit = "cp6_quote_v1.customer_decisions";
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, plan.Request, default), 503);
        await AssertNoDecision(h);
        clock.Omit = null;
        var stop = AcceptanceData<QuoteActionReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        Assert.Equal("REJECTED", stop.Status);
        Assert.Equal(at, stop.RecordedAt);
        Assert.True(stop.RecordedAt > end);
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Company_withdrawal_draft_has_scope_and_exact_control()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var owner = f.Quote.Owner;
        var id = f.Quote.Root;
        var tag = $"\"QTN-CONTROL:{id:D}:1:1\"";
        var key = Guid.NewGuid();
        var c = AcceptanceApi(owner, key, tag);
        var missing = AcceptanceRefusal(c, await c.Withdraw(id, 9, new("公司决定撤回"), default), 404);
        Assert.Equal(missing, AcceptanceRefusal(c, await c.Withdraw(id, 1, new("公司决定撤回"), default), 404));
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "control");
        var other = AcceptanceApi(owner, key, tag.Replace(id.ToString("D"), Guid.NewGuid().ToString("D")));
        AcceptanceRefusal(other, await other.Withdraw(id, 1, new("公司决定撤回"), default), 412);
        Assert.Equal("NOT_OBSERVED", AcceptanceData<JsonElement>(c, await c.CheckWithdraw(id, 1, new("公司决定撤回"), default)).GetProperty("knowledge").GetString());
        var saved = AcceptanceData<QuoteActionReceiptV1>(c, await c.Withdraw(id, 1, new("公司决定撤回"), default));
        await SampleAction("withdraw", saved);
        Assert.Equal(("WITHDRAWN", "WITHDRAW"), (saved.Status, saved.Action));
        Assert.Equal(saved, await owner.RecoverCommand(key, default));
        Assert.Equal(saved, AcceptanceData<QuoteActionReceiptV1>(c, await c.Withdraw(id, 1, new("公司决定撤回"), default)));
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(c, await c.Withdraw(id, 1, new("换了理由"), default), 409));
        Assert.Equal(0, await UseReceiptCount(h));
        var next = AcceptanceApi(owner, key, f.Seal.ETag);
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(next, await next.Negotiate(id, 1, new("协商"), default), 409));
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.ActionCode == "negotiate")
            .ExecuteUpdateAsync(update => update.SetProperty(r => r.ActionCode, "inactive-negotiate")) > 0);
        var fresh = AcceptanceApi(owner, Guid.NewGuid(), f.Seal.ETag);
        Assert.Equal(missing, AcceptanceRefusal(fresh, await fresh.Negotiate(id, 1, new("协商"), default), 404));
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ExecuteAsync(f.Quote.Command(f.Seal, "REVISE")));
        Assert.Equal(404, denied.Status);
        Assert.Equal(f.Seal.ETag, (await owner.ReadAsync(id)).ETag);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Negotiate_after_rejection_reviews_new_price_and_retains_old_seal()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var q = f.Fixture.Quote;
        var first = f.Fixture.Seal;
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        f.Source.Reply("REJECT", f.Issued.IssuedAt);
        var plan = await AcceptancePlan(f, c);
        var refusal = AcceptanceData<QuoteActionReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        var key = Guid.NewGuid();
        var next = AcceptanceApi(owner, key, first.ETag);
        var start = AcceptanceData<QuoteActionReceiptV1>(next, await next.Negotiate(f.Root, 1, new("重新商定单价"), default));
        await SampleAction("negotiate", start);
        Assert.Equal(start, await owner.RecoverCommand(key, default));
        var again = AcceptanceApi(owner, Guid.NewGuid(), first.ETag);
        Assert.Contains("DRAFT_ALREADY_IN_PROGRESS", AcceptanceRefusal(again, await again.Negotiate(f.Root, 1, new("重新商定单价"), default), 409));
        var draft = await owner.ReadAsync(f.Root);
        Assert.Equal(("DRAFT", 1L, start.DraftTag), (draft.State.Phase, draft.State.VersionNo, draft.ETag));
        Assert.Null(draft.State.Review);
        Assert.Equal(Digest(first.State), draft.State.ParentDigest);
        var line = q.Host.Sources.Lines.Single();
        var price = line.Price! with { UnitPrice = "29", Reference = line.Price!.Reference with { Version = "2", Digest = Digest("再谈新价") } };
        await q.Host.Change(h.Db, q.Host.Sources with { Lines = [line with { Price = price }] });
        var lines = q.Body.Lines.Select(x => x with { UnitPrice = "29", PriceRef = price.Reference }).ToArray();
        var saved = await SaveOffer(q with { Created = draft, Body = q.Body with { Lines = lines } });
        // 工程结论精确绑定正文摘要，改价后不能沿用原版的结论。
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical }));
        Assert.Equal("OBJECT_FORBIDDEN", stale.Message);
        var selected = await owner.SelectAsync(f.Root, saved.ETag, saved.State.Body);
        var finding = new EngineeringQuoteFindingV1(selected.Subject, q.Technical.Policy, q.Clock.Now.AddHours(2),
            "NOT_APPLICABLE", null, null);
        var proof = await RealEngineering(h, q.Clock).SubmitAsync(new(Guid.NewGuid(), q.Technical.Finding, "新价重新核验", Finding: finding));
        var review = await owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical with { Finding = proof.Reference } });
        var seal = await f.Fixture.Approve(review);
        Assert.Equal(2, seal.State.VersionNo);
        Assert.Equal(1, seal.State.Version!.Content.ParentVersion);
        Assert.NotEqual(first.State.Version!.Content.Totals.Net, seal.State.Version.Content.Totals.Net);
        Assert.Equal(refusal, await owner.RecoverCommand(refusal.CommandKey, default));
        Assert.Equal(Digest(first.State), Digest((await owner.ReadAsync(f.Root, 1)).State));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Withdraw_then_issue_and_accept_successor_preserves_first_history()
    {
        await using var h = await Seed();
        var templates = new TemplateFixture();
        var first = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), templates);
        var q = first.Fixture.Quote;
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "control");
        var withdraw = AcceptanceApi(q.Owner, Guid.NewGuid(), first.Issued.IssuedTag);
        var stop = AcceptanceData<QuoteActionReceiptV1>(withdraw,
            await withdraw.Withdraw(q.Root, 1, new("撤回原报价后重新协商"), default));
        Assert.Equal("WITHDRAWN", stop.Status);
        var control = await q.Owner.ControlHistory(q.Root, 1, default);
        Assert.Equal(stop, Assert.Single(await q.Owner.CustomerHistory(q.Root, 1, default)));

        var next = AcceptanceApi(q.Owner, Guid.NewGuid(), first.Fixture.Seal.ETag);
        var start = AcceptanceData<QuoteActionReceiptV1>(next, await next.Negotiate(q.Root, 1, new("重新协商"), default));
        var draft = await q.Owner.ReadAsync(q.Root);
        Assert.Equal(start.DraftTag, draft.ETag);
        var saved = await SaveOffer(q with { Created = draft });
        var review = await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var seal = await first.Fixture.Approve(review);
        Assert.Equal(2, seal.State.VersionNo);
        Assert.Equal(1, seal.State.Version!.Content.ParentVersion);

        var list = DocumentController(q, Guid.NewGuid(), seal.ETag, templates);
        var options = DocumentData<QuoteTemplateReadV1>(await list.Templates(q.Root, new(2), default), list);
        var preview = DocumentController(q, Guid.NewGuid(), options.ControlTag, templates);
        var plan = DocumentData<QuotePreviewCheckV1>(await preview.IssuePreview(q.Root, 2,
            new(options.Templates.Single(), options.PreviousPlanId, false), default), preview).Plan!;
        var issue = DocumentController(q, Guid.NewGuid(), plan.ControlTag, templates);
        var issued = DocumentData<QuoteIssuedV1>(await issue.Issue(q.Root, 2, IssueInput(plan), default), issue);
        Assert.NotEqual(first.Issued.DocumentId, issued.DocumentId);
        var doc = DocumentData<QuotePublicDocumentV1>(await issue.VersionDocument(q.Root, 2, default), issue);
        var basis = QuoteAcceptanceStoreV1.Basis(seal.State.Version, doc);
        // 仅模拟客户对第二版签发文件的独立整版答复。
        var source = new CustomerReply(new(new("CustomerEvidenceOwner", Guid.NewGuid(), "1", Digest(basis), "ACCEPT"),
            basis, Guid.NewGuid(), "ACCEPT", "WHOLE_VERSION", false, issued.IssuedAt, issued.IssuedAt));
        var owner = DirectOwner(h, first.Fixture with { Seal = seal }, evidence: source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), issued.IssuedTag);
        var read = AcceptanceData<QuoteEvidenceReadV1>(c, await c.Evidence(q.Root, new(2, source.Value!.Reference.Id), default));
        var decision = AcceptanceData<QuoteAcceptancePlanV1>(c, await c.Preview(q.Root, 2, new(read), default));
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(q.Root, 2, decision.Request, default));
        Assert.Equal((2L, "ACCEPTED"), (accepted.VersionNo, accepted.Status));
        Assert.Equal(accepted, Assert.Single(await owner.CustomerHistory(q.Root, 2, default)));
        Assert.Equal(Digest(first.Fixture.Seal.State), Digest((await owner.ReadAsync(q.Root, 1)).State));
        Assert.Equal(control, await owner.ControlHistory(q.Root, 1, default));
        Assert.Equal(stop, Assert.Single(await owner.CustomerHistory(q.Root, 1, default)));
        Assert.Equal(stop, await owner.RecoverCommand(stop.CommandKey, default));
        Assert.Equal(first.Issued, await owner.RecoverCommand(first.Issued.CommandKey, default));
    }

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Acceptance_wins_before_withdrawal() => AcceptanceWithdrawal(true);

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Withdrawal_wins_before_acceptance() => AcceptanceWithdrawal(false);

    private async Task AcceptanceWithdrawal(bool acceptFirst)
    {
        var hold = new HoldUseCommit();
        await using var h = await Seed(hold);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "control");
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var lead = DirectOwner(h, f.Fixture, evidence: f.Source);
        var follow = DirectOwner(h with { Db = other }, f.Fixture, evidence: f.Source);
        var accept = AcceptanceApi(acceptFirst ? lead : follow, Guid.NewGuid(), f.Issued.IssuedTag);
        var stop = AcceptanceApi(acceptFirst ? follow : lead, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, accept);
        Task<IActionResult> Accept() => accept.Accept(f.Root, 1, plan.Request, default);
        Task<IActionResult> Withdraw() => stop.Withdraw(f.Root, 1, new("公司撤回报价"), default);
        hold.Enabled = true;
        var first = acceptFirst ? Accept() : Withdraw();
        Task<IActionResult> second;
        try
        {
            if (await Task.WhenAny(hold.Staged.Task, first) == first) await first;
            Assert.True(hold.Staged.Task.IsCompleted);
            second = acceptFirst ? Withdraw() : Accept();
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "transactionid");
        }
        finally { hold.Release.TrySetResult(); }
        var saved = AcceptanceData<JsonElement>(acceptFirst ? accept : stop, await first);
        Assert.Equal(acceptFirst ? "ACCEPTED" : "WITHDRAWN", saved.GetProperty("status").GetString());
        var rejected = Assert.IsType<ObjectResult>(await second);
        Assert.True(rejected.StatusCode is 409 or 412, JsonSerializer.Serialize(rejected.Value));
        if (acceptFirst)
        {
            var company = AcceptanceApi(lead, Guid.NewGuid(), saved.GetProperty("controlTag").GetString()!);
            Assert.Contains("CUSTOMER_REVOCATION_REQUIRED",
                AcceptanceRefusal(company, await company.Withdraw(f.Root, 1, new("公司撤回报价"), default), 409));
        }
        else
        {
            var check = AcceptanceData<QuoteAcceptanceCheckV1>(accept, await accept.Check(f.Root, 1, plan.Request, default));
            Assert.Equal("ACCEPTANCE_PLAN_SUPERSEDED", check.Reason);
        }
        Assert.Equal(acceptFirst ? 2 : 1, await UseReceiptCount(h));
    }


    [CurrentPermissionPostgresFact]
    public Task WP0411B_Seal_first_refuses_issued_predecessor_then_withdraws() => WithdrawSealRace(false);

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Withdrawal_first_allows_approved_successor_to_seal() => WithdrawSealRace(true);

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Unproven_alone_cannot_replace_but_later_customer_revocation_can()
    {
        // 只在独立库模拟丙段追加的未证事实。产品迁移仍只允许 Fact1，不提供更正入口。
        var database = await server.CreateIsolatedDatabaseAsync();
        var visibility = new IncompleteAdoptions();
        await using var h = await SeedForDatabase(database, [visibility]);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var q = f.Fixture.Quote;
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var input = (await AcceptancePlan(f, c)).Request;
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, input, default));
        var vault = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
        var tag = $"\"QTN-CONTROL:{f.Root:D}:1:4\"";
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var prior = await vault.Control(f.Root, 1, false, default) ?? throw new InvalidOperationException();
            var withdrawn = prior with { Revision = 4, Status = "WITHDRAWN", ETag = tag };
            var second = first.Fact with { Revision = 2, Status = "UNPROVEN", Digest = Digest(new { first.Fact, Reason = "模拟未证" }) };
            var bytes = vault.Seal($"control/{f.Root:D}/1/4", withdrawn);
            var fact = vault.Seal($"accept-fact/{first.DecisionId:D}/2", second);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                ALTER TABLE cp6_quote_v1.acceptance_facts
                    DROP CONSTRAINT acceptance_facts_status_check, DROP CONSTRAINT acceptance_facts_fact_revision_check;
                INSERT INTO cp6_quote_v1.acceptance_facts VALUES
                    ({h.Tenant},{f.Root},1,{first.DecisionId},2,'UNPROVEN',{fact});
                INSERT INTO cp6_quote_v1.controls VALUES ({h.Tenant},{f.Root},1,4,'WITHDRAWN',{bytes})
                """);
            await new QuoteAcceptanceStoreV1(h.Db, ScopeEnvironment, vault).ClearActive(first, default);
            await tx.CommitAsync();
        }
        var next = AcceptanceApi(owner, Guid.NewGuid(), f.Fixture.Seal.ETag);
        var start = AcceptanceData<QuoteActionReceiptV1>(next, await next.Negotiate(f.Root, 1, new("协商新条件"), default));
        var draft = await owner.ReadAsync(f.Root);
        Assert.Equal(start.DraftTag, draft.ETag);
        var saved = await SaveOffer(q with { Created = draft });
        var review = await owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Fixture.Approve(review));
        Assert.Equal("ACCEPTANCE_TERMINATION_UNPROVEN", denied.Message);
        var approved = await owner.ReadAsync(f.Root);
        Assert.Equal("APPROVED", approved.State.Phase);
        Assert.Equal(1, approved.State.VersionNo);
        var cancel = AcceptanceApi(owner, Guid.NewGuid(), tag);
        f.Source.Reply("REVOKE_ACCEPTANCE", first.RecordedAt.AddTicks(10));
        var request = (await AcceptancePlan(f, cancel)).Request;
        var stop = AcceptanceData<QuoteActionReceiptV1>(cancel, await cancel.Accept(f.Root, 1, request, default));
        Assert.Equal("WITHDRAWN", stop.Status);
        visibility.Hide = true;
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => SealOffer(q, approved));
        Assert.Equal("QUOTE_ADOPTIONS_UNPROVEN", missing.Message);
        visibility.Hide = false;
        Assert.Equal(2, (await SealOffer(q, approved)).State.VersionNo);
        Assert.Equal(first, await owner.RecoverCommand(first.CommandKey, default));
        Assert.Equal(stop, await owner.RecoverCommand(stop.CommandKey, default));
    }

    private sealed class IncompleteAdoptions : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        internal bool Hide;
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>>
            ReaderExecutingAsync(System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
                Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
                CancellationToken ct = default)
        {
            if (Hide && command.CommandText.Contains("count(*)") && command.CommandText.Contains("object_ids[3]") &&
                command.Parameters.Cast<System.Data.Common.DbParameter>().Any(p => p.Value as string == "Main.Erp.QuoteSources.v1"))
                command.CommandText = command.CommandText.Replace("count(*)", "0::bigint");
            return ValueTask.FromResult(result);
        }
    }

    private sealed class BeforeSuccessor : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        internal bool Armed;
        internal Action? AfterRoot;
        internal readonly TaskCompletionSource Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> NonQueryExecutedAsync(System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData, int result, CancellationToken ct = default)
        {
            if (AfterRoot != null && command.Parameters.Cast<System.Data.Common.DbParameter>().Any(p =>
                p.Value is string address && address.StartsWith("formal-quote/") && address.Contains("/root/")))
            {
                AfterRoot();
                AfterRoot = null;
            }
            if (Armed && command.Parameters.Cast<System.Data.Common.DbParameter>().Any(p =>
                p.Value is string address && address.StartsWith("formal-quote/") && address.Contains("/offer-business/")))
            {
                Armed = false;
                Held.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            }
            return result;
        }
    }

    private async Task WithdrawSealRace(bool withdrawFirst)
    {
        var hold = new BeforeSuccessor();
        await using var h = await Seed(hold);
        var initial = true;
        async Task<QuoteReceiptV1> Prepare(DemoQuote q, QuoteReceiptV1 approved)
        {
            if (!initial) return approved;
            initial = false;
            return await SealOffer(q, approved);
        }
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: Prepare), new());
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "control");
        var q = f.Fixture.Quote;
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        var saved = await SaveOffer(q with { Created = draft });
        var review = await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var approved = await f.Fixture.Approve(review);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var follow = DirectOwner(h with { Db = other }, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(withdrawFirst ? q.Owner : follow, Guid.NewGuid(), f.Issued.IssuedTag);
        Task<IActionResult> Stop() => c.Withdraw(f.Root, 1, new("终结尚未接受的报价"), default);
        Task<QuoteReceiptV1> Seal() => SealOffer(q with { Owner = withdrawFirst ? follow : q.Owner }, approved);
        var clock = q.Clock.Now;
        // 封存先取锁时让原版在根内越过期限。到期不能替代真实的撤回。
        if (!withdrawFirst) hold.AfterRoot = () => q.Clock.Now = f.Fixture.Seal.State.Body.ValidUntilUtc!.Value.AddSeconds(1);
        hold.Armed = true;
        var stop = withdrawFirst ? Stop() : null;
        var seal = withdrawFirst ? null : Seal();
        Task lead = (Task?)stop ?? seal!;
        try
        {
            if (await Task.WhenAny(lead, hold.Held.Task) == lead) await lead;
            Assert.True(hold.Held.Task.IsCompleted);
            stop ??= Stop();
            seal ??= Seal();
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "");
        }
        finally { hold.Release.TrySetResult(); }
        Assert.Equal("WITHDRAWN", AcceptanceData<QuoteActionReceiptV1>(c, await stop).Status);
        if (!withdrawFirst)
        {
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => seal);
            Assert.Equal("QUOTE_WITHDRAWAL_REQUIRED", failure.Message);
            Assert.True(q.Clock.Now > f.Fixture.Seal.State.Body.ValidUntilUtc);
            q.Clock.Now = clock;
            Assert.Equal(approved.ETag, (await q.Owner.ReadAsync(f.Root)).ETag);
            seal = Seal();
        }
        Assert.Equal(2, (await seal).State.VersionNo);
    }

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Two_orders_before_stop_keep_original_responsibility() => AdoptionRace(true);

    [CurrentPermissionPostgresFact]
    public Task WP0411B_Stop_before_second_adoption_blocks_effect_even_without_delivery() => AdoptionRace(false);

    private sealed class MissingSecondImpact : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        internal int Count;
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations") &&
                command.Parameters.Cast<System.Data.Common.DbParameter>().Any(p => p.Value as string == "Main.Erp.OrderSourceStopped.v1")
                && ++Count == 2)
                return ValueTask.FromResult(Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>.SuppressWithResult(1));
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411B_Second_impact_missing_rolls_back_stop_then_preserves_each_simulated_order()
    {
        var fault = new MissingSecondImpact();
        await using var h = await Seed(fault);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        var protection = f.Fixture.Quote.Protection;
        var vault = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", protection);
        var sources = new QuoteFactImpactV1(h.Db, ScopeEnvironment, vault);
        var orders = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var order in orders)
        {
            // 订单、采用回执、已占配额都是隔离样本，只有报价门和停止影响走正式逻辑。
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var current = await sources.HoldCurrent(new(h.Db, ScopeEnvironment, "REAL", protection), first, default);
            Assert.NotNull(current);
            var receipt = Guid.NewGuid();
            var allocation = Guid.NewGuid();
            var originals = new
            {
                order = new { id = order, state = "DRAFT", first.QuoteId, first.VersionNo },
                receipt = new { id = receipt, first.DecisionId, first.Fact, first.UseKey },
                allocation = new { id = allocation, state = "COMMITTED", quantity = "0.5000" }
            };
            var digest = Digest(originals);
            await new MainOwnerOperationJournalV1(h.Db).Store("Fixture.QuoteOrders", "SIMULATED/1", order, h.User,
                MainOwnerOperationJournalV1.Encode(originals), originals, [order, receipt, allocation], new { digest }, default);
            var use = new QuoteFactImpactV1.Use(order, receipt, allocation, digest);
            await sources.Append(current with { Revision = current.Revision + 1, Orders = [.. current.Orders, use] }, h.User, default);
            await tx.CommitAsync();
        }
        async Task<string[]> Originals() => await h.Db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant} AND owner='Fixture.QuoteOrders' ORDER BY operation_id
            """).ToArrayAsync();
        var before = await Originals();
        Assert.Equal(2, before.Length);
        f.Source.Reply("REVOKE_ACCEPTANCE", first.RecordedAt.AddTicks(10));
        var stop = AcceptanceApi(owner, Guid.NewGuid(), first.ControlTag);
        var input = (await AcceptancePlan(f, stop)).Request;
        Assert.Contains("TECHNICAL_RETRY", AcceptanceRefusal(stop, await stop.Accept(f.Root, 1, input, default), 503));
        Assert.Equal(2, fault.Count);
        Assert.Equal("ACCEPTED", (await owner.ControlHistory(f.Root, 1, default)).Status);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.active_acceptances WHERE tenant_id={h.Tenant} AND decision_id={first.DecisionId})
              AND NOT EXISTS(SELECT FROM cp6_quote_v1.customer_decisions WHERE tenant_id={h.Tenant} AND action<>'ACCEPT')
              AND NOT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                AND owner IN ('Main.Erp.OrderSourceStopped.v1','Main.Erp.QuoteAction.v1')) AS "Value"
            """).SingleAsync());
        Assert.Equal(before, await Originals());
        var result = AcceptanceData<QuoteActionReceiptV1>(stop, await stop.Accept(f.Root, 1, input, default));
        Assert.Equal("WITHDRAWN", result.Status);
        Assert.Equal(before, await Originals());
        Assert.Equal(4, fault.Count);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    private async Task AdoptionRace(bool adoptFirst)
    {
        var hold = new HoldUseCommit();
        await using var h = await Seed(hold);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        var first = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        f.Source.Reply("REVOKE_ACCEPTANCE", first.RecordedAt.AddTicks(10));
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var second = DirectOwner(h with { Db = other }, f.Fixture, evidence: f.Source);
        var stop = AcceptanceApi(adoptFirst ? second : owner, Guid.NewGuid(), first.ControlTag);
        var input = (await AcceptancePlan(f, stop)).Request;
        // H07 尚未实施。隔离库模拟两份真实持久的来源原件，写方和停止方共享产品的报价根与同步判断。
        QuoteFactImpactV1 Sources(CP6Context db) => new(db, ScopeEnvironment, new(db, ScopeEnvironment, "REAL", f.Fixture.Quote.Protection));
        async Task<bool> Adopt(CP6Context db, Guid order)
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var sources = Sources(db);
            var held = await sources.HoldCurrent(new(db, ScopeEnvironment, "REAL", f.Fixture.Quote.Protection), first, default);
            if (held == null) return false;
            var item = new QuoteFactImpactV1.Use(order, Guid.NewGuid(), Guid.NewGuid(), Digest(new { order, first.Fact }));
            await sources.Append(held with { Revision = held.Revision + 1, Orders = [.. held.Orders, item] }, h.User, default);
            await tx.CommitAsync();
            return true;
        }
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Assert.True(await Adopt(other, a));
        async Task<string[]> Originals() => await observer.Database.SqlQuery<string>($"""
            SELECT encode(sha256(result_bytes),'hex') AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner='Main.Erp.QuoteSources.v1' ORDER BY operation_id
            """).ToArrayAsync();
        var before = await Originals();
        Assert.Equal(2, before.Length);
        hold.Enabled = true;
        Task<IActionResult> Revoke() => stop.Accept(f.Root, 1, input, default);
        var adopt = adoptFirst ? Adopt(h.Db, b) : null;
        var revoke = adoptFirst ? null : Revoke();
        Task lead = (Task?)adopt ?? revoke!;
        try
        {
            if (await Task.WhenAny(hold.Staged.Task, lead) == lead) await lead;
            Assert.True(hold.Staged.Task.IsCompleted);
            adopt ??= Adopt(other, b);
            revoke ??= Revoke();
            var blocker = ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
            await WaitForQuoteWriter(observer, blocker, ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID,
                adoptFirst ? "transactionid" : "advisory");
            Assert.True(await observer.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM pg_locks WHERE pid={blocker} AND locktype='advisory'
                    AND mode='ExclusiveLock' AND granted) AS "Value"
                """).SingleAsync());
        }
        finally { hold.Release.TrySetResult(); }
        var result = AcceptanceData<QuoteActionReceiptV1>(stop, await revoke);
        Assert.Equal(adoptFirst, await adopt);
        Assert.Equal("WITHDRAWN", result.Status);
        var after = await Originals();
        Assert.Equal(adoptFirst ? 3 : 2, after.Length);
        Assert.All(before, x => Assert.Contains(x, after));
        var impacts = await observer.Database.SqlQuery<Guid>($"""
            SELECT object_ids[4] AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner='Main.Erp.OrderSourceStopped.v1'
            """).ToArrayAsync();
        Assert.Equal((adoptFirst ? new[] { a, b } : new[] { a }).Order(), impacts.Order());
        Assert.False(await Adopt(other, Guid.NewGuid()));
        Assert.Equal(first, await owner.RecoverCommand(first.CommandKey, default));
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.Equal(result, AcceptanceData<QuoteActionReceiptV1>(stop, await Revoke()));
        var q = f.Fixture.Quote;
        var draft = await owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        var saved = await SaveOffer(q with { Created = draft });
        var review = await owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var refusal = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Fixture.Approve(review));
        Assert.Equal("QUOTE_SOURCE_IN_USE", refusal.Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Ordinary_member_whole_quote_recovery_history_and_revoke()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var group = "qa_group_" + Guid.NewGuid().ToString("N");
        var member = "qa_member_" + Guid.NewGuid().ToString("N");
        var grants = QuoteGroupGrants(group, member) + $"GRANT INSERT ON main_bp.use_receipts TO {group};" +
            $"GRANT DELETE ON cp6_quote_v1.active_acceptances TO {group};";
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await db.Database.OpenConnectionAsync();
        var change = $"SET ROLE {member}";
        await db.Database.ExecuteSqlRawAsync(change);
        try
        {
            var owner = DirectOwner(h with { Db = db }, f.Fixture, evidence: f.Source);
            var key = Guid.NewGuid();
            var c = AcceptanceApi(owner, key, f.Issued.IssuedTag);
            var plan = await AcceptancePlan(f, c);
            var body = plan.Request;
            var check = AcceptanceData<QuoteAcceptanceCheckV1>(c, await c.Check(f.Root, 1, body, default));
            Assert.Equal("NOT_OBSERVED", check.Knowledge);
            await AssertNoDecision(h);
            var result = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, body, default));
            if (Environment.GetEnvironmentVariable("WP0411_SAMPLES") is { } samples)
                await File.WriteAllTextAsync(Path.Combine(samples, "acceptance.json"),
                    JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
            Assert.Equal((key, "ACCEPTED", "PROVEN", 1L), (result.CommandKey, result.Status, result.Fact.Status, result.Fact.Revision));
            Assert.Equal(body, result.Request);
            Assert.Equal(result.DecisionId, result.Fact.DecisionId);
            Assert.NotEqual(f.Issued.DocumentId, result.DecisionId);
            Assert.Equal(result, AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, body, default)));
            var q = f.Fixture.Quote with { Owner = owner };
            var recovery = OfferController(q, key, f.Issued.IssuedTag);
            Assert.Equal(result, DocumentData<QuoteAcceptanceReceiptV1>(await recovery.Recover(key, default), recovery));
            recovery.Request.QueryString = new("?includeDecisions=true");
            Assert.Equal(result, Assert.Single(DocumentData<QuoteAcceptanceReceiptV1[]>(
                await recovery.History(f.Root, new(1), default), recovery)));
            var current = AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(f.Root, new(1), default));
            Assert.Equal(("KNOWN", "ACCEPTED", result.Fact), (current.Knowledge, current.Status, current.Fact));
            Assert.True(Hash(current.Proof));
            Assert.NotNull(current.ObservedAt);
            var changed = body with { Evidence = body.Evidence with { OccurredAt = body.Evidence.OccurredAt.AddSeconds(-1) } };
            Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(c, await c.Accept(f.Root, 1, changed, default), 409));
            c.Request.Headers.IfMatch = f.Issued.ControlTag;
            Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(c, await c.Accept(f.Root, 1, body, default), 409));
            var other = AcceptanceApi(owner, Guid.NewGuid(), f.Issued.IssuedTag);
            AcceptanceRefusal(other, await other.Accept(f.Root, 1, body, default), 409);
            Assert.Equal(2, await UseReceiptCount(h));
            Assert.True(await db.Database.SqlQuery<bool>($"""
                SELECT count(*)=1 AND NOT EXISTS (SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}) AS "Value"
                FROM cp6_quote_v1.customer_decisions d
                JOIN cp6_quote_v1.acceptance_facts f USING(tenant_id,quote_id,version_no,decision_id)
                JOIN cp6_quote_v1.active_acceptances a USING(tenant_id,quote_id,version_no,decision_id)
                JOIN cp6_quote_v1.controls c ON c.tenant_id=d.tenant_id AND c.quote_id=d.quote_id
                    AND c.version_no=d.version_no AND c.status='ACCEPTED'
                JOIN main_bp.use_receipts b ON b.tenant_id=d.tenant_id AND b.use_key=d.use_key
                JOIN cp6_main_owner_v1.operations o ON o.tenant_id=d.tenant_id AND o.owner='Main.Erp.QuoteAcceptance.v1'
                WHERE d.tenant_id={h.Tenant} AND d.decision_id={result.DecisionId} AND b.purpose='SALES_CONFIRM'
                    AND d.xmin=f.xmin AND d.xmin=a.xmin AND d.xmin=c.xmin AND d.xmin=b.xmin AND d.xmin=o.xmin
                """).SingleAsync());
            f.Source.Authorized = false;
            var unknown = AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(f.Root, new(1), default));
            Assert.Equal("UNKNOWN", unknown.Knowledge);
            Assert.Null(unknown.ObservedAt);
            Assert.Null(unknown.Proof);
            Assert.Equal(result, DocumentData<QuoteAcceptanceReceiptV1>(await recovery.Recover(key, default), recovery));
            var original = f.Source.Value!;
            f.Source.Value = original with { Reference = original.Reference with { Owner = "Other" } };
            AssertIssueHidden(recovery, await recovery.Recover(key, default));
            f.Source.Value = original;
            f.Source.Visible = false;
            AssertIssueHidden(recovery, await recovery.Recover(key, default));
            AssertIssueHidden(recovery, await recovery.Recover(Guid.NewGuid(), default));
            f.Source.Visible = f.Source.Authorized = true;
            f.Source.Reply("REVOKE_ACCEPTANCE", result.RecordedAt.AddTicks(10));
            var cancel = AcceptanceApi(owner, Guid.NewGuid(), result.ControlTag);
            var cancelPlan = await AcceptancePlan(f, cancel);
            var stopped = AcceptanceData<QuoteActionReceiptV1>(cancel, await cancel.Accept(f.Root, 1, cancelPlan.Request, default));
            Assert.Equal(stopped, await owner.RecoverCommand(stopped.CommandKey, default));
            Assert.Equal(new object[] { result, stopped }, await owner.CustomerHistory(f.Root, 1, default));
            f.Source.Visible = false;
            var hidden = Assert.IsType<ObjectResult>(await recovery.Recover(stopped.CommandKey, default));
            var empty = Assert.IsType<ObjectResult>(await recovery.Recover(Guid.NewGuid(), default));
            Assert.Equal(404, hidden.StatusCode);
            Assert.Equal(JsonSerializer.Serialize(empty.Value), JsonSerializer.Serialize(hidden.Value));
            var revoke = $"REVOKE {group} FROM {member}";
            await h.Db.Database.ExecuteSqlRawAsync(revoke);
            Assert.False(await db.Database.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,'cp6_quote_v1','USAGE') AS "Value"
                """).SingleAsync());
        }
        finally { await db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Evidence_mismatch_and_late_expiry_refused_but_draft_preserves_preview()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var q = f.Fixture.Quote;
        var tag = f.Issued.IssuedTag;
        var key = Guid.NewGuid();
        var missing = AcceptanceApi(q.Owner, key, tag);
        AcceptanceRefusal(missing, await missing.Evidence(f.Root, f.Query, default), 503);
        Assert.Equal("UNKNOWN", AcceptanceData<QuoteCurrentReadV1>(missing, await missing.Current(f.Root, new(1), default)).Knowledge);
        var c = AcceptanceApi(DirectOwner(h, f.Fixture, evidence: f.Source), key, tag);
        var plan = await AcceptancePlan(f, c);
        var body = plan.Request;
        var e = body.Evidence;
        var basis = e.Basis;
        foreach (var wrong in new QuoteCustomerEvidenceV1?[] {
            null, e with { Coverage = "PARTIAL" }, e with { Amended = true }, e with { Action = "REJECT" },
            e with { CustomerActor = Guid.Empty }, e with { OccurredAt = f.Issued.IssuedAt.AddSeconds(-1) },
            e with { Reference = e.Reference with { Owner = "Other" } }, e with { Reference = e.Reference with { Version = "" } },
            e with { Reference = e.Reference with { Digest = null! } }, e with { Reference = null! },
            e with { Basis = basis with { Customer = Guid.NewGuid() } }, e with { Basis = basis with { Legal = "OTHER" } },
            e with { Basis = basis with { CommercialContentDigest = Digest("改价") } },
            e with { Basis = basis with { Document = basis.Document with { DocumentId = Guid.NewGuid() } } },
            e with { Basis = basis with { Document = basis.Document with { VersionNo = 2 } } },
            e with { Basis = basis with { Document = basis.Document with { ByteLength = 1 } } },
            e with { Basis = basis with { Document = basis.Document with { Sha256 = Digest("其他文件") } } } })
        {
            f.Source.Value = wrong;
            var response = Assert.IsType<ObjectResult>(await c.Accept(f.Root, 1, body, default));
            Assert.True(response.StatusCode is 404 or 409 or 412 or 422, JsonSerializer.Serialize(response.Value));
        }
        f.Source.Value = e;
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, body with { Evidence = null! }, default), 422);
        f.Source.Held = false;
        Assert.IsType<ObjectResult>(await c.Accept(f.Root, 1, body, default));
        f.Source.Held = true;
        c.Request.Headers.IfMatch = tag.Replace(f.Root.ToString("D"), Guid.NewGuid().ToString("D"));
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, body, default), 412);
        c.Request.Headers.IfMatch = tag;
        var end = f.Fixture.Seal.State.Body.ValidUntilUtc!.Value;
        FormalQuoteOwnerV1.RequireAcceptanceWindow(f.Issued.IssuedAt, end, end.AddTicks(-1));
        Assert.Equal("QUOTE_EXPIRED", Assert.Throws<OrderPriceCorrectionException>(() =>
            FormalQuoteOwnerV1.RequireAcceptanceWindow(f.Issued.IssuedAt, end, end)).Message);
        // PostgreSQL 的时钟粒度为微秒。取第一个不早于原期限的可表示时点，不截短报价本身。
        var databaseEnd = end.AddTicks((10 - end.Ticks % 10) % 10);
        probe.FinalClock = databaseEnd;
        Assert.Contains("QUOTE_EXPIRED", AcceptanceRefusal(c, await c.Accept(f.Root, 1, body, default), 409));
        probe.FinalClock = null;
        probe.Late = () => probe.FinalClock = databaseEnd;
        var late = Assert.IsType<ObjectResult>(await c.Accept(f.Root, 1, body, default));
        Assert.True(late.StatusCode is 409 or 412);
        Assert.NotNull(probe.FinalClock);
        probe.FinalClock = null;
        probe.Late = () => f.Source.Authorized = false;
        Assert.IsType<ObjectResult>(await c.Accept(f.Root, 1, body, default));
        Assert.False(f.Source.Authorized);
        probe.Late = null;
        f.Source.Authorized = true;
        await AssertNoDecision(h);
        // 后继草稿尚未封存，原版控制和已核实的整版预览仍有效，不能据此结束原编号。
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        Assert.Equal("NOT_OBSERVED", AcceptanceData<QuoteAcceptanceCheckV1>(c, await c.Check(f.Root, 1, body, default)).Knowledge);
        await AssertNoDecision(h);
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, body, default));
        Assert.Equal(body, accepted.Request);
        Assert.Equal(draft.ETag, (await q.Owner.ReadAsync(f.Root)).ETag);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Draft_keeps_issued_version_available_for_evidence_acceptance_and_history()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var q = f.Fixture.Quote;
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        Assert.Equal(("DRAFT", 1L), (draft.State.Phase, draft.State.VersionNo));
        // 在整版接受占用同版 SALES_CONFIRM 之前，单独核实独立伙伴用途仍要求当前工作头。
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, DirectCommand(f.Fixture, "ACCEPT")));
        Assert.Equal("QUOTE_STALE", stale.Message);
        await AssertNoDecision(h);
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var key = Guid.NewGuid();
        var c = AcceptanceApi(owner, key, f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        Assert.Equal(f.Issued.IssuedTag, plan.ControlTag);
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default));
        Assert.Equal(1L, accepted.VersionNo);
        Assert.Equal(draft.ETag, (await q.Owner.ReadAsync(f.Root)).ETag);
        var recovery = OfferController(q with { Owner = owner }, key, f.Issued.IssuedTag);
        Assert.Equal(accepted, DocumentData<QuoteAcceptanceReceiptV1>(await recovery.Recover(key, default), recovery));
        recovery.Request.QueryString = new("?includeDecisions=true");
        Assert.Equal(accepted, Assert.Single(DocumentData<QuoteAcceptanceReceiptV1[]>(
            await recovery.History(f.Root, new(1), default), recovery)));
        var current = AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(f.Root, new(1), default));
        Assert.Equal(("KNOWN", "ACCEPTED", accepted.Fact), (current.Knowledge, current.Status, current.Fact));
        // 接受不改变工作稿，但原承诺未终结时，后继即使审批通过也不能封存。
        var saved = await SaveOffer(q with { Created = draft });
        var review = await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Fixture.Approve(review));
        Assert.Equal("ACCEPTANCE_TERMINATION_UNPROVEN", denied.Message);
        Assert.Equal(accepted.Fact, AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(f.Root, new(1), default)).Fact);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Newer_seal_rejects_old_and_new_previews_even_if_old_control_is_issued()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var q = f.Fixture.Quote;
        var c = AcceptanceApi(DirectOwner(h, f.Fixture, evidence: f.Source), Guid.NewGuid(), f.Issued.IssuedTag);
        var read = AcceptanceData<QuoteEvidenceReadV1>(c, await c.Evidence(f.Root, f.Query, default));
        var plan = AcceptanceData<QuoteAcceptancePlanV1>(c, await c.Preview(f.Root, 1, new(read), default));
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        var saved = await SaveOffer(q with { Created = draft });
        var review = await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical });
        Assert.Equal("QUOTE_WITHDRAWAL_REQUIRED",
            (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Fixture.Approve(review))).Message);
        // 在隔离库用原件存储模拟旧数据中的已封后继，刻意保留 V1 的 ISSUED 控制。
        var approved = await q.Owner.ReadAsync(f.Root);
        Assert.Equal("APPROVED", approved.State.Phase);
        await q.Authority.ExecuteAsync(FormalQuoteOwnerV1.Resource, "version.seal", true, async (access, ct) =>
        {
            var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
            await store.Hold("root", q.Root, ct);
            var first = f.Fixture.Seal.State.Version!;
            var content = first.Content with { VersionNo = 2, ParentVersion = 1, Review = approved.State.Review! };
            var state = approved.State with { Revision = approved.State.Revision + 1, Phase = "SEALED", VersionNo = 2,
                ParentDigest = Digest(approved.State), Version = first with { Content = content, Digest = Digest(content) } };
            var seal = await store.Append(access, q.Command(approved, "SEAL"), state, DateTimeOffset.UtcNow, ct);
            var offers = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
            return await offers.StoreSeal(QuoteIssueStoreV1.Subject(approved.State, first), seal, ct);
        });
        Assert.Equal(2L, (await q.Owner.ReadAsync(f.Root)).State.VersionNo);
        Assert.Contains("QUOTE_STALE", AcceptanceRefusal(c, await c.Evidence(f.Root, f.Query, default), 412));
        Assert.Contains("QUOTE_STALE", AcceptanceRefusal(c, await c.Preview(f.Root, 1, new(read), default), 412));
        Assert.Contains("QUOTE_STALE", AcceptanceRefusal(c, await c.Accept(f.Root, 1, plan.Request, default), 412));
        var terminal = AcceptanceData<QuoteAcceptanceCheckV1>(c, await c.Check(f.Root, 1, plan.Request, default));
        Assert.Equal(("REJECTED", "ACCEPTANCE_PLAN_SUPERSEDED"), (terminal.Knowledge, terminal.Reason));
        await AssertNoDecision(h);
        f.Source.Reply("REJECT", f.Issued.IssuedAt);
        var late = (await AcceptancePlan(f, c)).Request;
        var stopped = AcceptanceData<QuoteActionReceiptV1>(c, await c.Accept(f.Root, 1, late, default));
        Assert.Equal("REJECTED", stopped.Status);
        Assert.Equal(2, (await q.Owner.ReadAsync(f.Root)).State.VersionNo);
        Assert.Equal("DRAFT", (await q.Owner.ControlHistory(f.Root, 2, default)).Status);
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public Task WP0411A2_Draft_commits_before_waiting_acceptance() => DraftAcceptanceRace(true);

    [CurrentPermissionPostgresFact]
    public Task WP0411A2_Acceptance_commits_before_waiting_draft() => DraftAcceptanceRace(false);

    private async Task DraftAcceptanceRace(bool draftFirst)
    {
        var hold = new HoldUseCommit();
        await using var h = await Seed(hold);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var q = f.Fixture.Quote;
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var first = DirectOwner(h, f.Fixture, evidence: f.Source);
        var second = DirectOwner(h with { Db = other }, f.Fixture, evidence: f.Source);
        var c = AcceptanceApi(draftFirst ? second : first, Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        Task<QuoteReceiptV1> Revise() => (draftFirst ? first : second).ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        Task<IActionResult> Accept() => c.Accept(f.Root, 1, plan.Request, default);
        hold.Enabled = true;
        var draft = draftFirst ? Revise() : null;
        var acceptance = draftFirst ? null : Accept();
        Task leading = (Task?)draft ?? acceptance!;
        try
        {
            if (await Task.WhenAny(hold.Staged.Task, leading) == leading) await leading;
            Assert.True(hold.Staged.Task.IsCompleted);
            draft ??= Revise();
            acceptance ??= Accept();
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "transactionid");
        }
        finally { hold.Release.TrySetResult(); }
        var revised = await draft;
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c, await acceptance);
        Assert.Equal(("DRAFT", 1L), (revised.State.Phase, revised.State.VersionNo));
        Assert.Equal(revised.ETag, (await q.Owner.ReadAsync(f.Root)).ETag);
        var current = AcceptanceData<QuoteCurrentReadV1>(c, await c.Current(f.Root, new(1), default));
        Assert.Equal(("KNOWN", "ACCEPTED", accepted.Fact), (current.Knowledge, current.Status, current.Fact));
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Frozen_customer_after_preview_and_unreadable_version_do_not_disclose_or_commit()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var c = AcceptanceApi(DirectOwner(h, f.Fixture, evidence: f.Source), Guid.NewGuid(), f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        var ws = UseWorkspace(h, h.Db, f.Fixture.Quote.Protection);
        await ApplyUseStatus(ws, await PrepareUseStatus(ws, f.Fixture.Quote.Body.Customer!.Id, "FROZEN"), Guid.NewGuid());
        var refused = Assert.IsType<ObjectResult>(await c.Accept(f.Root, 1, plan.Request, default));
        Assert.Contains("BP_FROZEN", JsonSerializer.Serialize(refused.Value));
        var missing = AcceptanceRefusal(c, await c.Evidence(f.Root, f.Query with { VersionNo = 9 }, default), 404);
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "customer.evidence.read")
            .ExecuteDeleteAsync() > 0);
        Assert.Equal(missing, AcceptanceRefusal(c, await c.Evidence(f.Root, f.Query, default), 404));
        Assert.Equal(missing, AcceptanceRefusal(c, await c.Accept(f.Root, 1, plan.Request, default), 404));
        await AssertNoDecision(h);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Concurrent_acceptance_returns_one_fact()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var second = DirectOwner(h with { Db = db }, f.Fixture, evidence: f.Source);
        var firstKey = Guid.NewGuid();
        var otherKey = Guid.NewGuid();
        var a = AcceptanceApi(owner, firstKey, f.Issued.IssuedTag);
        var b = AcceptanceApi(second, otherKey, f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, a);
        var result = await Task.WhenAll(a.Accept(f.Root, 1, plan.Request, default), b.Accept(f.Root, 1, plan.Request, default));
        var winner = Assert.Single(result.OfType<OkObjectResult>());
        Assert.Single(result.OfType<ObjectResult>(), r => r.StatusCode is 409 or 412);
        var receipt = AcceptanceData<QuoteAcceptanceReceiptV1>(a, winner);
        Assert.Equal(receipt, await owner.RecoverCommand(receipt.CommandKey, default));
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Command_cut_excludes_uncommitted_subtransactions_and_reacquires_root()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var first = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection);
        var second = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var read = await observer.Database.BeginTransactionAsync();
        var monitor = new MainOwnerOperationJournalV1(observer);
        var journal = new MainOwnerOperationJournalV1(h.Db);
        foreach (var reverse in new[] { false, true })
        {
            probe.Order.Clear();
            var (left, right) = reverse ? (second, first) : (first, second);
            var id = Guid.NewGuid();
            const string owner = "Main.Erp.QuoteAcceptance.v1";
            await using var write = await h.Db.Database.BeginTransactionAsync();
            await write.CreateSavepointAsync("before");
            await left.Hold("root", f.Quote.Root, default);
            await right.Hold("root", f.Quote.Root, default);
            Assert.Equal(1, probe.Order.Count(item => item == "报价"));
            await write.CreateSavepointAsync("record");
            await journal.Store(owner, "QTN-ACCEPTANCE/1", id, h.User, [1], new { original = id },
                [f.Quote.Root, ScopeEnvironment, Guid.NewGuid(), Guid.NewGuid()], new { action = "ACCEPT" }, default);
            async Task Uncommitted()
            {
                Assert.NotNull(await journal.Read(owner, id, default));
                Assert.Null(await EngineeringQuoteStoreV1.CommittedCut(h.Db, default));
                Assert.Null(await monitor.ReadCommitted(owner, id, default));
            }
            await Uncommitted();
            await write.ReleaseSavepointAsync("record");
            await Uncommitted();
            await write.RollbackToSavepointAsync("before");
            Assert.Null(await journal.Read(owner, id, default));
            Assert.NotNull(await EngineeringQuoteStoreV1.CommittedCut(h.Db, default));
            await right.Hold("root", f.Quote.Root, default);
            await left.Hold("root", f.Quote.Root, default);
            Assert.Equal(2, probe.Order.Count(item => item == "报价"));
            await write.RollbackAsync();
            Assert.Null(await monitor.ReadCommitted(owner, id, default));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A4_Acceptance_pins_selected_rate_and_rejects_a_replaced_timeline()
    {
        await using var h = await Seed();
        var board = await FxSetup(h, "qtn-acceptance", legal: DirectLegal);
        await using var host = board.Host;
        var root = await FxCreate(board, "SIM-A");
        await FxPublish(board, root);
        var store = new FxPublicationStoreV1(h.Db, board.Ledger);
        var rate = await store.Latest<FxVersion>(root, "RATE", null, default);
        Assert.NotNull(rate);
        var reference = new QuoteRefV1("FIN-FX-01", rate.Id, rate.Sequence,
            MainOwnerOperationJournalV1.Digest(BusinessPartnerWorkspaceV1.Canonical(rate)), "RATE_VERSION");
        var basis = new QuoteFxBasisV1(root, reference, rate.Content.Rate, "CNY", "USD", GlBusinessDay.AddDays(3));
        var scope = new ManufacturingFinanceScopeV1(h.Db, ScopeEnvironment.ToString("D"));
        var context = await scope.IssueContextAsync(board.Ledger, h.User, default);
        var fx = new DirectFx(basis, new(h, context), new(h.Db, null!, scope));
        var f = await DirectSeal(h, fx: fx, saveOffer: SaveOffer, sealOffer: SealOffer);
        var offer = await PublishOffer(h, f, new());
        var owner = DirectOwner(h, f, fx.Ledger, evidence: offer.Source, rates: fx.Owner);
        var c = AcceptanceApi(owner, Guid.NewGuid(), offer.Issued.IssuedTag);
        var plan = await AcceptancePlan(offer, c);
        var originals = new QuoteAcceptanceStoreV1(h.Db, ScopeEnvironment, new(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection));
        var held = await originals.ReadPlan(h.User, offer.Root, 1, plan.Request.PlanId, default);
        Assert.Equal(basis, held.Fx);
        await board.Maker.Write($"/rates/{root}/revisions", FxInput(await FxHead(board.Maker, root),
            new { draft = FxContent(GlBusinessDay.AddDays(2), false, "0.000000000001") }));
        await FxPublish(board, root);
        var response = AcceptanceRefusal(c, await c.Accept(offer.Root, 1, plan.Request, default), 412);
        Assert.Contains("QUOTE_RATE_CHANGED", response);
        Assert.Equal(held, await originals.ReadPlan(h.User, offer.Root, 1, plan.Request.PlanId, default));
        await AssertNoDecision(h);
        Assert.Equal(0L, await UseCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Commit_loss_40001_and_duplicate_have_one_decision()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, f.Fixture, evidence: f.Source);
        var key = Guid.NewGuid();
        var c = AcceptanceApi(owner, key, f.Issued.IssuedTag);
        var plan = await AcceptancePlan(f, c);
        probe.Armed = true;
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN", AcceptanceRefusal(c, await c.Accept(f.Root, 1, plan.Request, default), 503));
        Assert.Equal(2, probe.Attempts);
        var prior = Assert.IsType<QuoteAcceptanceReceiptV1>(await owner.RecoverCommand(key, default));
        Assert.Equal(prior, AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(f.Root, 1, plan.Request, default)));
        Assert.Equal(2, await UseReceiptCount(h));
    }
}
