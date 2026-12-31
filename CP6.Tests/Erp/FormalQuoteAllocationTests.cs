using System.Globalization;
using CP6.Core.Services.Erp;
using static CP6.Tests.Erp.FormalQuoteRulesTests;

namespace CP6.Tests.Erp;

public sealed class FormalQuoteAllocationTests
{
    private static readonly Guid Line = Guid.Parse("af6cbdf6-db14-4ada-a062-0e96293d0d92");
    private static readonly Guid Other = Guid.Parse("04f406e7-4ce6-4dc3-9f56-40ab030970e0");

    private static QuoteVersionV1 Version(string quantity = "3", string price = "0.335", string rate = "10",
        int scale = 0, int minor = 2, string dimension = "TIME", string unit = "HOUR", bool twoLines = false)
    {
        var (body, sources) = Service();
        var line = body.Lines[0] with { LineId = Line, Quantity = quantity, UnitPrice = price, Unit = unit };
        var original = sources.Lines[0];
        var source = original with
        {
            LineId = Line,
            Unit = original.Unit with { UnitKey = unit, Dimension = dimension, QuantityScale = scale },
            Price = original.Price! with { Unit = unit, UnitPrice = price, MinimumQuantity = "0", MaximumQuantity = null }
        };
        body = body with
        {
            EngineeringLineId = Line,
            Lines = twoLines ? [line, line with { LineId = Other, DisplaySequence = 2 }] : [line]
        };
        sources = sources with
        {
            PriceDigits = 6, MinorDigits = minor, TaxKind = rate == "0" ? "EXEMPT" : "ONE_RATE_EXCLUSIVE", TaxRate = rate,
            Lines = twoLines ? [source with { LineId = Other }, source] : [source]
        };
        var totals = FormalQuoteRulesV1.Calculate(body, sources, Instant);
        return new(Guid.NewGuid(), 1, null, body, sources, "1", totals, null!, null!, [], "SIMULATED", Instant, Guid.NewGuid());
    }

    private static QuoteAllocationV1 Claim(string from, string to, string state = "COMMITTED", Guid? line = null) =>
        new(Guid.NewGuid(), 1, 1, new string('a', 64), state, [new(line ?? Line, from, to)]);

    private static QuoteAllocationPlanV1 Plan(QuoteVersionV1 version, string requested, params QuoteAllocationV1[] claims) =>
        FormalQuoteRulesV1.Allocate(version, new(version.QuoteId, 1, claims), [new(Line, requested)]);

    private static QuoteAllocatedLineV1 Split(QuoteVersionV1 version, string requested, params QuoteAllocationV1[] claims) =>
        Assert.Single(Plan(version, requested, claims).Lines);

    private static void Reject(string code, Func<object> action) =>
        Assert.Equal(code, Assert.Throws<OrderPriceCorrectionException>(() => action()).Message);

    [Fact]
    public void WP0412B3_Sales_proof_needs_the_complete_subject_and_current_owner()
    {
        var hash = new string('a', 64);
        var target = new QuoteSalesSubjectV1(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
            hash, Guid.NewGuid(), 1, hash, "SALES", Guid.NewGuid(), hash);
        var proof = new QuoteSalesProofV1(target, SalesOrderDraftOwnerV1.Owner, Guid.NewGuid(), "1", hash,
            Instant.AddDays(1), true, true);
        Assert.True(FormalQuoteOwnerV1.ProvesSalesCreation(proof, target));
        foreach (var bad in new QuoteSalesProofV1?[] { null, proof with { Subject = null! },
            proof with { Subject = target with { Actor = Guid.NewGuid() } },
            proof with { Subject = target with { IntentId = Guid.NewGuid() } },
            proof with { Subject = target with { DepartmentId = Guid.NewGuid() } },
            proof with { Subject = target with { PlanDigest = "" } },
            proof with { Owner = "Main.QTN" }, proof with { Owner = null! }, proof with { Version = "" },
            proof with { Digest = null! }, proof with { Digest = "x" }, proof with { ProofId = Guid.Empty },
            proof with { Eligible = false }, proof with { HeldUntilCommit = false } })
            Assert.False(FormalQuoteOwnerV1.ProvesSalesCreation(bad, target));
    }

    [Fact]
    public void WP0412B3_Order_inventory_and_ledger_must_agree_without_double_counting()
    {
        var v = Version();
        var allocation = Claim("1", "2");
        var use = new QuoteFactImpactV1.Use(Guid.NewGuid(), Guid.NewGuid(), allocation.AllocationId, allocation.Digest);
        var inventory = new QuoteFactImpactV1.Inventory(Guid.NewGuid(), Guid.NewGuid(), v.QuoteId, 1, Guid.NewGuid(),
            allocation.Digest, 2, [use]);
        var claim = new QuoteOrderClaimV1(allocation.AllocationId, Guid.NewGuid(), use.OrderId, use.ReceiptId, use.SourceDigest);
        var book = new QuoteOrderBookV1(new(v.QuoteId, 2, [allocation]), [], [], [claim], []);
        FormalQuoteOwnerV1.CheckAdoptions(inventory, book);
        foreach (var inconsistent in new[] { book with { Claims = [] }, book with { Claims = [claim, claim] },
            book with { Claims = [claim with { OrderId = Guid.NewGuid() }] }, book with { Set = new(v.QuoteId, 1, []) } })
            Assert.Equal("QUOTE_ADOPTIONS_UNPROVEN", Assert.Throws<OrderPriceCorrectionException>(
                () => FormalQuoteOwnerV1.CheckAdoptions(inventory, inconsistent)).Message);
    }

    [Fact]
    public void WP0412B3_C2_Preview_keeps_the_middle_penny_and_original_unit_price()
    {
        var version = Version();
        var first = Claim("0", "1");
        var second = Claim("1", "2");
        var last = Claim("2", "3");
        QuoteAllocatedLineV1 Read(params QuoteAllocationV1[] claims) => Assert.Single(
            QuoteOrderSourcePreviewV1.From(Guid.NewGuid(), "SALES", version, Plan(version, "1", claims)).Lines);
        var a = Read();
        var b = Read(first);
        var c = Read(first, second);
        Assert.Equal(("0.34", "0.33", "0.33"), (a.Net, b.Net, c.Net));
        Assert.Equal(("0.03", "0.04", "0.03"), (a.Tax, b.Tax, c.Tax));
        var again = Read(first, second with { State = "OWNER_RELEASED", Revision = 2 }, last);
        Assert.Equal(("0.335", "-0.01", "0.37"), (again.UnitPrice, again.RoundingAdjustment, again.Gross));
        Assert.Equal(new QuoteAllocatedRangeV1("1", "2", "0.33", "0.04"), Assert.Single(again.Ranges));
    }

    [Fact]
    public void WP0412B3_C3_Preview_preserves_line_identity_and_rejects_partial_batch_or_truncation()
    {
        var v = Version("401", twoLines: true);
        var claims = Enumerable.Range(0, 200).Select(i => Claim(Dec(2 * i + 1), Dec(2 * i + 2))).ToArray();
        QuoteOrderSourcePreviewV1 Both(string q) => QuoteOrderSourcePreviewV1.From(Guid.NewGuid(), "SALES", v,
            FormalQuoteRulesV1.Allocate(v, new(v.QuoteId, 201, claims), [new(Other, "1"), new(Line, q)]));
        var result = Both("200");
        Assert.Equal(2, result.Lines.Length);
        Assert.Equal(200, result.Lines.Single(l => l.LineId == Line).Ranges.Length);
        Assert.Equal("0", Assert.Single(result.Lines.Single(l => l.LineId == Other).Ranges).From);
        Reject("QUOTE_ALLOCATION_RANGE_LIMIT", () => Both("201"));
        var batch = Version("1", scale: 1, dimension: "BATCH_COUNT", unit: "BATCH_COUNT");
        Reject("QUOTE_ALLOCATION_BATCH_INVALID", () => Plan(batch, "0.5"));
        Assert.Equal("1", Assert.Single(Split(batch, "1").Ranges).To);
    }

    [Fact]
    public void WP0412B3_C4_Rechecking_binds_all_allocations_and_never_substitutes_the_same_balance()
    {
        var version = Version("5", twoLines: true);
        var other = Claim("0", "1", line: Other);
        var original = Plan(version, "1");
        var occupied = Plan(version, "1", other);
        var released = Plan(version, "1", other with { State = "OWNER_RELEASED", Revision = 2 });
        Assert.Equal(FormalQuoteRulesV1.Digest(original.Lines), FormalQuoteRulesV1.Digest(released.Lines));
        foreach (var changed in new[] { occupied, released, original with
                 { Vector = original.Vector with { AllocationSetRevision = 3 } } })
            Assert.Equal("QUOTE_PREVIEW_ALLOCATION_CHANGED", Assert.Throws<OrderPriceCorrectionException>(
                () => QuoteOrderSourcePreviewV1.RequireSameAllocation(original, changed)).Message);
        QuoteOrderSourcePreviewV1.RequireSameAllocation(original, Plan(version, "1"));
    }

    [Fact]
    public void Thirds_reuse_middle_and_preserve_sealed_digest_and_tax()
    {
        var version = Version();
        Assert.Equal("3e31b2c4d54a3a228cf8ea9d00db5dbf65231fa4c5b7face8f506f40a5dafa2a",
            FormalQuoteRulesV1.Digest(version.Totals));
        var first = Claim("0", "1");
        var middle = Claim("1", "2");
        var last = Claim("2", "3");
        var a = Split(version, "1");
        var b = Split(version, "1", first);
        var c = Split(version, "1", middle, first);
        Assert.Equal(("0.34", "0.33", "0.33"), (a.Net, b.Net, c.Net));
        Assert.Equal(("0.03", "0.04", "0.03"), (a.Tax, b.Tax, c.Tax));
        Assert.Equal(("0", "-0.01", "-0.01"), (a.RoundingAdjustment, b.RoundingAdjustment, c.RoundingAdjustment));
        var again = Split(version, "1", last, middle with { State = "OWNER_RELEASED", Revision = 2 }, first);
        Assert.Equal(new QuoteAllocatedRangeV1("1", "2", "0.33", "0.04"), Assert.Single(again.Ranges));
        Assert.Equal(("0.335", "-0.01", "0.37"), (again.UnitPrice, again.RoundingAdjustment, again.Gross));
    }

    [Fact]
    public void Tax_uses_rounded_net_and_adjustment_can_be_positive()
    {
        var small = Split(Version("1", "0.0051", "60"), "1");
        Assert.Equal(("0.01", "0.01"), (small.Net, small.Tax));
        var second = Split(Version("2", "0.004", "0"), "1", Claim("0", "1"));
        Assert.Equal(("0.01", "0", "0.01"), (second.Net, second.Tax, second.RoundingAdjustment));
    }

    [Fact]
    public void Leftmost_gaps_span_multiple_ranges_without_merging_same_product_lines()
    {
        var version = Version("5", scale: 2, twoLines: true);
        var claim = Claim("3", "4") with { Ranges = [new(Line, "3", "4"), new(Line, "1", "2"), new(Other, "0", "2")] };
        var plan = FormalQuoteRulesV1.Allocate(version, new(version.QuoteId, 5, [claim]),
            [new(Other, "1"), new(Guid.Parse(Line.ToString("B").ToUpperInvariant()), "2.25")]);
        Assert.Equal(2, plan.Lines.Length);
        var line = plan.Lines.Single(x => x.LineId == Line);
        Assert.Equal("2.25", line.RequestedQuantity);
        Assert.Collection(line.Ranges,
            x => Assert.Equal(new QuoteAllocatedRangeV1("0", "1", "0.34", "0.03"), x),
            x => Assert.Equal(new QuoteAllocatedRangeV1("2", "3", "0.33", "0.03"), x),
            x => Assert.Equal(new QuoteAllocatedRangeV1("4", "4.25", "0.08", "0.01"), x));
        Assert.Equal(("0.75", "0.07", "0"), (line.Net, line.Tax, line.RoundingAdjustment));
        Assert.Equal("2", Assert.Single(plan.Lines.Single(x => x.LineId == Other).Ranges).From);
        Reject("QUOTE_ALLOCATION_EXCEEDED", () => FormalQuoteRulesV1.Allocate(version,
            new(version.QuoteId, 5, [claim]), [new(Line, "2"), new(Other, "4")]));
    }

    [Theory]
    [InlineData("PREPARED", "0")]
    [InlineData("OWNER_RELEASED", "0")]
    [InlineData("COMMITTED", "1")]
    [InlineData("UNKNOWN", "1")]
    [InlineData("CANCEL_PENDING", "1")]
    [InlineData("CANCEL_UNKNOWN", "1")]
    public void Only_prepared_and_proven_release_leave_space(string state, string from)
    {
        var plan = Plan(Version(), "1", Claim("0", "1", state));
        Assert.Equal(from, Assert.Single(Assert.Single(plan.Lines).Ranges).From);
        Assert.Equal(state == "PREPARED" ? 0 : 1, plan.Vector.Stamps.Length);
    }

    [Fact]
    public void Vector_binds_quote_version_all_lines_releases_and_set_revision_even_after_balance_returns()
    {
        var version = Version("5", twoLines: true);
        var released = Claim("0", "1", "OWNER_RELEASED") with { Revision = 2 };
        var other = Claim("1", "2", line: Other);
        var occupied = Claim("2", "3");
        var original = Plan(version, "1", occupied, released, other);
        var vector = original.Vector;
        Assert.Equal(3, vector.Stamps.Length);
        Assert.Equal(2, vector.Stamps.Single(x => x.AllocationId == released.AllocationId).Revision);
        Assert.True(vector.Matches(Plan(version, "1", other, occupied, released).Vector));
        Assert.False(vector.Matches(Plan(version, "1", occupied, other).Vector));
        Assert.False(vector.Matches(Plan(version, "1", occupied, released with { Revision = 3 }, other).Vector));
        Assert.False(vector.Matches(Plan(version, "1", occupied, released, other with { Digest = new string('b', 64) }).Vector));
        Assert.False(vector.Matches(Plan(version, "1", occupied, released, other with { Ranges = [new(Other, "2", "3")] }).Vector));
        Assert.False(vector.Matches(Plan(version, "1", occupied with { State = "OWNER_RELEASED" }, released, other).Vector));
        Assert.False(vector.Matches(FormalQuoteRulesV1.Allocate(version,
            new(version.QuoteId, 2, [occupied, released, other]), [new(Line, "1")]).Vector));
        var empty = Plan(version, "1");
        var restored = Plan(version, "1", released);
        Assert.Equal(empty.Lines[0].Ranges[0], restored.Lines[0].Ranges[0]);
        Assert.False(empty.Vector.Matches(restored.Vector));
        Assert.False(empty.Vector.Matches(Plan(version with { QuoteId = Guid.NewGuid() }, "1").Vector));
        Assert.False(empty.Vector.Matches(Plan(version with { VersionNo = 2 }, "1").Vector));
    }

    [Fact]
    public void Exactly_two_hundred_gaps_fit_but_the_next_one_cannot_be_truncated()
    {
        var version = Version("401");
        var claims = Enumerable.Range(0, 200).Select(i => Claim(Dec(2 * i + 1), Dec(2 * i + 2))).Reverse().ToArray();
        var line = Split(version, "200", claims);
        Assert.Equal(200, line.Ranges.Length);
        for (var i = 0; i < 200; i++)
            Assert.Equal((Dec(2 * i), Dec(2 * i + 1)), (line.Ranges[i].From, line.Ranges[i].To));
        Reject("QUOTE_ALLOCATION_RANGE_LIMIT", () => Plan(version, "201", claims));
    }

    [Fact]
    public void Complement_of_fragmented_claim_preserves_full_amount_and_is_stable_under_reordering()
    {
        var version = Version("6", twoLines: true);
        var odd = Claim("1", "2") with { Ranges = [new(Line, "5", "6"), new(Line, "1", "2"), new(Line, "3", "4")] };
        var even = Claim("0", "1") with { Ranges = [new(Line, "0", "1"), new(Line, "2", "3"), new(Line, "4", "5")] };
        var plan = Plan(version, "3", odd);
        Assert.True(plan.Vector.Matches(Plan(version, "3", odd with { Ranges = odd.Ranges.Reverse().ToArray() }).Vector));
        var a = Assert.Single(plan.Lines);
        var b = Split(version, "3", even);
        Assert.Equal(("0", "2", "4"), (a.Ranges[0].From, a.Ranges[1].From, a.Ranges[2].From));
        Assert.Equal(("1", "3", "5"), (b.Ranges[0].From, b.Ranges[1].From, b.Ranges[2].From));
        var total = version.Totals.Lines.Single(x => x.LineId == Line);
        Assert.Equal(Number(total.Net), Number(a.Net) + Number(b.Net));
        Assert.Equal(Number(total.Tax), Number(a.Tax) + Number(b.Tax));
        Reject("QUOTE_ALLOCATION_OVERLAP", () => Plan(version, "1",
            Claim("0", "2", line: Other), Claim("1", "3", line: Other)));
    }

    [Fact]
    public void Conflicting_or_invalid_claims_fail_even_after_the_requested_gap()
    {
        var version = Version("6", scale: 1);
        var left = Claim("2", "4");
        Reject("QUOTE_ALLOCATION_OVERLAP", () => Plan(version, "1", left, Claim("3", "5", "CANCEL_UNKNOWN")));
        Reject("QUOTE_ALLOCATION_OVERLAP", () => Plan(version, "1", left with
            { Ranges = [new(Line, "2", "4"), new(Line, "3", "5")] }));
        Reject("QUOTE_ALLOCATION_RANGE_INVALID", () => Plan(version, "1", Claim("5", "6.1")));
        Reject("QUOTE_ALLOCATION_RANGE_INVALID", () => Plan(version, "1", Claim("5", "5")));
        Reject("QUOTE_ALLOCATION_RANGE_INVALID", () => Plan(version, "1", Claim("5", "4")));
        Reject("QUOTE_DECIMAL_INVALID", () => Plan(version, "1", Claim("-1", "1")));
        Reject("QUOTE_SCALE_INVALID", () => Plan(version, "1", Claim("0.01", "1")));
        Reject("QUOTE_SCALE_INVALID", () => Plan(version, "1", Claim("0", "1.01")));
        Reject("QUOTE_ALLOCATION_EXCEEDED", () => Plan(version, "2.1", left, Claim("4", "6")));
        Reject("QUOTE_ALLOCATION_EXCEEDED", () => Plan(version, "0.1", Claim("0", "6", "UNKNOWN")));
        Reject("QUOTE_ALLOCATION_EXCEEDED", () => Plan(version, "6.1"));
        Reject("QUOTE_SCALE_INVALID", () => Plan(version, "0.01"));
        Reject("QUOTE_QUANTITY_INVALID", () => Plan(version, "0"));
        Reject("QUOTE_DECIMAL_INVALID", () => Plan(version, "1.0"));
    }

    [Fact]
    public void Incomplete_or_misdirected_inputs_do_not_produce_a_plan()
    {
        var version = Version();
        var claim = Claim("0", "1");
        var set = new QuoteAllocationSetV1(version.QuoteId, 1, []);
        Reject("QUOTE_ALLOCATION_INVALID", () => FormalQuoteRulesV1.Allocate(version, set, []));
        Reject("QUOTE_ALLOCATION_INVALID", () => FormalQuoteRulesV1.Allocate(version, set, [new(Line, "1"), new(Line, "1")]));
        Reject("QUOTE_ALLOCATION_INVALID", () => FormalQuoteRulesV1.Allocate(version, set, [new(Other, "1")]));
        Reject("QUOTE_ALLOCATION_INVALID", () => FormalQuoteRulesV1.Allocate(version, set with { QuoteId = Guid.NewGuid() }, [new(Line, "1")]));
        Reject("QUOTE_ALLOCATION_INVALID", () => FormalQuoteRulesV1.Allocate(version, set with { AllocationSetRevision = 0 }, [new(Line, "1")]));
        Reject("QUOTE_ALLOCATION_INVALID", () => Plan(version, "1", claim, claim));
        Reject("QUOTE_ALLOCATION_INVALID", () => Plan(version, "1", Claim("0", "1", line: Other)));
        foreach (var bad in new[] { claim with { AllocationId = Guid.Empty }, claim with { Revision = 0 },
            claim with { Revision = 9_007_199_254_740_992 }, claim with { VersionNo = 2 }, claim with { Digest = null! },
            claim with { Digest = "" }, claim with { Digest = new string('A', 64) }, claim with { Ranges = [] },
            claim with { State = "CANCELLED" }, claim with { State = "UNKNOWN", Ranges = null! } })
            Reject("QUOTE_ALLOCATION_INVALID", () => Plan(version, "1", bad));

        var next = version with { VersionNo = 2 };
        Reject("QUOTE_ALLOCATION_INVALID", () => Plan(next, "1", claim));
        var historical = Plan(next, "1", Claim("0", "8", "OWNER_RELEASED", Other));
        Assert.Equal(1, Assert.Single(historical.Vector.Stamps).VersionNo);
        Assert.Equal("0", historical.Lines[0].Ranges[0].From);
    }

    [Theory]
    [InlineData("BATCH_COUNT", "BATCH")]
    [InlineData("COUNT", "BATCH_COUNT")]
    public void Batch_fee_requires_one_whole_charge_despite_fractional_unit_scale(string dimension, string unit)
    {
        var version = Version("1", scale: 2, dimension: dimension, unit: unit);
        Assert.Equal("1", Assert.Single(Split(version, "1").Ranges).To);
        Reject("QUOTE_ALLOCATION_BATCH_INVALID", () => Plan(version, "0.5"));
        Reject("QUOTE_ALLOCATION_BATCH_INVALID", () => Plan(version, "1", Claim("0", "0.5")));
        Reject("QUOTE_ALLOCATION_BATCH_INVALID", () => Plan(Version("2", scale: 2, dimension: dimension, unit: unit), "1"));
    }

    [Fact]
    public void Sealed_unit_and_tax_policy_are_used_without_guessing_precision()
    {
        var version = Version("1.25", scale: 2);
        var sources = version.Sources;
        var source = sources.Lines[0];
        var unit = source.Unit;
        foreach (var bad in new[] { unit with { UnitKey = "EA" }, unit with { QuantityScale = 7 },
            unit with { Reference = unit.Reference with { Owner = "Main.Price" } },
            unit with { Reference = unit.Reference with { Id = Guid.Empty } },
            unit with { Reference = unit.Reference with { Version = "" } },
            unit with { Reference = unit.Reference with { Digest = null! } }, unit with { Reference = null! } })
            Reject("QUOTE_LINE_SOURCE_INVALID", () => Plan(version with
                { Sources = sources with { Lines = [source with { Unit = bad }] } }, "1"));
        Reject("QUOTE_SCALE_INVALID", () => Plan(version with
            { Sources = sources with { Lines = [source with { Unit = unit with { QuantityScale = 1 } }] } }, "1"));
        Reject("QUOTE_TAX_INVALID", () => Plan(version with { Sources = sources with { TaxKind = "EXEMPT" } }, "1"));
        Reject("QUOTE_TAX_INVALID", () => Plan(version with { Sources = sources with { TaxRate = "100.000001" } }, "1"));
        Reject("QUOTE_SCALE_INVALID", () => Plan(version with { Sources = sources with { PriceDigits = 2 } }, "1"));
    }

    [Fact]
    public void Coordinate_format_retains_six_digits_and_is_not_limited_to_money_magnitude()
    {
        const string quantity = "999999999999999999.999999";
        var version = Version(quantity, "0.000001", "0", 6, 4);
        var tail = Split(version, "0.000001", Claim("0", "999999999999999999.999998"));
        Assert.Equal(quantity, Assert.Single(tail.Ranges).To);
        Assert.Equal(("0", "0", "0"), (tail.Net, tail.Tax, tail.RoundingAdjustment));
    }

    private static string Dec(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);
    private static decimal Number(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);

    [Fact]
    public void Seeded_partitions_conserve_quantity_net_tax_and_gross_at_every_precision()
    {
        var random = new Random(412);
        for (var sample = 0; sample < 140; sample++)
        {
            var scale = sample % 7;
            var minor = sample % 5;
            var divisor = (decimal)Math.Pow(10, scale);
            var units = random.Next(10, 10000);
            var price = random.Next(1, 100_000_000) / 1_000_000m;
            var rate = sample % 9 == 0 ? 0 : random.Next(1, 100_000_001) / 1_000_000m;
            var version = Version(Dec(units / divisor), Dec(price), Dec(rate), scale, minor);
            var claims = new List<QuoteAllocationV1>();
            decimal net = 0, tax = 0, gross = 0;
            var used = 0;
            while (used < units)
            {
                var count = random.Next(1, units - used + 1);
                var requested = count / divisor;
                var part = Split(version, Dec(requested), claims.ToArray());
                var range = Assert.Single(part.Ranges);
                Assert.Equal((Dec(used / divisor), Dec((used + count) / divisor)), (range.From, range.To));
                Assert.Equal(Number(part.Net) - decimal.Round(requested * price, minor, MidpointRounding.ToEven),
                    Number(part.RoundingAdjustment));
                net += Number(part.Net);
                tax += Number(part.Tax);
                gross += Number(part.Gross);
                claims.Add(Claim(range.From, range.To));
                used += count;
                var expected = decimal.Round(used / divisor * price, minor, MidpointRounding.ToEven);
                Assert.Equal(expected, net);
                Assert.Equal(decimal.Round(expected * rate / 100m, minor, MidpointRounding.ToEven), tax);
                Assert.Equal(net + tax, gross);
            }
            Assert.Equal((version.Totals.Net, version.Totals.Tax, version.Totals.Gross), (Dec(net), Dec(tax), Dec(gross)));
        }
    }
}
