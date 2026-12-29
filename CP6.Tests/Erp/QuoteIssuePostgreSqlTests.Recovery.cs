using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static void AssertIssueHidden(QuoteIssueController c, IActionResult response)
    {
        var error = Assert.IsType<ObjectResult>(response);
        Assert.Equal(404, error.StatusCode);
        Assert.Equal("no-store", c.Response.Headers.CacheControl.ToString());
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(new { code = 404, message = "RESOURCE_NOT_FOUND" }),
            JsonSerializer.SerializeToUtf8Bytes(error.Value));
        c.Response.Headers.Clear();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C3_Version_document_after_revision_needs_no_audit_or_price_and_rechecks_read()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var q = f.Quote;
        var source = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, source);
        var c = DocumentController(q, Guid.NewGuid(), plan.ControlTag, source);
        AssertIssueHidden(c, await c.VersionDocument(q.Root, 1, default));
        var issued = await IssueDocument(f, source, plan, Guid.NewGuid());
        var expected = DocumentData<QuoteDownloadAccessV1>(await c.Document(q.Root, issued.DocumentId, default), c).Document;
        await q.Owner.ExecuteAsync(q.Command(f.Seal, "REVISE"));
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode != "query" &&
            a.ActionCode != "document.read").ExecuteDeleteAsync();
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = FormalQuoteOwnerV1.Resource,
            FieldName = "UnitPrice", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Contains("unitPrice", (await q.Owner.SummaryAsync(q.Root)).RedactedFields);
        AssertIssueHidden(c, await c.History(q.Root, new(1), default));
        AssertIssueHidden(c, await c.VersionDocument(q.Root, 2, default));
        AssertIssueHidden(c, await c.VersionDocument(Guid.NewGuid(), 1, default));
        var reply = await c.VersionDocument(q.Root, 1, default);
        Assert.Equal(expected, DocumentData<QuotePublicDocumentV1>(reply, c));
        var data = JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(reply).Value, JsonSerializerOptions.Web);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expected, JsonSerializerOptions.Web),
            data.GetProperty("data")));
        var access = DocumentData<QuoteDownloadAccessV1>(await c.Document(q.Root, expected.DocumentId, default), c);
        var pdf = Assert.IsType<FileContentResult>(await c.Download(q.Root, expected.DocumentId, new(access.Ticket), default));
        Assert.Equal(expected.Sha256, QuotePdfV1.Sha(pdf.FileContents));
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "document.read").ExecuteDeleteAsync();
        AssertIssueHidden(c, await c.VersionDocument(q.Root, 1, default));
        AssertIssueHidden(c, await c.VersionDocument(q.Root, 2, default));
        AssertIssueHidden(c, await c.Download(q.Root, expected.DocumentId, new(access.Ticket), default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C3_Only_terminal_check_after_grace_or_supersession_allows_ending()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var q = f.Quote;
        var source = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, source);
        var key = Guid.NewGuid();
        var c = DocumentController(q, key, plan.ControlTag, source);
        async Task<QuoteIssueCheckV1> Check() => DocumentData<QuoteIssueCheckV1>(
            await c.CheckIssue(q.Root, 1, IssueInput(plan), default), c);
        for (var i = 0; i < 2; i++) Assert.Equal("NOT_OBSERVED", (await Check()).Knowledge);
        await AssertDraft(h);
        // 核对确实跑过用途暂写后，沿用原夹具控制数据库时刻，模板撤回也不能掩盖计划的确定到期。
        Assert.True(probe.Inserts > 0);
        probe.FinalClock = plan.ExpiresAt;
        var boundary = await Check();
        Assert.Equal(("REJECTED", "QUOTE_PREVIEW_EXPIRED"), (boundary.Knowledge, boundary.Reason));
        Assert.Equal(key, boundary.Attempt!.CommandKey);
        source.Withdrawn = true;
        probe.FinalClock = plan.ExpiresAt.AddSeconds(59);
        Assert.NotEqual("QUOTE_ISSUE_PLAN_EXPIRED", (await Check()).Reason);
        probe.FinalClock = plan.ExpiresAt.AddMinutes(1);
        var expired = await Check();
        Assert.Equal("REJECTED", expired.Knowledge);
        Assert.Equal("QUOTE_ISSUE_PLAN_EXPIRED", expired.Reason);
        Assert.Equal(IssueInput(plan), expired.Attempt!.Request);
        probe.FinalClock = null;
        source.Withdrawn = false;
        await q.Owner.ExecuteAsync(q.Command(f.Seal, "REVISE"));
        Assert.Equal("QUOTE_ISSUE_SUPERSEDED", (await Check()).Reason);
        await AssertDraft(h);
    }

    private sealed class IssueLeaseProbe : DbCommandInterceptor
    {
        internal bool ChangeLease;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            // 只改变首次租约快照中的行版本。真实终检重读原行，避免探针写入先触发未提交事实门。
            if (ChangeLease && command.CommandText.Contains("FROM cp6_scope_authorization_v1.fences") &&
                command.CommandText.Contains("FOR UPDATE"))
            {
                const string projection = "row_version AS \"RowVersion\"";
                Assert.Contains(projection, command.CommandText);
                command.CommandText = command.CommandText.Replace(projection, "gen_random_uuid() AS \"RowVersion\"");
                ChangeLease = false;
            }
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0441C3_Disabled_restored_and_changed_scope_hide_registered_and_empty_commands()
    {
        var probe = new IssueLeaseProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer);
        var q = f.Quote;
        var source = new TemplateFixture();
        var plan = await PreviewForIssue(h, f, source);
        var input = IssueInput(plan);
        var key = Guid.NewGuid();
        var empty = Guid.NewGuid();
        async Task Hidden(Guid id, bool change)
        {
            var c = DocumentController(q, id, plan.ControlTag, source);
            foreach (var send in new Func<Task<IActionResult>>[] {
                () => c.Issue(q.Root, 1, input, default), () => c.CheckIssue(q.Root, 1, input, default),
                () => c.Recover(id, default), () => c.VersionDocument(q.Root, 1, default) })
            {
                probe.ChangeLease = change;
                AssertIssueHidden(c, await send());
                Assert.False(probe.ChangeLease);
            }
        }
        async Task Enable(bool enabled) => Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_scope_authorization_v1.fences SET enabled={enabled} WHERE tenant_id={h.Tenant} AND logical_domain='WF_AUTH'
            """));
        await Hidden(empty, true);
        await AssertDraft(h);
        var issued = await IssueDocument(f, source, plan, key);
        await Enable(false);
        await Hidden(key, false);
        await Hidden(empty, false);
        await Enable(true);
        await Hidden(key, true);
        var registered = DocumentController(q, key, plan.ControlTag, source);
        Assert.Equal(issued, DocumentData<QuoteIssuedV1>(await registered.Recover(key, default), registered));
        Assert.Equal(issued, DocumentData<QuoteIssueCheckV1>(await registered.CheckIssue(q.Root, 1, input, default), registered).Result);
        Assert.Equal(issued, await IssueDocument(f, source, plan, key));
        var other = DocumentController(q, empty, plan.ControlTag, source);
        AssertIssueHidden(other, await other.Recover(empty, default));
        Assert.Equal("QUOTE_ISSUE_SUPERSEDED", DocumentData<QuoteIssueCheckV1>(
            await other.CheckIssue(q.Root, 1, input, default), other).Reason);
        Assert.Equal(1, await UseReceiptCount(h));
    }
}
