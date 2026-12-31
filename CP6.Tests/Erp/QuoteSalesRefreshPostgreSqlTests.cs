using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_M1_Real_sales_keeps_plan_on_customer_extension_and_rejects_expiry()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var input = await PreviewInput(owner, f);
        f.Offer.Source.Expires = DateTimeOffset.UtcNow.AddMinutes(2);
        var plan = await owner.PreviewOrderSource(f.Root, 1, input, IntentHeaders(Guid.NewGuid()), default);
        var check = input with { ExpectedPlanId = plan.Preview!.PlanId };
        f.Offer.Source.Expires = DateTimeOffset.UtcNow.AddMinutes(6);
        await owner.PreviewOrderSource(f.Root, 1, check, IntentHeaders(Guid.NewGuid()), default);
        await AssertRenewedProof(h, f, plan);
        f.Offer.Source.Expires = DateTimeOffset.UtcNow;
        var c = IntentApi(owner, Guid.NewGuid());
        Assert.Contains("CUSTOMER_EVIDENCE_CHANGED", AcceptanceRefusal(c,
            await c.PreviewOrderSource(f.Root, 1, check, default), 412));
        Assert.Equal(2, (await PreviewBook(h, f)).Previews.Length);
    }

    private static async Task AssertRenewedProof(Harness h, LedgerSample f, QuoteIntentCommandV1 plan)
    {
        var plans = (await PreviewBook(h, f)).Previews;
        var old = plans.Single(p => p.PlanId == plan.Preview!.PlanId).Sales!;
        var next = plans.Single(p => p.PlanId != plan.Preview!.PlanId).Sales!;
        Assert.True(next.ValidUntil > old.ValidUntil);
        Assert.Equal(old with { ValidUntil = next.ValidUntil }, next);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_M1_Same_finance_context_renewed_after_preview()
    {
        await using var h = await Seed();
        var board = await FxSetup(h, "qtn-sales", legal: DirectLegal);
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
        var fixture = await DirectSeal(h, fx: fx, saveOffer: SaveOffer, sealOffer: SealOffer);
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
        var input = await PreviewInput(owner, f);
        var plan = await owner.PreviewOrderSource(f.Root, 1, input, IntentHeaders(Guid.NewGuid()), default);
        Assert.Equal(context, await scope.IssueContextAsync(board.Ledger, h.User, default));
        await owner.PreviewOrderSource(f.Root, 1, input with { ExpectedPlanId = plan.Preview!.PlanId },
            IntentHeaders(Guid.NewGuid()), default);
        await AssertRenewedProof(h, f, plan);
    }
}
