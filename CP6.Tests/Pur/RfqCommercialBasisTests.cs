using System.Text;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;

namespace CP6.Tests.Pur;

public class RfqCommercialBasisTests
{
    private static readonly RfqRef Policy = new("MONEY", "SIMULATED-ROUND", "1");
    private static readonly DateTimeOffset Date = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

    internal static RfqBasisLine Line(string quantity, string mode = "ALL_UNITS")
    {
        var group = new RfqGroupKey("V1", "A", "USD", "D1", new("BP", "P1", "1"),
            new("QUOTE", "INDEPENDENT", "2"), new("PO", "SIMULATED-TARGET", "1"));
        RfqTier[] tiers = [new(null, "0", "100", "12"), new(null, "100", null, "10")];
        var validity = new RfqValidity("END_AT", Date.AddDays(-1), Date.AddDays(1), null, null);
        var fee = new RfqCharge(null, "运费", "FREIGHT", "KNOWN", "30", "USD", "GROUP", "F1", null, Policy);
        var terms = new RfqTerms(mode, "PER_ALLOCATION", "USD", "EA", "EA", "1", tiers, null, null,
            new("EXEMPT_WITH_BASIS", "T0", Policy), [fee], new(null, null, new(2027, 1, 1), null, "UNKNOWN",
                null, null, "BUYER"), validity, null, Policy);
        var line = Guid.NewGuid();
        return new(Guid.NewGuid(), line, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "SKU-A", quantity, "EA", group,
            terms, [new(new("PR", Guid.NewGuid().ToString("D"), "1"), Guid.NewGuid(), line, 1, quantity, "EA", line.ToString("D"))],
            null, new(1, 1, Policy), new(1, 1, Policy), new(2, "HALF_EVEN", Policy));
    }

    [Theory]
    [InlineData("ALL_UNITS", "1200.0000", 1)]
    [InlineData("PROGRESSIVE", "1400.0000", 2)]
    public void Real_allocation_uses_ordered_tiers_and_one_group_fee(string mode, string amount, int tiers)
    {
        var group = Assert.Single(RfqCommercialBasis.Freeze([Line("120", mode), Line("60", mode)], Date));
        var line = Assert.Single(group.Rows, x => x.Source.Quantity == "120");
        Assert.Equal(amount, line.GoodsAmount);
        Assert.Equal(tiers, line.AppliedTiers.Length);
        Assert.Equal("30.0000", Assert.Single(group.Charges).Amount);
    }

    [Fact]
    public void Quantity_policy_zero_price_and_delivery_capability_are_checked_without_default_values()
    {
        var source = Line("40");
        void Reject(RfqBasisLine line, string code) => Assert.Equal(code, Assert.Throws<OrderPriceCorrectionException>(() =>
            RfqCommercialBasis.Freeze([line], Date)).Message);
        Reject(source with { ToQuoteUom = new(1, 3, Policy) }, "RFQ_UOM_UNPROVEN");
        Reject(source with { Terms = source.Terms with { BillingMode = "UNRESOLVED" } }, "RFQ_TERMS_INCOMPLETE");
        Reject(source with { Terms = source.Terms with { MinimumOrderQty = "50" } }, "RFQ_TERMS_INCOMPLETE");
        Reject(source with { Terms = source.Terms with { Tiers = [new(null, "0", null, null)] } }, "RFQ_TIER_INVALID");
        var zero = source with { Terms = source.Terms with { Tiers = [new(null, "0", null, "0")] } };
        Reject(zero, "RFQ_ZERO_PRICE_UNPROVEN");
        var allowed = Assert.Single(RfqCommercialBasis.Freeze([zero with { Terms = zero.Terms with { ZeroPriceEvidenceRef = Policy } }], Date));
        Assert.Equal("0.0000", allowed.GoodsTotal);
        var target = new RfqPoCapabilities(["ALL_UNITS"], false, true, true, false, true, true);
        Assert.Equal("RFQ_TARGET_UNSUPPORTED", Assert.Throws<OrderPriceCorrectionException>(() => RfqRevisionOwner.CheckTarget(target, allowed)).Message);
        var pending = Assert.Single(RfqCommercialBasis.Freeze([source with { DeliveryResolution = "PENDING_PO_CONFIRMED" }], Date));
        Assert.Equal("RFQ_TARGET_UNSUPPORTED", Assert.Throws<OrderPriceCorrectionException>(() => RfqRevisionOwner.CheckTarget(target, pending)).Message);
        Reject(source with { Terms = source.Terms with { QuantityBasis = "CROSS_GROUP" } }, "RFQ_EXTENSION_NOT_ENABLED");
        Reject(source with { Terms = source.Terms with { Validity = source.Terms.Validity with { To = Date } } }, "RFQ_QUOTE_NOT_CURRENT");
        Reject(source with
        {
            Terms = source.Terms with
            {
                Charges = [source.Terms.Charges[0],
            source.Terms.Charges[0] with{OccurrenceKey="included",Knownness="INCLUDED",Amount=null,IncludedInComponentKey="GOODS"}]
            }
        }, "RFQ_FEE_OCCURRENCE_CONFLICT");
    }

    [Fact]
    public void Group_fee_cannot_cross_currency_or_change_its_origin_and_grants_cannot_repeat()
    {
        var a = Line("1"); var b = Line("2");
        void Reject(RfqBasisLine second, string code) =>
            Assert.Equal(code, Assert.Throws<OrderPriceCorrectionException>(() => RfqCommercialBasis.Freeze([a, second], Date)).Message);
        Reject(b with { Group = b.Group with { SettlementCurrency = "EUR" } }, "RFQ_FEE_OCCURRENCE_CONFLICT");
        Reject(b with { Terms = b.Terms with { Charges = [b.Terms.Charges[0] with { SourceRef = Policy with { Version = "2" } }] } },
            "RFQ_FEE_OCCURRENCE_CONFLICT");
        Reject(b with { SourceShares = a.SourceShares }, "RFQ_SHARE_CONFLICT");
        var eur = b with { Group = b.Group with { SettlementCurrency = "EUR" }, Terms = b.Terms with { CurrencyCode = "EUR", Charges = [] } };
        Assert.Equal(2, RfqCommercialBasis.Freeze([a, eur], Date).Length);
    }

    [Fact]
    public void Foreign_fee_requires_a_direct_conversion_policy_and_retains_its_source_amount()
    {
        var row = Line("1");
        row = row with { Terms = row.Terms with { Charges = [row.Terms.Charges[0] with { CurrencyCode = "EUR", Amount = "1.005" }] } };
        var priced = RfqCommercialBasis.Evaluate(row, Date);
        var rate = new RfqComparisonRate("EUR", "USD", "1", "CONVERT", Policy);
        var policy = new RfqAmountPolicy("USD", "PER_COMPONENT", Date.AddDays(-1), Date.AddDays(1), [rate]);
        var fee = RfqRevisionOwner.ComparisonComponents(priced, "USD", row.Rounding, policy, Policy)[1];
        Assert.Equal(("1.0050", "1.0000", "EUR", "USD", Policy), (fee.Amount, fee.ComparisonAmount, fee.CurrencyCode, fee.ComparisonCurrency, fee.FxRef));
        Assert.Equal("1.0100", RfqCommercialBasis.ConvertAmount("1.005", "1", row.Rounding with { Mode = "HALF_UP" }));
        Assert.Equal("RFQ_FX_CONVERSION_REQUIRED", Assert.Throws<OrderPriceCorrectionException>(() =>
            RfqRevisionOwner.ComparisonComponents(priced, "USD", row.Rounding, policy with { Rates = [rate with { AmountUsage = "REFERENCE_ONLY" }] }, Policy)).Message);
        Assert.Null(Assert.Single(RfqCommercialBasis.Freeze([row], Date)).CommercialTotal);
    }

    [Fact]
    public void Quote_goods_and_fee_convert_separately_and_target_capability_is_required()
    {
        var a = Line("10");
        a = a with { Terms = a.Terms with { Charges = [a.Terms.Charges[0] with { CurrencyCode = "EUR" }] } };
        var group = Assert.Single(RfqCommercialBasis.Freeze([a], Date));
        var rule = new RfqAmountPolicy("EUR", "PER_COMPONENT", Date.AddDays(-1), Date.AddDays(1), [new("USD", "EUR", "2", "CONVERT", Policy)]);
        var components = RfqRevisionOwner.ComparisonComponents(group.Rows[0], "EUR", a.Rounding, rule, Policy);
        Assert.Equal("270.0000", RfqCommercialBasis.Total(components.Select(c => c.ComparisonAmount!)));
        Assert.Equal(("120.0000", "240.0000"), (components[0].Amount, components[0].ComparisonAmount));
        Assert.Null(components[1].FxRef);
        var target = new RfqPoCapabilities(["ALL_UNITS"], false, true, false, true, true, true);
        Assert.Equal("RFQ_TARGET_UNSUPPORTED", Assert.Throws<OrderPriceCorrectionException>(() => RfqRevisionOwner.CheckTarget(target, group)).Message);
        RfqRevisionOwner.CheckTarget(target with { CarriesForeignCharges = true }, group);
    }

    [Fact]
    public void Command_includes_outer_whitespace_while_business_digest_normalizes_sets_and_decimals()
    {
        const string left = """{"quantity":"1","grantRefs":[{"owner":"PR","id":"A","version":"1"},{"owner":"PR","id":"B","version":"1"}]}""";
        const string right = """{"grantRefs":[{"id":"B","owner":"PR","version":"1"},{"id":"A","owner":"PR","version":"1"}],"quantity":"1.000000"}""";
        byte[] Input(string raw) => RfqCommercialWire.CommandInput("post", "/api/pur/rfq/v1/decisions", Encoding.UTF8.GetBytes(raw));
        Assert.NotEqual(RfqCommercialWire.Hash(Input(left)), RfqCommercialWire.Hash(Input(" " + left + "\n")));
        Assert.Equal(RfqCommercialWire.Canonical(JsonDocument.Parse(left).RootElement),
            RfqCommercialWire.Canonical(JsonDocument.Parse(right).RootElement));
        var id = Guid.NewGuid();
        Assert.Equal(id, RfqCommercialWire.Id(id.ToString("D")));
        Assert.Throws<OrderPriceCorrectionException>(() => RfqCommercialWire.Id(id.ToString("B").ToUpperInvariant()));
    }

    [Fact]
    public void WP07_03_R1_canonical_business_sets_are_order_independent_and_lines_and_tiers_keep_their_order()
    {
        var row = Line("10");
        var secondCharge = row.Terms.Charges[0] with { EconomicTermKey = "另一费用", OccurrenceKey = "OTHER" };
        var tiers = new RfqTier[] { new(null, "0", "10", "12"), new(null, "10", null, "10") };
        var terms = row.Terms with { Tiers = tiers, Charges = [row.Terms.Charges[0], secondCharge] };
        var suppliers = new RfqInvited[] { new("V1", "R2", "MANUAL"), new("V2", "R1", "ADAPTER") };
        var pins = new RfqSourceOriginal[] { new("RECIPIENT", "R2", "1"), new("RECIPIENT", "R1", "1") };
        byte[] Canonical(RfqTerms commercial, RfqInvited[] invited, RfqSourceOriginal[] sources) =>
            RfqCommercialWire.Canonical(new { terms = commercial, suppliers = invited, sources });

        var expected = Canonical(terms, suppliers, pins);
        Assert.Equal(expected, Canonical(terms with { Charges = [.. terms.Charges.Reverse()] },
            [.. suppliers.Reverse()], [.. pins.Reverse()]));
        Assert.NotEqual(expected, Canonical(terms with { Tiers = [.. tiers.Reverse()] }, suppliers, pins));
        var firstLine = new RfqComparisonLine("A", "12", "EA", []);
        var secondLine = new RfqComparisonLine("Z", "15", "EA", []);
        Assert.NotEqual(RfqCommercialWire.Canonical(new { lines = new[] { firstLine, secondLine } }),
            RfqCommercialWire.Canonical(new { lines = new[] { secondLine, firstLine } }));
    }
}
