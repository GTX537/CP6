using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0412FX_Sales_original_keeps_sealed_quote_rate_and_amounts_after_successor()
    {
        await using var h = await Seed();
        var board = await FxSetup(h, "qtn-sales-fx", legal: DirectLegal);
        await using var host = board.Host;
        var root = await FxCreate(board, "SIM-A");
        var first = (await FxPublish(board, root)).GetProperty("versionId").GetGuid();
        var rate = await new FxPublicationStoreV1(h.Db, board.Ledger, committedHistory: true)
            .Latest<FxVersion>(root, "RATE", first, default);
        Assert.NotNull(rate);
        var reference = new QuoteRefV1("FIN-FX-01", first, rate.Sequence,
            MainOwnerOperationJournalV1.Digest(BusinessPartnerWorkspaceV1.Canonical(rate)), "RATE_VERSION");
        var basis = new QuoteFxBasisV1(root, reference, rate.Content.Rate, "CNY", "USD", GlBusinessDay.AddDays(3));
        var scope = new ManufacturingFinanceScopeV1(h.Db, ScopeEnvironment.ToString("D"));
        var context = await scope.IssueContextAsync(board.Ledger, h.User, default);
        var fx = new DirectFx(basis, new(h, context), new(h.Db, null!, scope));

        var fixture = await DirectSeal(h, estimate => CnyCustomer(h, estimate), fx: fx,
            saveOffer: SaveOffer, sealOffer: SealOffer, configure: (body, sources) =>
            {
                var (quote, terms) = ThirdsQuote(body, sources);
                var line = terms.Lines.Single();
                return (quote with { Currency = "USD" }, terms with { CurrencyCode = "USD",
                    Lines = [line with { Price = line.Price! with { Currency = "USD" } }] });
            });
        var offer = await PublishOffer(h, fixture, new());
        var c = AcceptanceApi(DirectOwner(h, fixture, fx.Ledger, evidence: offer.Source, rates: fx.Owner),
            Guid.NewGuid(), offer.Issued.IssuedTag);
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(offer.Root, 1, (await AcceptancePlan(offer, c)).Request, default));
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.prepare");
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.read");
        var f = await GrantPreview(h, new(offer, accepted));
        var owner = DirectOwner(h, f.Offer.Fixture, fx.Ledger, evidence: offer.Source, rates: fx.Owner,
            salesCreation: SalesDraftOwnerFor(h));
        var plan = await TakeOne(owner, f, "核对原报价率");
        var before = await h.Db.Orders.CountAsync();
        var command = Guid.NewGuid();
        var result = await CommitOrder(owner, f, plan, command);
        Assert.Equal(command, result.CommandKey);
        Assert.Equal(plan.Preview!.PlanId, result.Order!.PlanId);
        await CheckHistory(first);

        // 同一率日的新版本覆盖报价业务日。原号查询不应改用当前命中版本。
        await board.Maker.Write($"/rates/{root}/revisions", FxInput(await FxHead(board.Maker, root),
            new { draft = FxContent(GlBusinessDay.AddDays(2), false, "0.000000000001") }));
        var successor = (await FxPublish(board, root)).GetProperty("versionId").GetGuid();
        Assert.NotEqual(first, successor);
        await CheckHistory(successor);

        async Task CheckHistory(Guid current)
        {
            await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            var read = h with { Db = db };
            var quotes = DirectOwner(read, f.Offer.Fixture, new LocalLedger(read, context), evidence: offer.Source,
                rates: new(db, null!, new ManufacturingFinanceScopeV1(db, ScopeEnvironment.ToString("D"))),
                salesCreation: SalesDraftOwnerFor(read));
            var sale = await ReadFxSale(read, f, result.Order.OrderId);
            var source = sale.Source;
            var subject = source.Subject;
            Assert.Equal((f.Root, 1L, f.Seal.Digest), (subject.QuoteId, subject.VersionNo, subject.SealDigest));
            Assert.Equal(plan.Intent.OrderIntentId, subject.IntentId);
            var seal = (await quotes.ReadAsync(subject.QuoteId, subject.VersionNo)).State.Version!;
            Assert.Equal(subject.SealDigest, seal.Digest);
            Assert.Equal(seal.Digest, Digest(seal.Content));
            Assert.Equal(Digest(seal), Digest(source.Quote));
            var original = Assert.IsType<QuoteFxBasisV1>(source.Quote.Content.Sources.Fx);
            Assert.Equal(basis, original);
            Assert.Equal(seal.Content.Sources.Fx, original);
            var decision = source.AcceptanceFact.Decision;
            Assert.Equal(accepted, decision);
            var plans = new QuoteAcceptanceStoreV1(db, ScopeEnvironment,
                new(db, ScopeEnvironment, "REAL", fixture.Quote.Protection));
            var held = await plans.ReadPlan(read.User, subject.QuoteId, subject.VersionNo, decision.Request.PlanId, default);
            Assert.Equal(original, held.Fx);
            await CheckPublishedQuoteRate(new(db, board.Ledger, committedHistory: true), original, board.Policy, current);

            var book = await PreviewBook(read, f);
            Assert.Equal(sale.Claim, Assert.Single(book.Claims));
            var allocation = Assert.Single(book.Set.Allocations);
            Assert.Equal((sale.AllocationId, "COMMITTED"), (allocation.AllocationId, allocation.State));
            Assert.Equal(2, book.Set.AllocationSetRevision);
            Assert.Empty(book.Releases);
            Assert.Equal(before + 1, await db.Orders.CountAsync());
            var recovered = Assert.IsType<QuoteIntentCommandV1>(await quotes.RecoverCommand(command, default));
            Assert.Equal(Digest(result), Digest(recovered));
            Assert.Equal((sale.OrderId, sale.ReceiptId, sale.AllocationId, sale.Source.Preview.PlanId),
                (recovered.Order!.OrderId, recovered.Order.ReceiptId, recovered.Order.AllocationId, recovered.Order.PlanId));
            Assert.Equal((subject.QuoteId, subject.VersionNo, seal.Digest, "USD"),
                (recovered.Order.Source.QuoteId, recovered.Order.Source.VersionNo, recovered.Order.Source.SealDigest,
                    recovered.Order.Source.Currency));
            Assert.Equal(sale.SourceDigest, recovered.Order!.SourceDigest);
            Assert.Equal(sale.FactSnapshotDigest, recovered.Order.FactSnapshotDigest);
            Assert.Equal(allocation.Digest, recovered.Order.AllocationDigest);
            Assert.Equal(Digest(book), Digest(await PreviewBook(read, f)));
            Assert.Equal(before + 1, await db.Orders.CountAsync());
        }
    }

    private static async Task<SalesOrderDraftOwnerV1.QuoteDraftReceipt> ReadFxSale(Harness h, LedgerSample f, Guid order)
    {
        var sales = CorrectionSales(h, f);
        var draft = await sales.ReadAsync(order);
        Assert.Equal(("QTN", "DRAFT", "1"), (draft.SourceKind, draft.Lifecycle, draft.EditingVersion));
        Assert.Null(draft.EffectiveVersion);
        var line = Assert.Single(draft.QuoteLines!);
        Assert.NotEqual(Guid.Empty, line.OrderLineId);
        var detail = await sales.ReadDetailsAsync(order, new("1", line.OrderLineId, null, ["sourceObject", "unitPrice"]));
        var evidence = Assert.IsType<SalesDraftEvidenceV1>(detail.Fields["sourceObject"]);
        Assert.Equal(new SalesDraftEvidenceV1("Main.QTN", "QTN/1", "1", f.Root.ToString("D"), "1", f.Seal.Digest), evidence);
        Assert.Equal("0.335", detail.Fields["unitPrice"]);

        var http = new OperationsHttp { HttpContext = h.Http };
        Task<Guid> Actor(CancellationToken _) => Task.FromResult(h.User);
        var writer = new OrderWriteOwnerV1(h.Db, http, Actor, h.Catalog.Capture);
        var reader = new OrderReadOwnerV1(h.Db, http, Actor, h.Catalog.Capture);
        return await writer.ExecuteDraftAsync(reader, false, async (access, ct) =>
        {
            var tx = (NpgsqlTransaction)h.Db.Database.CurrentTransaction!.GetDbTransaction();
            var sale = await sales.ReadQuoteSource(h.Db, tx, order, ct, access);
            Assert.NotNull(sale);
            var q = sale.Source.Quote.Content;
            Assert.Equal((f.Root, 1L, "USD", "USD"), (q.QuoteId, q.VersionNo, q.Body.Currency, q.Sources.CurrencyCode));
            Assert.Equal(("1", "0.1", "1.1"), (q.Totals.Net, q.Totals.Tax, q.Totals.Gross));
            var row = Assert.Single(sale.Source.Lines);
            Assert.Equal(line.OrderLineId, row.OrderLineId);
            Assert.Equal(Digest(line.Allocation), Digest(row.Allocation));
            var part = row.Allocation;
            var quoted = Assert.Single(q.Body.Lines);
            Assert.Equal(("3", "0.335", "10"), (quoted.Quantity, quoted.UnitPrice, q.Sources.TaxRate));
            Assert.Equal(quoted.LineId, part.LineId);
            Assert.Equal(("1", "0.335", "0.34", "0.03", "0.37", "0"),
                (part.RequestedQuantity, part.UnitPrice, part.Net, part.Tax, part.Gross, part.RoundingAdjustment));
            Assert.Equal(new QuoteAllocatedRangeV1("0", "1", "0.34", "0.03"), Assert.Single(part.Ranges));
            var bp = new BpUseParticipant(h.Db, f.Offer.Fixture.Quote.Protection, TimeProvider.System);
            Assert.Equal("CNY", (await bp.ReadQuoteSale(sale, ct)).Currency);
            return sale;
        }, default);
    }

    private static async Task CheckPublishedQuoteRate(FxPublicationStoreV1 store, QuoteFxBasisV1 original,
        Guid policy, Guid current)
    {
        var root = original.Root;
        var series = await store.Series().SingleAsync(s => s.Id == root);
        Assert.Equal((original.BaseCurrency, original.QuoteCurrency), (series.BaseCurrency, series.QuoteCurrency));
        var rate = await store.Latest<FxVersion>(root, "RATE", original.RateVersion.Id, default);
        Assert.NotNull(rate);
        Assert.Equal(new QuoteRefV1("FIN-FX-01", rate.Id, rate.Sequence,
            MainOwnerOperationJournalV1.Digest(BusinessPartnerWorkspaceV1.Canonical(rate)), "RATE_VERSION"), original.RateVersion);
        Assert.Equal(policy, rate.PolicyId);
        Assert.Equal(GlBusinessDay, rate.Content.RateDate);
        Assert.Equal("QUOTE_ESTIMATE", Assert.Single(rate.Content.AllowedUses));
        Assert.Equal("1234567890123456.123456789012", rate.Content.Rate);
        Assert.Equal(rate.Content.Rate, original.Rate);
        var timeline = await store.Latest<FxTimeline>(root, "TIMELINE", root, default);
        Assert.NotNull(timeline);
        var hit = Assert.Single(timeline.Segments, s => s.From <= original.BusinessDate &&
            (s.ToExclusive == null || s.ToExclusive > original.BusinessDate));
        Assert.Equal((policy, current), (hit.PolicyId, hit.VersionId));
        if (current == rate.Id) return;
        var next = await store.Latest<FxVersion>(root, "RATE", current, default);
        Assert.NotNull(next);
        Assert.Equal(rate.Id, next.PreviousVersionId);
        Assert.Equal(rate.Content.RateDate, next.Content.RateDate);
        Assert.Equal("0.000000000001", next.Content.Rate);
    }
}
