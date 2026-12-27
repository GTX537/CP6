using CP6.Core.Services.Erp;
using CP6.Core.Services.Common;
using System.Text.Json;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using CP6.Core.Services.ErpIntegration;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0441_Real_intake_claim_approval_seal_and_first_original()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http) { IntakeNumber = " 带空格的受理号 " };
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        Assert.Equal("SEALED", f.Seal.State.Phase);
        Assert.Single(f.Seal.State.Version!.Usages);
        var query = new IcOriginalQueryV1("HO-ORIGINAL-QUERY/1", h.Tenant, "MAIN_INTAKE", DirectLegal,
            new("COMMERCIAL", source.Handoff, source.Source.RequestVersion, source.Source.IntentDigest), null, 100);
        var directory = await source.Service.OriginalsAsync(source.Caller, query);
        var item = Assert.Single(directory.Results, x => x.Contract == CommercialOriginalV1.Quote);
        var wire = CommercialOriginalV1.Capture(source.FrozenRoute!, item.BodyHash, Convert.FromBase64String(item.OriginalBodyBase64));
        Assert.Equal(source.Source, wire.Coordinates.Source);
        using var doc = JsonDocument.Parse(wire.OriginalBytes());
        var root = doc.RootElement;
        Assert.Equal("DRAFT", root.GetProperty("quoteStatus").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("tax").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("gross").ValueKind);
        Assert.Equal("10000.0000", root.GetProperty("net").GetProperty("amount").GetString());
        Assert.Equal("1", item.Ordinal);
        Assert.Equal(f.Quote.Root.ToString("D"), item.BusinessKey);
        Assert.Equal("MAIN_QUOTE", item.ReceivedTrust.Authority);
        var publisher = new QuoteResultPublisherV1(h.Db, new(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection));
        async Task<QuoteResultPublisherV1.Delivery> Deliver(bool ack)
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var delivery = Assert.IsType<QuoteResultPublisherV1.Delivery>(await publisher.Lease(default));
            await publisher.Complete(delivery, ack, default);
            await tx.CommitAsync();
            return delivery;
        }
        var first = await Deliver(false);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.deliveries SET due_at=clock_timestamp() WHERE tenant_id={h.Tenant}
            """);
        var second = await Deliver(true);
        Assert.NotEqual(first.Lease, second.Lease);
        Assert.Equal(Digest(first.Original), Digest(second.Original));
        Assert.Equal(wire.OriginalBytes(), second.Original.Body);
        Assert.Equal(f.Seal.ETag, (await f.Quote.Owner.ReadAsync(f.Quote.Root)).ETag);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM erp_integration.ic_result_v1
            WHERE tenant_id={h.Tenant} AND contract='OPP-QUOTE/1' AND ordinal=1
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Manual_seal_creates_control_without_messages()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        Assert.Equal("SEALED", f.Seal.State.Phase);
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_quote_v1.controls') IS NOT NULL AS "Value"
            """).SingleAsync());
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_quote_v1.controls
            WHERE tenant_id={h.Tenant} AND quote_id={f.Quote.Root} AND revision=1 AND status='DRAFT'
            """).SingleAsync());
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
    }
    private static QuoteOfferRequestV1 SealRequest(QuoteReceiptV1 applied, string reason = "复核封存") =>
        new("SEAL", applied.State.QuoteId, reason, ApprovalId: applied.OperationId);

    private static QuoteIssueController OfferController(DemoQuote q, Guid id, string tag)
    {
        var controller = new QuoteIssueController(q.Owner)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers.IfMatch = tag;
        controller.Request.Headers["Idempotency-Key"] = id.ToString("D");
        return controller;
    }

    private static async Task<string> AssertOfferRejection(DemoQuote q, Guid id, string tag, QuoteOfferRequestV1 input,
        string code, int status = 503, bool proven = true)
    {
        var controller = OfferController(q, id, tag);
        var response = Assert.IsType<ObjectResult>(await (input.Action switch
        {
            "COPY" => controller.Copy(input, default),
            "SAVE" => controller.Save(input.QuoteId, input, default),
            _ => controller.Seal(input.QuoteId, input, default)
        }));
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        var body = JsonSerializer.SerializeToElement(response.Value);
        Assert.Equal(code, body.GetProperty(status == 404 ? "message" : "code").GetString());
        Assert.Equal(proven, body.TryGetProperty("noEffectProven", out var marker));
        if (proven)
        {
            Assert.True(marker.GetBoolean());
            Assert.Equal(id, body.GetProperty("commandKey").GetGuid());
        }
        else Assert.False(body.TryGetProperty("commandKey", out _));
        return body.GetRawText();
    }

    private static async Task<string> AssertOfferCheck(DemoQuote q, Guid id, string tag, QuoteOfferRequestV1 request, string? reason)
    {
        var controller = OfferController(q, id, tag);
        var response = Assert.IsType<OkObjectResult>(await controller.Check(id, request, default));
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        var body = JsonSerializer.SerializeToElement(response.Value, JsonSerializerOptions.Web);
        Assert.False(body.TryGetProperty("noEffectProven", out _));
        var data = body.GetProperty("data");
        Assert.Equal(reason == null ? "NOT_OBSERVED" : "REJECTED", data.GetProperty("knowledge").GetString());
        Assert.False(data.GetProperty("noEffectProven").GetBoolean());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("result").ValueKind);
        Assert.Equal(reason, data.GetProperty("reason").GetString());
        return body.GetRawText();
    }

    private static async Task<QuoteReceiptV1> SaveOffer(DemoQuote quote)
    {
        var origin = quote.Host.Origin!;
        var selected = await quote.Owner.LookupOfferAsync(quote.Root, quote.Created.ETag, new(origin.Kind, quote.Body, origin.IsIntake ? origin.Id : null));
        Assert.Equal(origin.IntakeId, selected.IntakeId);
        var request = new QuoteOfferRequestV1("SAVE", quote.Root, "认领要约", Body: quote.Body, Context: selected.Context);
        var key = Guid.NewGuid();
        var reply = await quote.Owner.WriteOfferAsync(key, quote.Created.ETag, request);
        Assert.Equal("COMMITTED", reply.Outcome);
        Assert.Equal(Digest(reply), Digest(await quote.Owner.RecoverOfferAsync(key)));
        return await quote.Owner.ReadAsync(quote.Root);
    }

    private static async Task<QuoteReceiptV1> SealOffer(DemoQuote quote, QuoteReceiptV1 approved)
    {
        var result = await quote.Owner.WriteOfferAsync(Guid.NewGuid(), approved.ETag, SealRequest(approved));
        Assert.Equal("DRAFT", result.Control!.Status);
        return await quote.Owner.ReadAsync(quote.Root);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Route_absent_at_claim_then_restored_on_same_draft()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        static async Task Unavailable(Func<Task> execute)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(execute);
            Assert.Equal(503, error.Status);
            Assert.Equal("QUOTE_SOURCE_UNAVAILABLE", error.Message);
        }
        async Task<QuoteReceiptV1> Save(DemoQuote q)
        {
            var frozen = source.FrozenRoute;
            Assert.NotNull(frozen);
            var lookup = new QuoteOfferLookupV1("INTAKE", q.Body, source.Handoff);
            var tag = q.Created.ETag;
            var ticket = await q.Owner.LookupOfferAsync(q.Root, tag, lookup);
            var request = new QuoteOfferRequestV1("SAVE", q.Root, "认领要约", Body: q.Body, Context: ticket.Context);
            var key = Guid.NewGuid();
            source.FrozenRoute = null;
            await Unavailable(() => q.Owner.LookupOfferAsync(q.Root, tag, lookup));
            await AssertOfferRejection(q, key, tag, request, "QUOTE_SOURCE_UNAVAILABLE");
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(key))).Status);
            Assert.Equal(tag, (await q.Owner.ReadAsync(q.Root)).ETag);
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_quote_v1.claims WHERE tenant_id={h.Tenant}
                  UNION ALL SELECT FROM cp6_quote_v1.bindings WHERE tenant_id={h.Tenant}
                  UNION ALL SELECT FROM cp6_quote_v1.selections WHERE tenant_id={h.Tenant}) AS "Value"
                """).SingleAsync());
            source.FrozenRoute = frozen;
            // 另一次保存已推进报价头。被拒重发对应的原请求迟到，不能再推进一次。
            var replacement = Guid.NewGuid();
            var saved = await q.Owner.WriteOfferAsync(replacement, tag, request);
            Assert.Equal(Digest(saved), Digest(await q.Owner.WriteOfferAsync(replacement, tag, request)));
            await AssertOfferRejection(q, key, tag, request, "QUOTE_STALE", 412);
            Assert.Equal(q.Created.State.Revision + 1, saved.Revision);
            var head = await q.Owner.ReadAsync(q.Root);
            Assert.Equal(saved.ETag, head.ETag);
            return head;
        }
        async Task<QuoteReceiptV1> Seal(DemoQuote q, QuoteReceiptV1 head)
        {
            var frozen = source.FrozenRoute!;
            var key = Guid.NewGuid();
            var request = SealRequest(head);
            source.FrozenRoute = frozen with { Epoch = "changed-epoch" };
            await AssertOfferRejection(q, key, head.ETag, request, "QUOTE_SOURCE_UNAVAILABLE");
            var headers = new QuoteOfferHeadersV1([head.ETag], [], [], [key.ToString("D")]);
            var check = await q.Owner.CheckOffer(key, head.ETag, request, headers, default);
            Assert.Equal(new QuoteOfferCheckV1("REJECTED", false, null, "QUOTE_SOURCE_UNAVAILABLE"), check);
            Assert.Equal(head.ETag, (await q.Owner.ReadAsync(q.Root)).ETag);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(key))).Status);
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_quote_v1.seals WHERE tenant_id={h.Tenant}
                  UNION ALL SELECT FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant}
                  UNION ALL SELECT FROM cp6_quote_v1.deliveries WHERE tenant_id={h.Tenant}
                  UNION ALL SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}
                  UNION ALL SELECT FROM cp6_estimate_price_v2.usages WHERE tenant_id={h.Tenant} AND consumer_owner='Main.QTN'
                  UNION ALL SELECT FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND contract='OPP-QUOTE/1') AS "Value"
                """).SingleAsync());
            source.FrozenRoute = frozen;
            var result = await q.Owner.WriteOfferAsync(key, head.ETag, request);
            Assert.Equal("COMMITTED", result.Outcome);
            Assert.Equal(Digest(result), Digest(await q.Owner.WriteOfferAsync(key, head.ETag, request)));
            Assert.Equal(result.ETag, (await q.Owner.RecoverOfferAsync(key)).ETag);
            return await q.Owner.ReadAsync(q.Root);
        }
        var f = await DirectSeal(h, intake: source, saveOffer: Save, sealOffer: Seal);
        Assert.Equal("SEALED", f.Seal.State.Phase);
        var parent = f.Quote;
        var copy = new QuoteOfferRequestV1("COPY", Guid.NewGuid(), "另立报价",
            Copy: new(parent.Root, 1, "OFFER-B", parent.Body.BaseCd, parent.Body.StaffCd));
        var route = source.FrozenRoute;
        var copyId = Guid.NewGuid();
        source.FrozenRoute = null;
        await Unavailable(() => parent.Owner.PreviewOfferAsync(f.Seal.ETag, copy));
        await AssertOfferRejection(parent, copyId, f.Seal.ETag, copy, "QUOTE_SOURCE_UNAVAILABLE");
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => parent.Owner.ReadAsync(copy.QuoteId))).Status);
        Assert.Equal(f.Seal.ETag, (await parent.Owner.ReadAsync(parent.Root)).ETag);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*) FROM cp6_quote_v1.claims WHERE tenant_id={h.Tenant})=1
               AND (SELECT count(*) FROM cp6_quote_v1.selections WHERE tenant_id={h.Tenant})=1
               AND (SELECT count(*) FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant})=1
               AND (SELECT count(*) FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant})=1
               AND (SELECT count(*) FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND contract='OPP-QUOTE/1')=1 AS "Value"
            """).SingleAsync());
        source.FrozenRoute = route;
        var copied = await parent.Owner.WriteOfferAsync(copyId, f.Seal.ETag, copy);
        Assert.Equal("COMMITTED", copied.Outcome);
        Assert.Equal(Digest(copied), Digest(await parent.Owner.WriteOfferAsync(copyId, f.Seal.ETag, copy)));
        await AssertOfferRejection(parent, Guid.NewGuid(), f.Seal.ETag, copy, "QUOTE_ROOT_EXISTS", 409);
        await AssertOfferRejection(parent, Guid.NewGuid(), f.Seal.ETag, copy with { QuoteId = Guid.NewGuid() },
            "SOURCE_OFFER_CONFLICT", 409);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*) FROM cp6_quote_v1.claims WHERE tenant_id={h.Tenant})=2
               AND (SELECT count(*) FROM cp6_quote_v1.bindings WHERE tenant_id={h.Tenant})=2 AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Departed_voter_allows_ending_rejected_seal_before_and_after_revision()
    {
        await using var h = await Seed();
        await PrepareC03Queue(h);
        async Task<QuoteReceiptV1> Seal(DemoQuote q, QuoteReceiptV1 head)
        {
            var id = Guid.NewGuid();
            var request = SealRequest(head);
            const string hidden = "RESOURCE_NOT_FOUND";
            var missing = await AssertOfferCheck(q, id, head.ETag, request with { ApprovalId = Guid.NewGuid() }, hidden);
            Assert.Equal(missing, await AssertOfferCheck(q, id, head.ETag, request with { QuoteId = Guid.NewGuid() }, hidden));
            q.Host.Enabled = false;
            Assert.Equal(missing, await AssertOfferCheck(q, id, head.ETag, request, hidden));
            q.Host.Enabled = true;

            Assert.Equal(1, await h.Db.Sys_Users.Where(x => x.Id == q.Reviewer)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, false)));
            var refused = await AssertOfferRejection(q, id, head.ETag, request, hidden, 404);
            Assert.Equal(missing, await AssertOfferCheck(q, id, head.ETag, request, hidden));
            var draft = await q.Owner.ExecuteAsync(q.Command(head, "REVISE"));
            Assert.Equal("DRAFT", draft.State.Phase);
            Assert.NotEqual(head.ETag, draft.ETag);
            Assert.Equal(missing, await AssertOfferCheck(q, id, head.ETag, request, hidden));

            var saved = await SaveOffer(q with { Created = draft });
            Assert.Equal("DRAFT", saved.State.Phase);
            Assert.Equal(draft.State.Revision + 1, saved.State.Revision);
            Assert.Equal(refused, await AssertOfferRejection(q, id, head.ETag, request, hidden, 404));
            Assert.Equal(saved.ETag, (await q.Owner.ReadAsync(q.Root)).ETag);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(id))).Status);
            return saved;
        }
        await DirectSeal(h, saveOffer: SaveOffer, sealOffer: Seal);
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant}
                UNION ALL SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}
                UNION ALL SELECT FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND contract='OPP-QUOTE/1') AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public Task WP0441_Disabled_voter_rejects_seal_until_restored_then_replays_original() =>
        VoterRefusal(disable: true);

    [CurrentPermissionPostgresFact]
    public Task WP0441_Voter_without_confirm_rejects_seal_until_restored_then_replays_original() =>
        VoterRefusal(disable: false);

    private async Task VoterRefusal(bool disable)
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        async Task<QuoteReceiptV1> Seal(DemoQuote q, QuoteReceiptV1 head)
        {
            var id = Guid.NewGuid();
            var request = SealRequest(head);
            var reviewer = h.Db.Sys_Users.Where(x => x.Id == q.Reviewer);
            Assert.Equal(q.Reviewer, Assert.Single(head.State.Review!.Approvers!));
            var missing = await AssertOfferRejection(q, id, head.ETag, request with { ApprovalId = Guid.NewGuid() },
                "RESOURCE_NOT_FOUND", 404);
            q.Host.Enabled = false;
            Assert.Equal(missing, await AssertOfferRejection(q, id, head.ETag, request, "RESOURCE_NOT_FOUND", 404));
            q.Host.Enabled = true;
            if (disable)
                Assert.Equal(1, await reviewer.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, false)));
            else
            {
                // 只让审批人失去确认权，保留报价查询、全范围和经办人的确认权。
                var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
                h.Db.Sys_RoleActions.Add(new() { RoleId = 73, MenuId = menu.MenuId, ActionCode = "query" });
                h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 73, ResourceKey = FormalQuoteOwnerV1.Resource, ScopeType = 5 });
                await h.Db.SaveChangesAsync();
                h.Db.ChangeTracker.Clear();
                Assert.Equal(1, await h.Db.Sys_UserRoles.Where(x => x.UserId == q.Reviewer && x.RoleId == 72)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.RoleId, 73)));
                await using var check = await h.Db.Database.BeginTransactionAsync();
                _ = await q.Authority.QuoteEvidenceAccess(q.Reviewer, "query", default);
                Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    q.Authority.QuoteEvidenceAccess(q.Reviewer, "confirm", default))).Status);
                _ = await q.Authority.QuoteEvidenceAccess(h.User, "confirm", default);
            }
            Assert.Equal(missing, await AssertOfferRejection(q, id, head.ETag, request, "RESOURCE_NOT_FOUND", 404));
            Assert.Equal(head.ETag, (await q.Owner.ReadAsync(q.Root)).ETag);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(id))).Status);
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant}
                    UNION ALL SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}
                    UNION ALL SELECT FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND contract='OPP-QUOTE/1') AS "Value"
                """).SingleAsync());
            if (disable)
                Assert.Equal(1, await reviewer.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, true)));
            else
                Assert.Equal(1, await h.Db.Sys_UserRoles.Where(x => x.UserId == q.Reviewer && x.RoleId == 73)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.RoleId, 72)));

            async Task<string> Submit()
            {
                var controller = OfferController(q, id, head.ETag);
                var response = Assert.IsType<OkObjectResult>(await controller.Seal(q.Root, request, default));
                var result = JsonSerializer.SerializeToElement(response.Value, JsonSerializerOptions.Web).GetProperty("data");
                Assert.Equal("COMMITTED", result.GetProperty("outcome").GetString());
                Assert.Equal(id, result.GetProperty("commandKey").GetGuid());
                return result.GetRawText();
            }
            var original = await Submit();
            Assert.Equal(1, await reviewer.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, false)));
            Assert.Equal(original, await Submit());
            return await q.Owner.ReadAsync(q.Root);
        }
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: Seal);
        Assert.Equal("SEALED", f.Seal.State.Phase);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*) FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant})=1
               AND (SELECT count(*) FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant})=1
               AND (SELECT count(*) FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND contract='OPP-QUOTE/1')=1 AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Mapping_stopped_before_seal_allows_check_and_same_command_after_restore()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        async Task<QuoteReceiptV1> Seal(DemoQuote q, QuoteReceiptV1 head)
        {
            var id = Guid.NewGuid();
            var tag = head.ETag;
            var request = SealRequest(head);
            await source.Guard(h, false);
            await AssertOfferRejection(q, id, tag, request, "OWNER_PARTICIPANT_UNPROVEN");
            await AssertOfferCheck(q, id, tag, request, "OWNER_PARTICIPANT_UNPROVEN");
            Assert.Equal(tag, (await q.Owner.ReadAsync(q.Root)).ETag);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(id))).Status);
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant}
                    UNION ALL SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}
                    UNION ALL SELECT FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND contract='OPP-QUOTE/1') AS "Value"
                """).SingleAsync());
            await source.Guard(h, true);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(id))).Status);
            await AssertOfferCheck(q, id, tag, request, null);
            var result = await q.Owner.WriteOfferAsync(id, tag, request);
            Assert.Equal("COMMITTED", result.Outcome);
            Assert.Equal(Digest(result), Digest(await q.Owner.WriteOfferAsync(id, tag, request)));
            return await q.Owner.ReadAsync(q.Root);
        }
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: Seal);
        Assert.Equal("SEALED", f.Seal.State.Phase);
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*) FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant})=1
               AND (SELECT count(*) FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant})=1
               AND (SELECT count(*) FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND contract='OPP-QUOTE/1')=1 AS "Value"
            """).SingleAsync());
    }

    private sealed class OfferFailureProbe : DbTransactionInterceptor
    {
        internal bool RejectStart;
        internal bool FailRollback;

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (!RejectStart) return ValueTask.FromResult(result);
            RejectStart = false;
            throw new OrderPriceCorrectionException("FUTURE_UNAVAILABLE", 503);
        }

        public override ValueTask<InterceptionResult> TransactionRollingBackAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!FailRollback) return ValueTask.FromResult(result);
            FailRollback = false;
            throw new IOException("模拟报价回滚失败");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Rollback_proof_is_local_to_the_final_locked_write_attempt()
    {
        var probe = new OfferFailureProbe();
        await using var h = await Seed(probe);
        async Task<QuoteReceiptV1> Save(DemoQuote q)
        {
            var tag = q.Created.ETag;
            var ticket = await q.Owner.LookupOfferAsync(q.Root, tag, new("MANUAL", q.Body));
            var request = new QuoteOfferRequestV1("SAVE", q.Root, "认领要约", q.Body, ticket.Context);
            var id = Guid.NewGuid();
            await AssertOfferRejection(q, id, tag, request with { Reason = "" }, "QUOTE_COMMAND_INVALID", 400, false);
            var missing = await AssertOfferRejection(q, id, tag, request with { QuoteId = Guid.NewGuid() }, "RESOURCE_NOT_FOUND", 404);
            q.Host.AtObservation = () => throw new OrderPriceCorrectionException("AUTHORITY_CHANGED", 403);
            Assert.Equal(missing, await AssertOfferRejection(q, id, tag, request, "RESOURCE_NOT_FOUND", 404));
            var observations = 0;
            q.Host.AtObservation = () =>
            {
                if (++observations == 2) throw new OrderPriceCorrectionException("FUTURE_UNAVAILABLE", 503);
                return Task.CompletedTask;
            };
            await AssertOfferRejection(q, id, tag, request, "FUTURE_UNAVAILABLE");
            Assert.Equal(2, observations);
            Assert.Equal(tag, (await q.Owner.ReadAsync(q.Root)).ETag);

            // 连续两次序列化失败，只有最后一次也持锁、查空且已回滚，才证明整笔未写入。
            var attempts = 0;
            q.Host.AtObservation = async () =>
            {
                attempts++;
                await h.Db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE SQLSTATE '40001'; END $$");
            };
            await AssertOfferRejection(q, id, tag, request, "TECHNICAL_RETRY");
            Assert.Equal(2, attempts);
            q.Host.AtObservation = async () =>
            {
                probe.RejectStart = true;
                await h.Db.Database.ExecuteSqlRawAsync("DO $$ BEGIN RAISE SQLSTATE '40001'; END $$");
            };
            await AssertOfferRejection(q, id, tag, request, "FUTURE_UNAVAILABLE", proven: false);
            Assert.False(probe.RejectStart);

            q.Host.AtObservation = () => throw new InvalidOperationException("模拟未捕获异常");
            var controller = OfferController(q, id, tag);
            await Assert.ThrowsAsync<InvalidOperationException>(() => controller.Save(q.Root, request, default));
            q.Host.AtObservation = () => throw new OrderPriceCorrectionException("FUTURE_UNAVAILABLE", 503);
            probe.FailRollback = true;
            await AssertOfferRejection(q, id, tag, request, "OPERATIONS_OUTCOME_UNKNOWN", proven: false);
            Assert.False(probe.FailRollback);
            q.Host.AtObservation = null;
            Assert.Equal(tag, (await q.Owner.ReadAsync(q.Root)).ETag);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(id))).Status);
            return await SaveOffer(q);
        }
        await DirectSeal(h, saveOffer: Save, sealOffer: SealOffer);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Commit_loss_serialization_and_changed_key_restore_exact_control()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var key = Guid.NewGuid();
        QuoteReceiptV1 approved = null!;
        async Task<QuoteReceiptV1> Lost(DemoQuote q, QuoteReceiptV1 head)
        {
            approved = head;
            probe.Armed = true;
            await AssertOfferRejection(q, key, head.ETag, SealRequest(head), "OPERATIONS_OUTCOME_UNKNOWN", proven: false);
            Assert.Equal(2, probe.Attempts);
            return await q.Owner.ReadAsync(q.Root);
        }
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: Lost);
        var owner = f.Quote.Owner;
        var first = await owner.RecoverOfferAsync(key);
        Assert.Equal("COMMITTED", first.Outcome);
        Assert.Equal(Digest(first), Digest(await owner.WriteOfferAsync(key, approved.ETag, SealRequest(approved))));
        await AssertOfferRejection(f.Quote, key, approved.ETag, SealRequest(approved, "不同请求"),
            "COMMAND_KEY_REUSED", 409, proven: false);
        var later = await owner.ExecuteAsync(f.Quote.Command(f.Seal, "REVISE"));
        var replay = await owner.WriteOfferAsync(Guid.NewGuid(), later.ETag, SealRequest(approved, "理由变化"));
        Assert.Equal("NO_CHANGE", replay.Outcome);
        Assert.Equal(first.Control, replay.Control);
        Assert.Equal(first.ETag, replay.ETag);
        Assert.Equal(later.ETag, (await owner.ReadAsync(f.Quote.Root)).ETag);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Racing_copies_take_one_slot_and_leave_no_partial_root()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        var q = f.Quote;
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var second = DirectOwner(h with { Db = other }, f, source: source);
        QuoteOfferRequestV1 Copy() => new("COPY", Guid.NewGuid(), "另立报价",
            Copy: new(q.Root, 1, "OFFER-B", q.Body.BaseCd, q.Body.StaffCd));
        var left = Copy();
        var right = Copy();
        async Task<string> Run(FormalQuoteOwnerV1 owner, QuoteOfferRequestV1 request)
        {
            var preview = await owner.PreviewOfferAsync(f.Seal.ETag, request);
            Assert.Equal(q.Root, preview.Copy!.Parent);
            try { return (await owner.WriteOfferAsync(Guid.NewGuid(), f.Seal.ETag, request)).Outcome; }
            catch (OrderPriceCorrectionException error) { return error.Message; }
        }
        var outcomes = await Task.WhenAll(Run(q.Owner, left), Run(second, right));
        Assert.Contains("COMMITTED", outcomes);
        Assert.Contains("SOURCE_OFFER_CONFLICT", outcomes);
        var winner = outcomes[0] == "COMMITTED" ? left : right;
        var loser = winner == left ? right : left;
        var copy = await q.Owner.ReadAsync(winner.QuoteId);
        Assert.Equal(q.Root, copy.State.CopiedFrom);
        Assert.Null(copy.State.Review);
        Assert.Null(copy.State.Version);
        Assert.Null(copy.State.Body.Customer);
        Assert.NotEqual(q.Body.Lines[0].LineId, copy.State.Body.Lines[0].LineId);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.ReadAsync(loser.QuoteId))).Status);
        Assert.Equal(2, await other.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_quote_v1.claims WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }
    [CurrentPermissionPostgresFact]
    public async Task WP0441_Rejects_missing_claim_and_wrong_tag()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        async Task<QuoteReceiptV1> Reject(DemoQuote q, QuoteReceiptV1 applied)
        {
            var request = SealRequest(applied);
            var wrong = applied.ETag.Replace(q.Root.ToString("D"), Guid.NewGuid().ToString("D"));
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                q.Owner.WriteOfferAsync(Guid.NewGuid(), wrong, request))).Status);
            await AssertOfferRejection(q, Guid.NewGuid(), applied.ETag, request, "SOURCE_OFFER_CLAIM_REQUIRED", 409);
            return applied;
        }
        var f = await DirectSeal(h, intake: source, sealOffer: Reject);
        Assert.Equal("APPROVED", f.Seal.State.Phase);
        Assert.Empty(await h.Db.Database.SqlQuery<Guid>($"""
            SELECT quote_id AS "Value" FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant}
            """).ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Bound_old_writers_cannot_bypass_and_withdrawal_rolls_back()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        async Task<QuoteReceiptV1> Reject(DemoQuote q, QuoteReceiptV1 applied)
        {
            Assert.Equal("SOURCE_OFFER_CLAIM_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                q.Owner.ExecuteAsync(q.Command(applied, "SEAL")))).Message);
            var key = Guid.NewGuid();
            var attempts = 0;
            q.Host.AtObservation = () =>
            {
                if (++attempts >= 2) q.Host.IsCurrent = false;
                return Task.CompletedTask;
            };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                q.Owner.WriteOfferAsync(key, applied.ETag, SealRequest(applied)));
            Assert.True(attempts >= 2);
            q.Host.AtObservation = null;
            q.Host.IsCurrent = true;
            source.PublicationAllowed = false;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                q.Owner.WriteOfferAsync(key, applied.ETag, SealRequest(applied)));
            source.PublicationAllowed = true;
            var frozen = source.FrozenRoute!;
            source.FrozenRoute = frozen with { Epoch = "错误代次" };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                q.Owner.WriteOfferAsync(key, applied.ETag, SealRequest(applied)));
            source.FrozenRoute = null;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                q.Owner.WriteOfferAsync(key, applied.ETag, SealRequest(applied)));
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(key))).Status);
            source.FrozenRoute = frozen;
            // 隔离目录模拟后续受理结果存在，不能继续使用先前的唯一原件。
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO erp_integration.ic_result_v1
                SELECT tenant_id,h,v,contract,producer,epoch,business_key,2,'correction-2',body_hash,business_digest,original_cipher
                FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND h={source.Handoff} AND ordinal=1
                AND contract='OPP-INTAKE/1'
                """);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                q.Owner.WriteOfferAsync(key, applied.ETag, SealRequest(applied)));
            Assert.Equal(applied.ETag, (await q.Owner.ReadAsync(q.Root)).ETag);
            return applied;
        }
        await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: Reject);
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant}
              UNION ALL SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
    }
    private static string QuoteGroupGrants(string group, string member) => $"""
            CREATE ROLE {group} NOLOGIN NOSUPERUSER NOBYPASSRLS;
            CREATE ROLE {member} NOLOGIN INHERIT NOSUPERUSER NOBYPASSRLS;
            GRANT {group} TO {member};
            DO $block$ DECLARE ns text; BEGIN
              FOR ns IN SELECT nspname FROM pg_namespace WHERE nspname='public' OR left(nspname,4)='cp6_' OR nspname='main_bp' LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA %I TO {group}',ns);
                EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {group}',ns);
                EXECUTE format('GRANT USAGE,SELECT ON ALL SEQUENCES IN SCHEMA %I TO {group}',ns);
                EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {group}',ns);
                IF ns NOT IN ('main_bp','cp6_main_owner_v1','cp6_quote_v1') THEN
                  EXECUTE format('GRANT INSERT,UPDATE ON ALL TABLES IN SCHEMA %I TO {group}',ns);
                END IF;
              END LOOP;
            END $block$;
            GRANT INSERT ON cp6_main_owner_v1.operations TO {group};
            GRANT INSERT ON ALL TABLES IN SCHEMA cp6_quote_v1 TO {group};
            GRANT UPDATE(revision) ON main_bp.scopes TO {group};
            GRANT UPDATE(base_cd) ON main_bp.bases,main_bp.base_grants TO {group};
            GRANT UPDATE(primary_writer) ON main_bp.use_writer_scopes TO {group};
            GRANT UPDATE(code) ON main_bp.option_values TO {group};
            """;

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Ordinary_group_runs_seal_after_registration_and_loses_access_on_revoke()
    {
        await using var h = await Seed();
        await using var business = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await business.Database.OpenConnectionAsync();
        var group = "q41_work_" + Guid.NewGuid().ToString("N");
        var member = "q41_user_" + Guid.NewGuid().ToString("N");
        await h.Db.Database.ExecuteSqlRawAsync(QuoteGroupGrants(group, member));
        var change = $"SET ROLE {member}";
        await business.Database.ExecuteSqlRawAsync(change);
        try
        {
            Assert.True(await business.Database.SqlQuery<bool>($"""
                SELECT current_user={member} AND NOT rolsuper AND NOT rolbypassrls AS "Value"
                FROM pg_roles WHERE rolname=current_user
                """).SingleAsync());
            var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer, restricted: business);
            Assert.Equal("SEALED", f.Seal.State.Phase);
            var revoke = $"REVOKE {group} FROM {member}";
            await h.Db.Database.ExecuteSqlRawAsync(revoke);
            Assert.False(await business.Database.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,'cp6_quote_v1','USAGE') AS "Value"
                """).SingleAsync());
        }
        finally { await business.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Ordinary_intake_writer_needs_generation_insert_and_not_reader_cursor_access()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        await using var admin = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var group = "q41_work_" + Guid.NewGuid().ToString("N");
        var member = "q41_user_" + Guid.NewGuid().ToString("N");
        var reader = "q41_read_" + Guid.NewGuid().ToString("N");
        var grants = QuoteGroupGrants(group, member) + $"""
            CREATE ROLE {reader} NOLOGIN NOSUPERUSER NOBYPASSRLS;
            GRANT USAGE ON SCHEMA erp_integration TO {group},{reader};
            GRANT SELECT ON erp_integration.ic_handoff_v1,erp_integration.ic_inbox_v1,
                erp_integration.ic_slot_v1,erp_integration.ic_request_v1,
                erp_integration.ic_generation_v1,erp_integration.ic_result_v1 TO {group},{reader};
            GRANT SELECT,INSERT ON erp_integration.ic_read_v1 TO {reader};
            GRANT SELECT ON erp_integration.ic_decision_v1,
                erp_integration.ic_intake_v1,erp_integration.ic_command_v1,erp_integration.ic_execution_v1 TO {group};
            GRANT UPDATE ON erp_integration.ic_generation_v1 TO {group};
            GRANT INSERT ON erp_integration.ic_result_v1 TO {group};
            GRANT SELECT,INSERT ON erp_integration.ic_source_control_v1,erp_integration.ic_source_publication_v1 TO {group};
            GRANT UPDATE(watermark) ON erp_integration.ic_source_control_v1 TO {group};
            GRANT UPDATE(tenant_id) ON main_bp.mapping_slots,main_bp.mapping_reverse_claims,
                main_bp.mapping_use_guards,main_bp.mapping_authorities TO {group};
            """;
        async Task<QuoteReceiptV1> Seal(DemoQuote q, QuoteReceiptV1 head)
        {
            // 等受理夹具建好来源表，再授权并切换到普通成员。
            await admin.Database.ExecuteSqlRawAsync(grants);
            await h.Db.Database.OpenConnectionAsync();
            var change = $"SET ROLE {member}";
            await h.Db.Database.ExecuteSqlRawAsync(change);
            try
            {
                Assert.True(await h.Db.Database.SqlQuery<bool>($"""
                    SELECT current_user={member} AND NOT rolsuper AND NOT rolbypassrls
                      AND NOT has_table_privilege(current_user,'erp_integration.ic_read_v1','INSERT')
                      AND NOT has_table_privilege(current_user,'erp_integration.ic_generation_v1','INSERT')
                      AND NOT has_table_privilege(current_user,'erp_integration.ic_source_publication_v1','UPDATE')
                      AND has_table_privilege({reader},'erp_integration.ic_read_v1','SELECT')
                      AND has_table_privilege({reader},'erp_integration.ic_read_v1','INSERT')
                      AND NOT has_table_privilege({reader},'erp_integration.ic_result_v1','INSERT')
                      AND NOT has_table_privilege({reader},'erp_integration.ic_generation_v1','UPDATE') AS "Value"
                    FROM pg_roles WHERE rolname=current_user
                    """).SingleAsync());
                var key = Guid.NewGuid();
                var request = SealRequest(head);
                var route = source.FrozenRoute;
                source.FrozenRoute = null;
                await AssertOfferRejection(q, key, head.ETag, request, "QUOTE_SOURCE_UNAVAILABLE");
                source.FrozenRoute = route;
                await AssertOfferRejection(q, key, head.ETag, request, "AUTHORITY_FENCE_UNAVAILABLE");
                await AssertOfferCheck(q, key, head.ETag, request, "AUTHORITY_FENCE_UNAVAILABLE");
                Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(key))).Status);
                var refused = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    q.Owner.WriteOfferAsync(key, head.ETag, request));
                var denied = Assert.IsType<Npgsql.PostgresException>(refused.GetBaseException());
                Assert.Equal("42501", denied.SqlState);
                Assert.Contains("ic_generation_v1", denied.MessageText);
                Assert.Equal(head.ETag, (await q.Owner.ReadAsync(q.Root)).ETag);
                Assert.False(await admin.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant}
                      UNION ALL SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}
                      UNION ALL SELECT FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND contract='OPP-QUOTE/1') AS "Value"
                    """).SingleAsync());
                var allow = $"GRANT INSERT ON erp_integration.ic_generation_v1 TO {group}";
                await admin.Database.ExecuteSqlRawAsync(allow);
                Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(key))).Status);
                Assert.Equal("COMMITTED", (await q.Owner.WriteOfferAsync(key, head.ETag, request)).Outcome);
                return await q.Owner.ReadAsync(q.Root);
            }
            finally { await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
        }
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: Seal);
        Assert.Equal("SEALED", f.Seal.State.Phase);
        Assert.Equal(1, await admin.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM erp_integration.ic_result_v1 WHERE tenant_id={h.Tenant} AND contract='OPP-QUOTE/1'
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Revoked_read_matches_missing_command_and_stale_ticket_cannot_claim()
    {
        await using var h = await Seed();
        var key = Guid.NewGuid();
        async Task<QuoteReceiptV1> Save(DemoQuote q)
        {
            var selected = await q.Owner.LookupOfferAsync(q.Root, q.Created.ETag, new("MANUAL", q.Body));
            var request = new QuoteOfferRequestV1("SAVE", q.Root, "人工报价", q.Body, selected.Context);
            foreach (var body in new[] { q.Body with { OfferKey = "换号" }, q.Body with { LegalEntityKey = "另一法人" },
                q.Body with { Customer = q.Body.Customer! with { Id = Guid.NewGuid() } } })
            {
                Assert.Equal("QUOTE_CONTEXT_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    q.Owner.WriteOfferAsync(key, q.Created.ETag, request with { Body = body }))).Message);
            }
            var saved = await q.Owner.WriteOfferAsync(key, q.Created.ETag, request);
            Assert.Equal("COMMITTED", saved.Outcome);
            return await q.Owner.ReadAsync(q.Root);
        }
        var f = await DirectSeal(h, saveOffer: Save, sealOffer: SealOffer);
        var owner = f.Quote.Owner;
        async Task<string> Refusal(Guid id)
        {
            var controller = new CP6.WebApi.Controllers.Erp.QuoteIssueController(owner)
            {
                ControllerContext = new() { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() }
            };
            var response = Assert.IsType<Microsoft.AspNetCore.Mvc.ObjectResult>(await controller.Recover(id, default));
            Assert.Equal(404, response.StatusCode);
            Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
            Assert.False(JsonSerializer.SerializeToElement(response.Value).TryGetProperty("noEffectProven", out _));
            return JsonSerializer.Serialize(response.Value);
        }
        var absent = await Refusal(Guid.NewGuid());
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "command.read").ExecuteDeleteAsync();
        Assert.Equal(absent, await Refusal(key));
        Assert.Equal(absent, await Refusal(Guid.NewGuid()));
        foreach (var id in new[] { key, Guid.NewGuid() })
        {
            var controller = OfferController(f.Quote, id, f.Seal.ETag);
            var response = Assert.IsType<ObjectResult>(await controller.Check(id, SealRequest(f.Seal), default));
            Assert.Equal(404, response.StatusCode);
            Assert.Equal(absent, JsonSerializer.Serialize(response.Value));
        }
    }
    [CurrentPermissionPostgresFact]
    public async Task WP0441_Proof_two_real_seals_cover_gap_and_changed_key_keeps_original_stream()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http) { Supplement = true };
        var f = await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: SealOffer);
        var q = f.Quote;
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Seal, "REVISE"));
        var originalRequest = new QuoteOfferRequestV1("SEAL", q.Root, "换键读取历史", ApprovalId: f.Seal.State.Review!.ApplicationId);
        var forged = draft.ETag.Replace(q.Root.ToString("D"), Guid.NewGuid().ToString("D"));
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            q.Owner.WriteOfferAsync(Guid.NewGuid(), forged, originalRequest))).Status);
        var replay = await q.Owner.WriteOfferAsync(Guid.NewGuid(), draft.ETag, originalRequest);
        Assert.Equal("NO_CHANGE", replay.Outcome);
        Assert.Equal(f.Seal.State.Version!.Digest, replay.Control!.Digest);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_estimate_price_v2.usages
            WHERE tenant_id={h.Tenant} AND consumer_owner='Main.QTN' AND consumer_id={q.Root.ToString("D")}
            """).SingleAsync());
        var saved = await SaveOffer(q with { Created = draft });
        var next = await f.Approve(await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical }));
        Assert.Equal(2, next.State.VersionNo);
        Assert.Single(next.State.Version!.Usages);
        var query = new IcOriginalQueryV1("HO-ORIGINAL-QUERY/1", h.Tenant, "MAIN_INTAKE", DirectLegal,
            new("COMMERCIAL", source.Handoff, "2", source.Source.IntentDigest), null, 100);
        var page = await source.Service.OriginalsAsync(source.Caller, query);
        var chain = page.Results.Where(x => x.Contract == CommercialOriginalV1.Quote).ToArray();
        Assert.Equal(new[] { "1", "2" }, chain.Select(x => x.Ordinal));
        var first = CommercialOriginalV1.Capture(source.FrozenRoute!, chain[0].BodyHash, Convert.FromBase64String(chain[0].OriginalBodyBase64));
        using var second = JsonDocument.Parse(Convert.FromBase64String(chain[1].OriginalBodyBase64));
        Assert.Equal("1", second.RootElement.GetProperty("supersedesQuoteVersion").GetString());
        Assert.Equal(first.Coordinates.BusinessDigest, second.RootElement.GetProperty("sequence").GetProperty("previousBusinessDigest").GetString());
        var stream = new IcStreamIdentityV1(source.FrozenRoute!.Producer, CommercialOriginalV1.Quote, source.FrozenRoute.Epoch);
        var minimum = new IcMinimumV1(stream, q.Root.ToString("D"), "3", new string('b', 64));
        var expected = minimum with { Ordinal = "1", BusinessDigest = first.Coordinates.BusinessDigest };
        var originals = await source.Service.QuoteChainAsync(source.Caller, query, expected, default);
        Assert.Equal(chain.Select(x => x.BodyHash), originals.Select(x => x.BodyHash));
        Assert.Equal("INCOMPLETE", (await Assert.ThrowsAsync<CommercialProtocolException>(() =>
            source.Service.QuoteChainAsync(source.Caller, query, minimum, default))).Code);
        Assert.Equal(2, (await source.Service.OriginalsAsync(source.Caller, query)).Results.Count(x => x.Contract == CommercialOriginalV1.Quote));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441_Proof_directory_refusal_and_inspection_leave_no_partial_use()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        async Task<QuoteReceiptV1> Inspect(DemoQuote q, QuoteReceiptV1 approved)
        {
            var key = Guid.NewGuid();
            var request = SealRequest(approved);
            var header = new QuoteOfferHeadersV1([approved.ETag], [], [], [key.ToString("D")]);
            var check = await q.Owner.CheckOffer(key, approved.ETag, request, header, default);
            Assert.Equal("NOT_OBSERVED", check.Knowledge);
            Assert.False(check.NoEffectProven);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.RecoverOfferAsync(key))).Status);
            var count = await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                """).SingleAsync();
            // 在隔离库注入真实目录写入失败，核实外层连同采用账和控制一起回滚。
            var inject = $"""
                CREATE FUNCTION erp_integration.q41_refuse() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION '拒绝登记' USING ERRCODE='23514'; END $$;
                CREATE TRIGGER q41_refuse BEFORE INSERT ON erp_integration.ic_result_v1
                FOR EACH ROW WHEN (NEW.contract='OPP-QUOTE/1' AND NEW.tenant_id='{h.Tenant:D}'::uuid) EXECUTE FUNCTION erp_integration.q41_refuse()
                """;
            await h.Db.Database.ExecuteSqlRawAsync(inject);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => q.Owner.WriteOfferAsync(key, approved.ETag, request));
            Assert.Equal(approved.ETag, (await q.Owner.ReadAsync(q.Root)).ETag);
            Assert.Equal(count, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                """).SingleAsync());
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant}
                  UNION ALL SELECT FROM cp6_quote_v1.seals WHERE tenant_id={h.Tenant}
                  UNION ALL SELECT FROM cp6_estimate_price_v2.usages WHERE tenant_id={h.Tenant} AND consumer_owner='Main.QTN'
                  UNION ALL SELECT FROM cp6_quote_v1.controls WHERE tenant_id={h.Tenant}) AS "Value"
                """).SingleAsync());
            return approved;
        }
        await DirectSeal(h, intake: source, saveOffer: SaveOffer, sealOffer: Inspect);
    }
}
