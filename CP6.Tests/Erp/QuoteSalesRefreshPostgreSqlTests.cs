using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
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
        var fixture = await DirectSeal(h, estimate => CnyCustomer(h, estimate), fx: fx,
            saveOffer: SaveOffer, sealOffer: SealOffer, configure: (body, sources) =>
            {
                var line = sources.Lines.Single();
                return (body with { Currency = "USD" }, sources with { CurrencyCode = "USD", MinorDigits = 2,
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
        var input = await PreviewInput(owner, f);
        var plan = await owner.PreviewOrderSource(f.Root, 1, input, IntentHeaders(Guid.NewGuid()), default);
        Assert.Equal(context, await scope.IssueContextAsync(board.Ledger, h.User, default));
        await owner.PreviewOrderSource(f.Root, 1, input with { ExpectedPlanId = plan.Preview!.PlanId },
            IntentHeaders(Guid.NewGuid()), default);
        await AssertRenewedProof(h, f, plan);
        var result = await CommitOrder(owner, f, plan);
        Assert.Equal("USD", result.Order!.Source.Currency);
        var receipt = await h.Db.Database.SqlQuery<string>($"""
            SELECT receipt AS "Value" FROM main_bp.use_receipts
            WHERE tenant_id={h.Tenant} AND consumer_owner='Main.Sales' AND use_key={result.Order.UseId}
            """).SingleAsync();
        Assert.Equal("CNY", BpUseParticipant.ReadOriginal(receipt).Currency);
        Assert.Equal(Digest(result), Digest(await owner.RecoverCommand(result.CommandKey, default)));
    }

    private static async Task<DirectCustomer> CnyCustomer(Harness h, EstimateSheetPriceFixture estimate)
    {
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("commercialCurrency/CNY"u8));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.option_values VALUES({h.Tenant},{DirectLegal},'commercialCurrency','CNY','CNY',
                {BusinessPartnerWorkspaceV1.DirectoryOwner},'commercialCurrency/CNY','1',{digest},true)
            """);
        var ws = UseWorkspace(h, h.Db, estimate.SourceFixture.Protection);
        var options = await ws.ReadAsync("OPTIONS", null, DirectLegal, null, default);
        var code = "CNY" + Guid.NewGuid().ToString("N")[..13].ToUpperInvariant();
        var request = WorkspaceInput(new WorkspaceResponse(UseElement(options.Body), options.ETag, 200),
            code, "人民币结算客户", registration: "REGISTERED", complete: true, legal: DirectLegal);
        var body = System.Text.Json.JsonSerializer.SerializeToNode(request)!;
        body["identity"]!["commercialCurrency"] = "CNY";
        var preview = await ws.PostAsync("CREATE_PREVIEW", UseElement(body), null, null, null, default);
        var payload = UseElement(preview.Body);
        Assert.True(payload.GetProperty("canApply").GetBoolean());
        var result = await ws.PostAsync("CREATE", UseElement(new { preview = payload.GetProperty("reference") }),
            preview.ETag, Guid.NewGuid().ToString("D"), null, default);
        return await DirectIdentity(h, (UseElement(result.Body).GetProperty("receipt").GetProperty("bp").GetProperty("bpId").GetGuid(), code));
    }
}
