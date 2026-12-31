using System.Data.Common;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static QuoteOrderSourceInputV1 OrderBody(QuoteIntentCommandV1 plan) =>
        new(plan.Intent.OrderIntentId, plan.Preview!.PlanId);

    private static QuoteOfferHeadersV1 SourceHeaders(LedgerSample f, QuoteIntentCommandV1 plan, Guid command,
        string? control = null) => new([control ?? f.Decision.ControlTag], [plan.Intent.ETag], [], [command.ToString("D")]);

    private static Task<QuoteIntentCommandV1> CommitOrder(FormalQuoteOwnerV1 owner, LedgerSample f,
        QuoteIntentCommandV1 plan, Guid? command = null, string? control = null) =>
        owner.RequestOrderSource(f.Root, 1, OrderBody(plan), SourceHeaders(f, plan, command ?? Guid.NewGuid(), control), default);

    private static async Task<LedgerSample> ReadyOrder(Harness h, DirectQuote fixture, QuoteIntake? source = null)
    {
        var offer = await PublishOffer(h, fixture, new());
        var c = AcceptanceApi(DirectOwner(h, fixture, source: source, evidence: offer.Source), Guid.NewGuid(), offer.Issued.IssuedTag);
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(offer.Root, 1, (await AcceptancePlan(offer, c)).Request, default));
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.prepare");
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.read");
        return await GrantPreview(h, new(offer, accepted));
    }

    private static (QuoteBodyV1, QuoteSourcesV1) ThirdsQuote(QuoteBodyV1 body, QuoteSourcesV1 sources)
    {
        var line = body.Lines.Single() with { Quantity = "3", UnitPrice = "0.335" };
        var source = sources.Lines.Single();
        return (body with { Lines = [line] }, sources with
        {
            MinorDigits = 2, PriceDigits = 3, TaxKind = "ONE_RATE_EXCLUSIVE", TaxRate = "10",
            Lines = [source with { Price = source.Price! with { UnitPrice = line.UnitPrice! } }]
        });
    }

    private static async Task<QuoteIntentCommandV1> TakeOne(FormalQuoteOwnerV1 owner, LedgerSample sample,
        string reference, Guid? renewal = null)
    {
        var input = IntentInput(sample, reference);
        var request = input with { Lines = input.Lines.Select(l => l with { RequestedQuantity = "1" }).ToArray() };
        var intent = await owner.PrepareOrderIntent(sample.Root, 1, request, IntentHeaders(Guid.NewGuid()), default);
        return await owner.PreviewOrderSource(sample.Root, 1, new(intent.Intent.OrderIntentId, "SALES", null, renewal),
            IntentHeaders(Guid.NewGuid()), default);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_A2_One_intake_three_orders_and_selected_renewal_preserve_every_cent()
    {
        await using var h = await Seed();
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal, new Uri(OwnedHttpPort.Url()).Port);
        using var http = new HttpClient();
        var source = new QuoteIntake(bridge, http);
        var fixture = await DirectSeal(h, estimate => DirectIdentity(h,
            (estimate.Versions[0].Customer.Id, estimate.SourceFixture.Customer)),
            intake: source, saveOffer: SaveOffer, sealOffer: SealOffer, configure: ThirdsQuote);
        var f = await ReadyOrder(h, fixture, source);
        var owner = DirectOwner(h, f.Offer.Fixture, source: source, evidence: f.Offer.Source, salesCreation: SalesDraftOwnerFor(h));
        var lines = new List<QuoteAllocatedLineV1>();
        var workspace = MappingService(h, h.Db, fixture.Quote.Protection, source.Mapping);
        var orders = new HashSet<Guid>();
        var messages = await CountQuoteMessages(h, f);
        for (var i = 0; i < 3; i++)
        {
            Guid? renewal = i == 0 ? null : (await workspace.RenewMappingAsync(RenewalFor(fixture, source))).ProofId;
            var plan = await TakeOne(owner, f, $"第{i + 1}单", renewal);
            var reply = await CommitOrder(owner, f, plan);
            var order = reply.Order!;
            Assert.True(orders.Add(order.OrderId));
            Assert.Equal(renewal, order.Source.Mapping!.RenewalId);
            Assert.Equal(fixture.Quote.Host.Origin!.IntakeId, order.Source.SourceHandoff);
            Assert.Equal(Digest(reply), Digest(await owner.RecoverCommand(reply.CommandKey, default)));
            var line = Assert.Single(order.Source.Lines);
            Assert.NotEqual(Guid.Empty, line.OrderLineId);
            Assert.Equal("0.335", line.Allocation.UnitPrice);
            var range = Assert.Single(line.Allocation.Ranges);
            Assert.Equal(i.ToString(), range.From);
            Assert.Equal((i + 1).ToString(), range.To);
            lines.Add(line.Allocation);
        }
        Assert.Equal(new[] { "0.34", "0.33", "0.33" }, lines.Select(l => l.Net));
        Assert.Equal(new[] { "0.03", "0.04", "0.03" }, lines.Select(l => l.Tax));
        Assert.Equal(new[] { "0", "-0.01", "-0.01" }, lines.Select(l => l.RoundingAdjustment));
        Assert.Equal(5, await UseReceiptCount(h));
        Assert.Equal(messages, await CountQuoteMessages(h, f));
        var book = await PreviewBook(h, f);
        Assert.Equal(3, book.Claims.Length);
        Assert.Equal(4, book.Set.AllocationSetRevision);
        Assert.Equal(3, await h.Db.Orders.CountAsync(x => orders.Contains(x.Id) && x.OrderStatus == "DRAFT"));
        Assert.Empty(book.Releases);
    }

    private static Task<int> CountQuoteMessages(Harness h, LedgerSample f) => h.Db.Database.SqlQuery<int>($"""
        SELECT count(*)::int AS "Value" FROM cp6_quote_v1.outbox WHERE tenant_id={h.Tenant} AND quote_id={f.Root}
        """).SingleAsync();

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_B2_Alternate_command_points_back_only_to_the_same_complete_source()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var body = await PreviewInput(owner, f);
        var first = await owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        var changed = await owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        var result = await CommitOrder(owner, f, first);
        Assert.Equal(Digest(result), Digest(await CommitOrder(owner, f, first)));
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => CommitOrder(owner, f, changed));
        Assert.Equal("QUOTE_ORDER_SOURCE_CONFLICT", conflict.Message);
        conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => CommitOrder(owner, f, changed, result.CommandKey));
        Assert.Equal("COMMAND_KEY_REUSED", conflict.Message);
        Assert.Single((await PreviewBook(h, f)).Claims);
        Assert.Equal(3, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_C2_Original_fact_survives_two_corrections_and_next_order_requires_the_replacement()
    {
        await using var h = await Seed();
        var fixture = await DirectSeal(h, estimate => DirectIdentity(h,
            (estimate.Versions[0].Customer.Id, estimate.SourceFixture.Customer)),
            saveOffer: SaveOffer, sealOffer: SealOffer, configure: ThirdsQuote);
        var f = await ReadyOrder(h, fixture);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var assessments = new AssessmentFixture();
        var owner = DirectOwner(h, f.Offer.Fixture, evidence: f.Offer.Source, assessments: assessments,
            salesCreation: SalesDraftOwnerFor(h));
        var first = await CommitOrder(owner, f, await TakeOne(owner, f, "更正前"));
        var gap = assessments.Prepare(f.Offer, f.Decision, f.Decision.Fact, false);
        var second = await Correct(owner, await CorrectionPlan(owner, f.Decision, gap));
        Assert.Single(second.Request.Orders);
        var replace = assessments.Prepare(f.Offer, f.Decision, second.Fact, true);
        var third = await Correct(owner, await CorrectionPlan(owner, f.Decision, replace));
        Assert.Equal(Digest(first), Digest(await owner.RecoverCommand(first.CommandKey, default)));
        var plan = await TakeOne(owner, f, "更正后");
        var current = third.Request.Read.Assessment.Evidence!;
        f.Offer.Source.Earlier[current.Reference.Id] = f.Decision.Request.Evidence;
        var bad = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() =>
            CommitOrder(owner, f, plan, control: third.ControlTag));
        Assert.Equal((422, "ACCEPTANCE_EVIDENCE_REQUIRED"), (bad.Refusal.Status, bad.Refusal.Message));
        // 另一份证据的编号先被查证入口拒绝。再保持正确引用、只替换代表，检验整份证据相等。
        f.Offer.Source.Earlier[current.Reference.Id] = current with { CustomerActor = f.Decision.Request.Evidence.CustomerActor };
        var mixed = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() =>
            CommitOrder(owner, f, plan, control: third.ControlTag));
        Assert.Equal((412, "CUSTOMER_EVIDENCE_CHANGED"), (mixed.Refusal.Status, mixed.Refusal.Message));
        Assert.Single((await PreviewBook(h, f)).Claims);
        f.Offer.Source.Earlier[current.Reference.Id] = current;
        var next = await CommitOrder(owner, f, plan, control: third.ControlTag);
        var fact = next.Order!.Source.AcceptanceFact;
        Assert.Equal(third.Fact, fact.Current);
        Assert.Equal(new[] { f.Decision.Fact, second.Fact }, fact.Predecessors);
        Assert.Equal(current, fact.EffectiveEvidence);
        Assert.Equal(f.Decision.Request.Evidence, first.Order!.Source.AcceptanceFact.EffectiveEvidence);
        Assert.Equal(Digest(next), Digest(await owner.RecoverCommand(next.CommandKey, default)));
        Assert.Equal(2, (await PreviewBook(h, f)).Claims.Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_A3_Same_product_lines_stay_separate_and_other_line_invalidates_the_whole_plan()
    {
        await using var h = await Seed();
        var fixture = await DirectSeal(h, estimate => DirectIdentity(h,
            (estimate.Versions[0].Customer.Id, estimate.SourceFixture.Customer)),
            saveOffer: SaveOffer, sealOffer: SealOffer, configure: (body, sources) =>
            {
                var (v, p) = ThirdsQuote(body, sources);
                var second = v.Lines.Single() with { LineId = Guid.NewGuid(), DisplaySequence = 2, Quantity = "2" };
                return (v with { Lines = [v.Lines[0], second] },
                    p with { Lines = [p.Lines[0], p.Lines[0] with { LineId = second.LineId }] });
            });
        var f = await ReadyOrder(h, fixture);
        var owner = SalesQuote(h, f);
        async Task<QuoteIntentCommandV1> LinePlan(string reference, int index)
        {
            var input = IntentInput(f, reference);
            var request = input with { Lines = [input.Lines[index] with { RequestedQuantity = "1" }] };
            var intent = await owner.PrepareOrderIntent(f.Root, 1, request, IntentHeaders(Guid.NewGuid()), default);
            return await owner.PreviewOrderSource(f.Root, 1, new(intent.Intent.OrderIntentId, "SALES"),
                IntentHeaders(Guid.NewGuid()), default);
        }
        var old = await LinePlan("只取第一行", 0);
        var full = await SourcePlan(owner, f, "两行全量");
        await CommitOrder(owner, f, await LinePlan("只取第二行", 1));
        foreach (var plan in new[] { old, full })
        {
            var stale = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() => CommitOrder(owner, f, plan));
            Assert.Equal("QUOTE_PREVIEW_ALLOCATION_CHANGED", stale.Refusal.Message);
        }
        var over = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() =>
            owner.PreviewOrderSource(f.Root, 1, new(full.Intent.OrderIntentId, "SALES"), IntentHeaders(Guid.NewGuid()), default));
        Assert.Equal("QUOTE_ALLOCATION_EXCEEDED", over.Refusal.Message);
        Assert.Single((await PreviewBook(h, f)).Claims);
        Assert.Equal(3, await UseReceiptCount(h));
        var both = await CommitOrder(owner, f, await TakeOne(owner, f, "各取一份"));
        var lines = both.Order!.Source.Lines;
        Assert.Equal(2, lines.Select(x => x.OrderLineId).Distinct().Count());
        Assert.Equal(2, lines.Select(x => x.Allocation.LineId).Distinct().Count());
        Assert.Equal(new[] { "0", "1" }, lines.Select(x => x.Allocation.Ranges.Single().From).Order().ToArray());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_A4_Batch_fee_can_be_ordered_only_as_one_whole_charge()
    {
        await using var h = await Seed();
        var fixture = await DirectSeal(h, estimate => DirectIdentity(h,
            (estimate.Versions[0].Customer.Id, estimate.SourceFixture.Customer)),
            saveOffer: SaveOffer, sealOffer: SealOffer, configure: (body, sources) =>
            {
                var line = body.Lines.Single() with { Quantity = "1", Unit = "BATCH_COUNT" };
                var selection = sources.Lines.Single();
                return (body with { Lines = [line] }, sources with { Lines = [selection with
                {
                    Unit = selection.Unit with { Dimension = "BATCH_COUNT", UnitKey = "BATCH_COUNT" },
                    Price = selection.Price! with { Unit = "BATCH_COUNT" }
                }] });
            });
        var f = await ReadyOrder(h, fixture);
        var owner = SalesQuote(h, f);
        var input = IntentInput(f);
        var half = input with { Lines = [input.Lines.Single() with { RequestedQuantity = "0.5" }] };
        var invalid = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() =>
            owner.PrepareOrderIntent(f.Root, 1, half, IntentHeaders(Guid.NewGuid()), default));
        Assert.Equal("QUOTE_ALLOCATION_BATCH_INVALID", invalid.Refusal.Message);
        var order = await CommitOrder(owner, f, await SourcePlan(owner, f));
        var line = Assert.Single(order.Order!.Source.Lines);
        var range = Assert.Single(line.Allocation.Ranges);
        Assert.Equal(("0", "1", "0"), (range.From, range.To, range.Tax));
        Assert.Equal(f.Seal.Content.Totals.Net, line.Allocation.Net);
        Assert.Single((await PreviewBook(h, f)).Claims);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_B3_Cancel_wins_while_order_waits_without_leaving_a_sales_effect()
    {
        var probe = new IntentProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var plan = await SourcePlan(owner, f);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var monitor = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        probe.Hold = true;
        var cancel = owner.CancelOrderIntent(f.Root, plan.Intent.OrderIntentId, new("取消本批"),
            IntentHeaders(Guid.NewGuid(), plan.Intent.ETag), default);
        Task<QuoteIntentCommandV1> waiting;
        try
        {
            if (await Task.WhenAny(cancel, probe.Held.Task) == cancel) await cancel;
            waiting = CommitOrder(SalesQuote(h with { Db = other }, f), f, plan);
            await WaitForQuoteWriter(monitor, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "");
        }
        finally { probe.Release.TrySetResult(); }
        Assert.Equal("CANCELLED", (await cancel).Intent.State);
        Assert.Equal("QUOTE_INTENT_NOT_PREPARED",
            (await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() => waiting)).Refusal.Message);
        Assert.Empty((await PreviewBook(h, f)).Claims);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_C3_Right_endpoint_after_sales_use_rolls_back_draft_and_allocation()
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        var f = await PreviewSample(h);
        f.Offer.Source.Expires = DateTimeOffset.UtcNow.AddMinutes(5);
        var owner = SalesQuote(h, f);
        var plan = await SourcePlan(owner, f);
        var before = await h.Db.Orders.CountAsync();
        clock.Late = () => clock.FinalClock = PreviewDeadline(f.Offer.Source.Expires);
        var error = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() => CommitOrder(owner, f, plan));
        Assert.Equal(412, error.Refusal.Status);
        Assert.True(clock.ClockReads > 0);
        Assert.Equal(before, await h.Db.Orders.CountAsync());
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.Empty((await PreviewBook(h, f)).Claims);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_B4_Concurrent_commands_for_one_intent_return_only_the_original_order()
    {
        var probe = new IntentProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var plan = await SourcePlan(owner, f);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var monitor = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var firstKey = Guid.NewGuid();
        var laterKey = Guid.NewGuid();
        probe.Hold = true;
        var lead = CommitOrder(owner, f, plan, firstKey);
        Task<QuoteIntentCommandV1> waiting;
        try
        {
            if (await Task.WhenAny(lead, probe.Held.Task) == lead) await lead;
            waiting = CommitOrder(SalesQuote(h with { Db = other }, f), f, plan, laterKey);
            await WaitForQuoteWriter(monitor, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "");
        }
        finally { probe.Release.TrySetResult(); }
        var replies = await Task.WhenAll(lead, waiting);
        Assert.Equal(Digest(replies[0]), Digest(replies[1]));
        Assert.Equal(firstKey, replies[1].CommandKey);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.RecoverCommand(laterKey, default))).Status);
        Assert.Equal(3, await UseReceiptCount(h));
        Assert.Single((await PreviewBook(h, f)).Claims);
    }

    private sealed class SourceSavepointProbe : DbCommandInterceptor
    {
        internal Func<NpgsqlTransaction, Task>? AfterReceipt;
        private bool IsReceipt(DbCommand cmd) => AfterReceipt != null &&
            cmd.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations") &&
            cmd.Parameters.Cast<DbParameter>().Any(p => p.Value is string s && s == "Main.Erp.QuoteIntent.v1");

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (IsReceipt(command))
            {
                await command.Transaction!.SaveAsync("before_receipt", ct);
                await command.Transaction.SaveAsync("staged_receipt", ct);
            }
            return result;
        }

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData data,
            int result, CancellationToken ct = default)
        {
            if (IsReceipt(command)) await AfterReceipt!((NpgsqlTransaction)command.Transaction!);
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_D2_Staged_command_is_never_a_recovery_result_and_missing_receipt_aborts_commit()
    {
        var probe = new SourceSavepointProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var plan = await SourcePlan(owner, f);
        var key = Guid.NewGuid();
        var before = await h.Db.Orders.CountAsync();
        var vault = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", f.Offer.Fixture.Quote.Protection);
        var checks = 0;
        async Task Uncommitted()
        {
            Assert.Equal("ENGINEERING_QUOTE_UNCOMMITTED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => vault.OriginalIntent(h.User, key, default))).Message);
            checks++;
        }
        probe.AfterReceipt = async tx =>
        {
            Assert.NotNull(await vault.OriginalIntent(h.User, key, default, own: true));
            await Uncommitted();
            await tx.ReleaseAsync("staged_receipt");
            await Uncommitted();
            await tx.RollbackAsync("before_receipt");
            Assert.Null(await vault.OriginalIntent(h.User, key, default, own: true));
            await Uncommitted();
        };
        var refusal = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() => CommitOrder(owner, f, plan, key));
        Assert.Equal("QUOTE_ORIGINAL_UNAVAILABLE", refusal.Refusal.Message);
        Assert.Equal(3, checks);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RecoverCommand(key, default))).Status);
        Assert.Equal(before, await h.Db.Orders.CountAsync());
        Assert.Empty((await PreviewBook(h, f)).Claims);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_D3_Retry_reacquires_sources_and_only_the_second_attempt_survives()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var plan = await SourcePlan(owner, f);
        var holds = f.Offer.Source.Holds;
        var inserts = probe.Inserts;
        probe.AbortCount = 1;
        var committed = await CommitOrder(owner, f, plan);
        Assert.Equal(inserts + 2, probe.Inserts);
        Assert.True(f.Offer.Source.Holds >= holds + 2);
        Assert.Equal(committed.Order!.OrderId, Assert.Single((await PreviewBook(h, f)).Claims).OrderId);
        Assert.Equal(3, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_D1_Missing_adoption_or_last_audit_rolls_back_all_participants()
    {
        var probe = new IntentProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var plan = await SourcePlan(owner, f);
        var key = Guid.NewGuid();
        var before = await h.Db.Orders.CountAsync();
        probe.FailAudit = true;
        var error = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() => CommitOrder(owner, f, plan, key));
        Assert.Equal("AUDIT_UNAVAILABLE", error.Refusal.Message);
        probe.FailAudit = false;
        probe.OmitAdoption = true;
        await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() => CommitOrder(owner, f, plan, key));
        probe.OmitAdoption = false;
        Assert.Equal(before, await h.Db.Orders.CountAsync());
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.Empty((await PreviewBook(h, f)).Claims);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RecoverCommand(key, default))).Status);
        await CommitOrder(owner, f, plan, key);
        Assert.Single((await PreviewBook(h, f)).Claims);
    }
}
