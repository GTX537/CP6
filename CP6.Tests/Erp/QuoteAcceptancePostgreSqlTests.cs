using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Tests.Platform;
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
}
