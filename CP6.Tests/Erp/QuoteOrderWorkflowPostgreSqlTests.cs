using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0412D2_Tenant_order_fence_allows_unrelated_writes_and_rejects_concurrent_outbound()
    {
        var probe = new CorrectionProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var sale = (await CommitOrder(owner, f, await SourcePlan(owner, f))).Order!;
        var otherTenant = Guid.NewGuid();
        await using var other = server.Context(new TenantContext { CurrentTenantId = otherTenant });
        await using var sibling = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var checkedWrites = false;
        probe.Verify = async tx =>
        {
            await using var guard = await other.Database.BeginTransactionAsync();
            await other.Database.ExecuteSqlRawAsync("""
                LOCK TABLE public."T_WorkOrder", public."T_OutboundOrder", cp6_fin_credit_v1.booking_events
                IN ROW EXCLUSIVE MODE NOWAIT
                """);
            other.OutboundOrders.Add(new() { Id = Guid.NewGuid(), TenantId = otherTenant,
                OutboundNo = "第二租户", WebOrderNo = sale.Number, WarehouseCd = "W1" });
            await other.SaveChangesAsync();
            await guard.CommitAsync();
            sibling.OutboundOrders.Add(new() { Id = Guid.NewGuid(), TenantId = h.Tenant,
                OutboundNo = "同租户其他单", WebOrderNo = sale.Number + "-2", WarehouseCd = "W1" });
            await sibling.SaveChangesAsync();
            await using var pending = await sibling.Database.BeginTransactionAsync();
            await sibling.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='600ms'");
            sibling.OutboundOrders.Add(new() { Id = Guid.NewGuid(), TenantId = h.Tenant,
                OutboundNo = "正在作废的单", WebOrderNo = sale.Number, WarehouseCd = "W1" });
            // Npgsql 会将可重试的锁超时包装为 InvalidOperationException。核对原始数据库错误。
            var error = await Xunit.Record.ExceptionAsync(() => sibling.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(error?.GetBaseException()).SqlState);
            await pending.RollbackAsync();
            checkedWrites = true;
        };
        await CancelSale(CorrectionSales(h, f), sale.OrderId, "只取消本单");
        Assert.True(checkedWrites);
        Assert.Single((await PreviewBook(h, f)).Releases);
        Assert.True(await other.OutboundOrders.AnyAsync(x => x.WebOrderNo == sale.Number));
        var late = await Assert.ThrowsAsync<DbUpdateException>(() => sibling.SaveChangesAsync());
        Assert.Equal("ORDER_DRAFT_DISCARDED", Assert.IsType<PostgresException>(late.InnerException).MessageText);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D2_Notes_keep_proven_schedule_but_new_schedule_needs_current_unit()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var sales = CorrectionSales(h, f);
        var order = (await CommitOrder(owner, f, await SourcePlan(owner, f))).Order!;
        var head = await sales.ReadAsync(order.OrderId);
        var line = order.Source.Lines.Single();
        await GrantUomProfile(h);
        var unit = await ExistingProfile(h, line.Unit);
        var units = Units(h);
        var before = await units.ReadAsync(unit.Id, null);
        var quantity = new SalesDraftQuantityV1(line.Allocation.RequestedQuantity, DraftRef(unit.Owner, unit.Id, unit.Version, unit.Digest));
        await sales.SaveAsync(order.OrderId, "补交期", head.Etag, head.Draft! with
            { Schedules = [new(null, line.OrderLineId, quantity, null, null, null)] });
        await units.CommandAsync(Revise(before, before.Profile with { Name = "新版计量单位" }));
        head = await sales.ReadAsync(order.OrderId);
        await sales.SaveAsync(order.OrderId, "只改备注", head.Etag, head.Draft! with { Notes = "周一收货" });
        var updated = await sales.ReadAsync(order.OrderId);
        Assert.Equal("周一收货", updated.Draft!.Notes);
        Assert.Equal(Digest(head.Draft!.Schedules), Digest(updated.Draft.Schedules));
        await DraftFailure(() => sales.SaveAsync(order.OrderId, "旧版新交期", updated.Etag,
            updated.Draft with { Schedules = [updated.Draft.Schedules.Single() with { ScheduleId = null }] }),
            "ORDER_DRAFT_QUOTE_UNIT_STALE", 422);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D2_Wire_contract_returns_deadline_and_current_release_without_rewriting_history()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var sales = CorrectionSales(h, f);
        var current = await owner.CurrentAcceptance(f.Root, 1, default);
        var receipt = await owner.ReadAsync(f.Root);
        var state = receipt.State;
        var head = new
        {
            receipt.OperationId, receipt.Action, receipt.IntentDigest, receipt.ETag, receipt.Outcome, state.QuoteId,
            state.Revision, state.Phase, state.VersionNo, state.EvidenceMode, state.Body, state.Sources,
            recoveryScope = new { state.TenantId, state.EnvironmentId, actorId = h.User, impersonatorId = "SELF" },
            submissionId = state.Review?.SubmissionId, decisionId = state.Review?.DecisionId,
            decision = state.Review?.Decision, applicationId = state.Review?.ApplicationId,
            state.CopiedFrom, state.CopiedVersion, state.Legacy, state.LegacyFields,
            totals = state.Version?.Content.Totals, versionDigest = state.Version?.Digest,
            disclosures = state.Version?.Content.Disclosures, conditions = state.Version?.Content.Engineering.Basis?.Conditions
        };
        var prepared = await owner.PrepareOrderIntent(f.Root, 1, IntentInput(f), IntentHeaders(Guid.NewGuid()), default);
        var plan = await owner.PreviewOrderSource(f.Root, 1, new(prepared.Intent.OrderIntentId, "SALES"),
            IntentHeaders(Guid.NewGuid()), default);
        var created = await CommitOrder(owner, f, plan);
        var draft = await sales.ReadAsync(created.Order!.OrderId);
        var save = await sales.SaveAsync(draft.OrderId, Guid.NewGuid().ToString("D"), draft.Etag, draft.Draft! with { Notes = "已核对" });
        var cancel = await CancelSale(sales, draft.OrderId, Guid.NewGuid().ToString("D"));
        var latest = await owner.ReadOrderIntent(f.Root, created.Intent.OrderIntentId, default);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var sample = JsonSerializer.SerializeToElement(new { head, current, prepared, plan, created, draft, save, cancel, latest }, options);
        if (Environment.GetEnvironmentVariable("CP6_QUOTE_SAMPLE_OUTPUT") is { Length: > 0 } file)
            await File.WriteAllTextAsync(file, sample.GetRawText());
        Assert.Equal(Digest(created), Digest(await owner.RecoverCommand(created.CommandKey, default)));
        Assert.Equal(Digest(prepared), Digest(await owner.RecoverCommand(prepared.CommandKey, default)));
        Assert.True(sample.GetProperty("latest").GetProperty("released").GetBoolean());
        Assert.True(sample.GetProperty("draft").GetProperty("quoteLines").GetArrayLength() > 0);
        var preview = sample.GetProperty("plan").GetProperty("preview");
        Assert.Equal(f.Decision.ControlTag, preview.GetProperty("controlTag").GetString());
        Assert.True(preview.GetProperty("validUntil").GetDateTimeOffset() <= f.Seal.Content.Body.ValidUntilUtc);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D2_Released_version_one_allows_acceptance_and_new_order_on_version_two()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var q = f.Offer.Fixture.Quote;
        var first = await CommitOrder(owner, f, await SourcePlan(owner, f));
        await CancelSale(CorrectionSales(h, f), first.Order!.OrderId, "原单作废");
        f.Offer.Source.Reply("REVOKE_ACCEPTANCE", f.Decision.RecordedAt.AddTicks(10));
        var stop = AcceptanceApi(owner, Guid.NewGuid(), f.Decision.ControlTag);
        var request = (await AcceptancePlan(f.Offer, stop)).Request;
        Assert.Equal("WITHDRAWN", AcceptanceData<QuoteActionReceiptV1>(stop, await stop.Accept(f.Root, 1, request, default)).Status);
        var next = AcceptanceApi(owner, Guid.NewGuid(), f.Offer.Fixture.Seal.ETag);
        AcceptanceData<QuoteActionReceiptV1>(next, await next.Negotiate(f.Root, 1, new("重新协商"), default));
        var draft = await SaveOffer(q with { Created = await owner.ReadAsync(f.Root) });
        var review = await owner.ExecuteAsync(q.Command(draft, "SUBMIT") with { Engineering = q.Technical });
        var seal = await f.Offer.Fixture.Approve(review);
        var templates = new TemplateFixture();
        var list = DocumentController(q, Guid.NewGuid(), seal.ETag, templates);
        var options = DocumentData<QuoteTemplateReadV1>(await list.Templates(q.Root, new(2), default), list);
        var preview = DocumentController(q, Guid.NewGuid(), options.ControlTag, templates);
        var plan = DocumentData<QuotePreviewCheckV1>(await preview.IssuePreview(q.Root, 2,
            new(options.Templates.Single(), options.PreviousPlanId, false), default), preview).Plan!;
        var issue = DocumentController(q, Guid.NewGuid(), plan.ControlTag, templates);
        var issued = DocumentData<QuoteIssuedV1>(await issue.Issue(q.Root, 2, IssueInput(plan), default), issue);
        var doc = DocumentData<QuotePublicDocumentV1>(await issue.VersionDocument(q.Root, 2, default), issue);
        var basis = QuoteAcceptanceStoreV1.Basis(seal.State.Version!, doc);
        var reply = new CustomerReply(new(new("CustomerEvidenceOwner", Guid.NewGuid(), "1", Digest(basis), "ACCEPT"),
            basis, Guid.NewGuid(), "ACCEPT", "WHOLE_VERSION", false, issued.IssuedAt, issued.IssuedAt));
        var fixture = f.Offer.Fixture with { Seal = seal };
        var consumer = AcceptanceApi(DirectOwner(h, fixture, evidence: reply), Guid.NewGuid(), issued.IssuedTag);
        var read = AcceptanceData<QuoteEvidenceReadV1>(consumer, await consumer.Evidence(q.Root, new(2, reply.Value!.Reference.Id), default));
        var permission = AcceptanceData<QuoteAcceptancePlanV1>(consumer, await consumer.Preview(q.Root, 2, new(read), default));
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(consumer, await consumer.Accept(q.Root, 2, permission.Request, default));
        var newer = new LedgerSample(new(fixture, issued, reply), accepted);
        var sales = SalesQuote(h, newer);
        var intent = await sales.PrepareOrderIntent(q.Root, 2, IntentInput(newer, "新版首批"), IntentHeaders(Guid.NewGuid()), default);
        var second = await sales.PreviewOrderSource(q.Root, 2, new(intent.Intent.OrderIntentId, "SALES"), IntentHeaders(Guid.NewGuid()), default);
        var order = await sales.RequestOrderSource(q.Root, 2, OrderBody(second), SourceHeaders(newer, second, Guid.NewGuid()), default);
        Assert.Equal(2, order.Order!.Source.VersionNo);
        Assert.NotEqual(first.Order.OrderId, order.Order.OrderId);
        Assert.Equal(Digest(first), Digest(await owner.RecoverCommand(first.CommandKey, default)));
        var book = await PreviewBook(h, newer);
        Assert.Equal(first.Order.OrderId, Assert.Single(book.Releases).OrderId);
        Assert.Equal(2, book.Claims.Length);
    }

    [Fact]
    public void WP0412D2Volume_Owner_prices_alone_exceed_the_approval_snapshot_limit_at_200_lines()
    {
        var (body, sources) = FormalQuoteRulesTests.Service();
        var lines = Enumerable.Range(1, 200).Select(index => body.Lines[0] with
            { LineId = Guid.NewGuid(), DisplaySequence = index }).ToArray();
        var original = ApprovalCanonicalV2.Bytes(new
        {
            Body = body with { Lines = lines, EngineeringLineId = lines[0].LineId },
            Sources = sources with { Lines = lines.Select(l => sources.Lines[0] with { LineId = l.LineId }).ToArray() }
        });
        Console.WriteLine($"200 行档案价的正文与来源下界 {original.Length} 字节");
        Assert.True(original.Length > 262144);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D2Volume_Full_200_lines_remain_distinct_through_order_draft_and_release()
    {
        await using var h = await Seed();
        var fixture = await DirectSeal(h, estimate => DirectIdentity(h,
            (estimate.Versions[0].Customer.Id, estimate.SourceFixture.Customer)),
            saveOffer: SaveOffer, sealOffer: SealOffer, configure: (body, sources) =>
            {
                // 固定审批快照上限不变。使用合同支持的独立议价场景，完整走送审、接受和转单。
                var first = body.Lines.Single() with { PriceSource = "MANUAL_PROPOSED", PriceRef = null,
                    PriceReason = "同批议价", LineTerms = null };
                var lines = Enumerable.Range(1, 200).Select(index => index == 1 ? first :
                    first with { LineId = Guid.NewGuid(), DisplaySequence = index }).ToArray();
                var source = sources.Lines.Single() with { Price = null };
                return (body with { Lines = lines },
                    sources with { Policy = sources.Policy with { AllowManualPrice = true },
                        Lines = lines.Select(l => source with { LineId = l.LineId }).ToArray() });
            });
        var frozen = fixture.Seal.State.Review!.Submission!.Snapshot;
        Console.WriteLine($"200 行议价审批快照 {Convert.FromBase64String(frozen.CanonicalBytesBase64).Length} 字节");
        var f = await ReadyOrder(h, fixture);
        var owner = SalesQuote(h, f);
        var sales = CorrectionSales(h, f);
        var plan = await SourcePlan(owner, f);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var created = await CommitOrder(owner, f, plan);
        timer.Stop();
        var draft = await sales.ReadAsync(created.Order!.OrderId);
        Assert.Equal(200, draft.Draft!.Lines.Select(x => x.OrderLineId).Distinct().Count());
        Assert.Equal(200, created.Order.Source.Lines.Select(x => x.Allocation.LineId).Distinct().Count());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(draft.Draft, JsonSerializerOptions.Web).Length;
        Assert.InRange(bytes, 1, 2 * 1024 * 1024);
        Console.WriteLine($"200 行建单 {timer.ElapsedMilliseconds} 毫秒，保存正文 {bytes} 字节");
        await sales.SaveAsync(draft.OrderId, "满载备注", draft.Etag, draft.Draft with { Notes = "核对全部行" });
        await CancelSale(sales, draft.OrderId, "整份作废");
        Assert.Single((await PreviewBook(h, f)).Releases);
    }
}
