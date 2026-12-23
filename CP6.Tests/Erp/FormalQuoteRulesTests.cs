using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Core.Auth;
using CP6.Core.Services.Sys;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace CP6.Tests.Erp;

public sealed class FormalQuoteRulesTests
{
    [Theory]
    [InlineData(nameof(FormalQuoteController.Create))]
    [InlineData(nameof(FormalQuoteController.Change))]
    [InlineData(nameof(FormalQuoteController.Review))]
    public async Task Command_filter_allows_read_only_recovery_but_hides_denied_query(string method)
    {
        var filter = Assert.Single(typeof(FormalQuoteController).GetMethod(method)!
            .GetCustomAttributes(typeof(RequirePermissionAttribute), true).Cast<RequirePermissionAttribute>());
        var permissions = new Mock<IPermissionService>();
        permissions.Setup(x => x.HasActionAsync(FormalQuoteOwnerV1.Resource, "query")).ReturnsAsync(true);
        using var services = new ServiceCollection().AddSingleton(permissions.Object).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var context = new AuthorizationFilterContext(new ActionContext(http, new(), new()), []);
        await filter.OnAuthorizationAsync(context);
        Assert.Null(context.Result);
        permissions.Setup(x => x.HasActionAsync(FormalQuoteOwnerV1.Resource, "query")).ReturnsAsync(false);
        await filter.OnAuthorizationAsync(context);
        var denied = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(404, denied.StatusCode);
        Assert.Equal("""{"code":404,"message":"RESOURCE_NOT_FOUND"}""", System.Text.Json.JsonSerializer.Serialize(denied.Value));
    }

    internal static readonly DateTimeOffset Instant = new(2026, 10, 15, 10, 0, 0, TimeSpan.Zero);

    internal static QuoteRefV1 Ref(string owner) => new(owner, Guid.NewGuid(), "1", new string('a', 64), "QUOTE_READ");

    internal static (QuoteBodyV1 Body, QuoteSourcesV1 Sources) Service(EngineeringSourceRefV1? product = null,
        DateTimeOffset? observed = null)
    {
        var now = observed ?? Instant;
        var customer = Ref("Main.BP");
        product ??= new(EngineeringProductValuesV1.BusinessOwner, Guid.NewGuid(), "2", new string('b', 64));
        var price = new QuotePriceV1(Ref("Main.Price"), customer.Id, product, "HOUR", "JPY", "5000", "1", "8",
            now.AddDays(-1), now.AddDays(1), Ref("Main.Price"));
        var line = new QuoteLineV1(Guid.NewGuid(), 1, "现场校准", null, product, "SERVICE", "2", "HOUR",
            "5000", "OWNER_PRICE", price.Reference, null, null, null, false, "两小时服务，不提供库存或制造");
        var body = new QuoteBodyV1("QTN-LEGAL", "B01", "S01", "校准报价", "直接委托", "OFFER-27",
            "STANDARD_FORMAL", customer, "JPY", now.AddDays(2), new(2027, 5, 1), new(), [line], line.LineId);
        var unit = new QuoteUnitV1(Ref("Main.UOM"), "HOUR", "TIME", 2);
        var sources = new QuoteSourcesV1(Ref("Main.Base"), Ref("Main.Staff"), customer, "CUSTOMER-18",
            "演示客户", Ref("Main.Currency"), "JPY", 0, 0, Ref("Main.Tax"), "EXEMPT", "0",
            new(Ref("Main.ReviewPolicy"), false, false, true, 1), [new(line.LineId, product, "SERVICE", unit, price)],
            now.AddDays(1));
        return (body, sources);
    }

    [Fact]
    public void Service_nonprinted_line_counts_and_manual_requires_separate_policy()
    {
        var (body, sources) = Service();
        var totals = FormalQuoteRulesV1.Calculate(body, sources, Instant);
        Assert.Equal(("10000", "0", "10000"), (totals.Net, totals.Tax, totals.Gross));
        var manual = body with { Lines = [body.Lines[0] with { PriceSource = "MANUAL_PROPOSED", PriceRef = null, PriceReason = "现场议价" }] };
        var manualSources = sources with { Lines = [sources.Lines[0] with { Price = null }] };
        Assert.Throws<OrderPriceCorrectionException>(() => FormalQuoteRulesV1.Calculate(manual, manualSources, Instant));
        var permitted = manualSources with { Policy = sources.Policy with { AllowManualPrice = true } };
        Assert.Equal("10000", FormalQuoteRulesV1.Calculate(manual, permitted, Instant).Net);
    }

    [Fact]
    public void Exact_price_scope_version_proof_quantity_and_expiry_cannot_be_replaced()
    {
        var (body, sources) = Service();
        var price = sources.Lines[0].Price!;
        foreach (var wrongOwner in new[] { "", null, "Main.Price" })
        {
            var product = price.Product with { Owner = wrongOwner! };
            var changedBody = body with { Lines = [body.Lines[0] with { Product = product }] };
            var changedSources = sources with { Lines = [sources.Lines[0] with
                { Product = product, Price = price with { Product = product } }] };
            Assert.Throws<OrderPriceCorrectionException>(() => FormalQuoteRulesV1.Calculate(changedBody, changedSources, Instant));
        }
        foreach (var wrong in new[] { price with { BpId = Guid.NewGuid() }, price with { Unit = "EA" },
            price with { Product = price.Product with { Version = "3" } }, price with { Currency = "USD" },
            price with { MinimumQuantity = "3" }, price with { MaximumQuantity = "1" }, price with { ValidUntil = Instant },
            price with { ValidFrom = Instant.AddSeconds(1) }, price with { UnitPrice = "5100" },
            price with { Reference = price.Reference with { Version = "4" } }, price with { Proof = null! },
            price with { Proof = price.Proof with { Owner = "OTHER" } }, price with { Proof = price.Proof with { Digest = "" } } })
        {
            var changed = sources with { Lines = [sources.Lines[0] with { Price = wrong }] };
            Assert.Throws<OrderPriceCorrectionException>(() => FormalQuoteRulesV1.Calculate(body, changed, Instant));
        }
    }

    [Theory]
    [InlineData("1.005", "1", "0.1")]
    [InlineData("1.015", "1.02", "0.1")]
    [InlineData("1.05", "1.05", "0.1")]
    [InlineData("1.15", "1.15", "0.12")]
    public void Net_half_even_before_tax(string value, string net, string tax)
    {
        var (body, sources) = Service();
        var line = body.Lines.Single() with { Quantity = "1", UnitPrice = value };
        var source = sources.Lines.Single();
        var calculated = FormalQuoteRulesV1.Calculate(body with { Lines = [line] }, sources with
        {
            PriceDigits = 3, MinorDigits = 2, TaxKind = "ONE_RATE_EXCLUSIVE", TaxRate = "10",
            Lines = [source with { Price = source.Price! with { UnitPrice = value } }]
        }, Instant);
        Assert.Equal((net, tax), (calculated.Net, calculated.Tax));
    }

    [Theory]
    [InlineData("1e3")]
    [InlineData("1.00")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1000000000000000000")]
    public void Invalid_quantity_is_not_silently_normalized(string quantity)
    {
        var (body, _) = Service();
        Assert.Throws<OrderPriceCorrectionException>(() => FormalQuoteRulesV1.Draft(body with
        {
            Lines = [body.Lines[0] with { Quantity = quantity }]
        }));
    }

    [Fact]
    public void Header_overflow_and_unknown_tax_are_not_zero_or_partially_written()
    {
        var (body, sources) = Service();
        var original = body.Lines[0];
        var first = original with { UnitPrice = "300000000000000" };
        var second = first with { LineId = Guid.NewGuid(), DisplaySequence = 2 };
        var source = sources.Lines[0];
        var priced = source with { Price = source.Price! with { UnitPrice = first.UnitPrice! } };
        Assert.Equal("QUOTE_AMOUNT_OVERFLOW", Assert.Throws<OrderPriceCorrectionException>(() =>
            FormalQuoteRulesV1.Calculate(body with { Lines = [first, second] },
                sources with { Lines = [priced, priced with { LineId = second.LineId }] }, Instant)).Message);
        Assert.Throws<OrderPriceCorrectionException>(() =>
            FormalQuoteRulesV1.Calculate(body, sources with { TaxKind = "UNKNOWN" }, Instant));
    }
}
