using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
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
        public async Task<QuoteEvidenceObservationV1?> ReadAsync(CP6Context context, NpgsqlTransaction transaction,
            QuoteEvidenceLookupV1 request, bool hold, CancellationToken ct)
        {
            Assert.Same(context.Database.GetDbConnection(), transaction.Connection);
            Assert.Equal(context.CurrentTenantId, request.Tenant);
            Assert.NotEqual(Guid.Empty, request.Actor);
            if (!Visible || Value == null || request.EvidenceId != originalId) return null;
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
    public async Task WP0411A2_Ordinary_member_whole_quote_recovery_history_and_revoke()
    {
        await using var h = await Seed();
        var f = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var group = "qa_group_" + Guid.NewGuid().ToString("N");
        var member = "qa_member_" + Guid.NewGuid().ToString("N");
        var grants = QuoteGroupGrants(group, member) + $"GRANT INSERT ON main_bp.use_receipts TO {group};";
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
            f.Source.Visible = false;
            AssertIssueHidden(recovery, await recovery.Recover(key, default));
            AssertIssueHidden(recovery, await recovery.Recover(Guid.NewGuid(), default));
            var revoke = $"REVOKE {group} FROM {member}";
            await h.Db.Database.ExecuteSqlRawAsync(revoke);
            Assert.False(await db.Database.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,'cp6_quote_v1','USAGE') AS "Value"
                """).SingleAsync());
        }
        finally { await db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0411A2_Evidence_mismatch_late_expiry_and_revised_head_never_write()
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
        probe.FinalClock = f.Fixture.Seal.State.Body.ValidUntilUtc;
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, body, default), 409);
        probe.FinalClock = null;
        probe.Late = () => probe.FinalClock = f.Fixture.Seal.State.Body.ValidUntilUtc;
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
        await q.Owner.ExecuteAsync(q.Command(f.Fixture.Seal, "REVISE"));
        AcceptanceRefusal(c, await c.Accept(f.Root, 1, body, default), 412);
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
