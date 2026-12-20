using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin.InventoryValuation;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryMathV1;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Tests.Fin;

public sealed class InventoryMethodCasesTests
{
    private static readonly DateTimeOffset Day = DateTimeOffset.UnixEpoch;
    private static readonly FinanceApprovalV1 Approved = new("SIM-APPROVAL", "1", "APPROVED", Day);
    private static MeasureInputV1 Policy(string quantity) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        Guid.NewGuid(), 1, new("T","C","L","S"), "P", "A", "EA", "CNY", quantity, Day.AddDays(3), Day.AddDays(4),
        Day, Day.AddDays(10), "QUALIFIED", Approved, "FIFO", "BLOCK", "HALF_EVEN", 2, null, null, null, []);

    private static MeasureLayerV1 Layer(int day, string qty = "40", string raw = "200")
    {
        var id = Guid.NewGuid();
        return new(id, Ref(Owner, Id(id), "1", id), Ref(Owner, "portion/" + Id(id), "1", id), Guid.NewGuid(),
            Guid.NewGuid(), Day.AddDays(day), Day, "WMS-STOCK-01", "RECEIPT", "R", "L", "1", 1, qty, raw, "CNY", "EA", [], false);
    }
    private static CalculationV1 Calc(MeasureInputV1 input, MeasureLayerV1[] layers, string qty, string value) =>
        InventoryCalculationV1.Calculate(input, layers, new(Qty(qty), Money(value)), 2, Day.AddDays(5));

    [Fact]
    public void WP1136_Three_average_issues_carry_the_last_currency_unit()
    {
        var layer = Layer(1, "3", "1");
        var before = Balance.Empty.Move(Qty("3"), Money("1"));
        var i = Policy("1") with { Method = "MOVING_AVERAGE" };
        var totals = new List<string>();
        for (var k = 0; k < 3; k++)
        {
            var step = InventoryCalculationV1.Calculate(i, [layer], before, k + 1, Day.AddDays(5));
            var use = Assert.Single(step.Plan.Uses);
            totals.Add(use.Cost.Final);
            Assert.Equal(use.Cost.Final, step.Plan.Total);
            layer = layer with { Used = [.. layer.Used, .. use.Ranges], Version = layer.Version + 1 };
            before = step.After;
        }
        Assert.Equal(["0.33", "0.34", "0.33"], totals);
        Assert.Equal(Balance.Empty, before);
    }

    [Fact]
    public void WP1136_Selected_layers_alone_determine_rounding_and_last_raw_share()
    {
        var a = Layer(1, "1", "1.004");
        var b = Layer(4, "1", "1.004");
        var i = Policy("1");
        LayerAllocationV1[] set = [new(a.LayerRef, a.SourcePortionRef, 1, "1", "EA", "CNY", [new("0", "1")])];
        foreach (var input in new[] { i, i with { Method = "SPECIFIC_IDENTIFICATION", Specific = new(set, Hash(set)) } })
        {
            foreach (var step in new[] { Calc(input, [a], "1", "1.004"),
                Calc(input, [a, b with { OriginalRaw = "1" }], "2", "2.004"),
                Calc(input, [b, a], "2", "2.008"), Calc(input, [a, b with { AvailableAt = Day.AddDays(2) }], "2", "2.008") })
            {
                var use = Assert.Single(step.Plan.Uses);
                Assert.Equal(a.LayerId, use.LayerId);
                Assert.Equal(new Rounded("1.004", "1.00", "0.00", "1.00", 1), use.Cost);
                Assert.Equal(use.Cost, Assert.Single(step.Plan.Lines).Amount);
                Assert.Equal("1.00", step.Plan.Total);
                Assert.Equal(Money(step.Plan.PoolAfter!.BeforeUnroundedValue) - Money("1.004"), step.After.Value);
            }
        }
        var both = Calc(i with { Quantity = "2" }, [a, b with { AvailableAt = Day.AddDays(2) }], "2", "2.008");
        Assert.Equal(["1.01", "1.00"], both.Plan.Uses.Select(x => x.Cost.Final));
        var waiting = Calc(i with { Quantity = "2", NegativeRule = "PENDING_MISSING_LAYERS" }, [a, b], "2", "2.008");
        Assert.Equal("PENDING", waiting.Plan.State);
        Assert.Empty(waiting.Plan.Uses);
        Assert.Equal(new Balance(Qty("2"), Money("2.008")), waiting.After);

        var layer = Layer(1, "3", "1");
        var balance = new Balance(Qty("4"), Money("2.004"));
        var raw = Fraction.Zero;
        for (var n = 1; n <= 3; n++)
        {
            var step = InventoryCalculationV1.Calculate(i, [layer, b], balance, n, Day.AddDays(5));
            var use = Assert.Single(step.Plan.Uses);
            raw += Money(use.Cost.Raw);
            Assert.Equal("0.33", use.Cost.Final);
            layer = layer with { Used = [.. layer.Used, .. use.Ranges], Version = layer.Version + 1 };
            balance = step.After;
        }
        Assert.Equal(Money("1"), raw);
        Assert.Equal(new Balance(Qty("1"), Money("1.004")), balance);
    }

    [Fact]
    public void WP1136_Prefix_future_shortage_and_duplicate_catalogue()
    {
        var a = Layer(1);
        var b = Layer(2);
        var i = Policy("60");
        var p = Calc(i, [b, a], "80", "400").Plan;
        Assert.Equal([a.LayerId, b.LayerId], p.Uses.Select(x => x.LayerId));
        Assert.Equal(["40", "20"], p.Uses.Select(x => x.TakeQty));
        Assert.Equal(["0", "20"], p.Uses.Select(x => x.AfterQty));
        Assert.Equal(["200.00", "100.00"], p.Uses.Select(x => x.Cost.Final));
        var future = b with { OccurredAt = Day.AddDays(4) };
        var refused = Calc(i, [a, future], "80", "400");
        Assert.Equal("BLOCKED", refused.Plan.State);
        Assert.Empty(refused.Plan.Uses);
        Assert.Equal("400", refused.After.Value.Wire());
        Assert.Equal("FUTURE_LAYER", Calc(i with { Method = "MOVING_AVERAGE" }, [a, future], "80", "400").Plan.Reason);
        Assert.Equal("INV_GATE_BALANCE_UNKNOWN", Assert.Throws<OrderPriceCorrectionException>(() =>
            Calc(i, [a, a], "80", "400")).Message);
        Assert.Equal("INV_GATE_BALANCE_UNKNOWN", Assert.Throws<OrderPriceCorrectionException>(() =>
            Calc(i, [a], "80", "400")).Message);
    }

    [Fact]
    public void WP1136_Standard_approval_and_FX_have_independent_current_authority()
    {
        var layer = Layer(1, "8", "35");
        var standard = new MeasureStandardV1(new("SIM-STD", "1", "APPROVED", "4.25", "EA", "CNY"),
            Approved, Approved, Day, Day.AddDays(5));
        var i = Policy("8") with { Method = "STANDARD", Standard = standard };
        var plan = Calc(i, [layer], "8", "35").Plan;
        Assert.Equal(["34.00", "1.00"], plan.Lines.Select(x => x.Amount.Final));
        Assert.Throws<OrderPriceCorrectionException>(() => Calc(i with { Standard = standard with
            { Approval = Approved with { ApprovedAt = Day.AddDays(4) } } }, [layer], "8", "35"));
        var fx = new MeasureFxV1("SIM-FX", "1", "USD", "CNY", "7", "1", Day, Day.AddDays(6), "QUALIFIED");
        var quote = Ref("TREASURY-FX", fx.Id, fx.Version, fx);
        var charge = new MeasureChargeV1("FREIGHT", new("10", "USD", 2), "QUANTITY", [], fx, quote);
        foreach (var wrong in new[] { null, quote with { Owner = "OTHER" }, quote with { Id = "" },
            quote with { Version = "2" }, quote with { Digest = new string('0', 64) } })
            Assert.Throws<OrderPriceCorrectionException>(() => Calc(i with { Charges = [charge with { FxRef = wrong }] }, [layer], "8", "35"));
        var expired = fx with { ExpiresAt = Day.AddDays(4) };
        Assert.Throws<OrderPriceCorrectionException>(() => Calc(i with { Charges = [charge with
            { Fx = expired, FxRef = Ref("TREASURY-FX", fx.Id, fx.Version, expired) }] }, [layer], "8", "35"));
    }

    [Fact]
    public void WP1136_Original_conversion_keeps_exact_base_scale()
    {
        Assert.Equal("7.5", MeasureAuthorityV1.BaseQuantity("3", "5", "2").Wire());
        Assert.Equal("UOM_NON_INTEGRAL_AT_SUPPORTED_SCALE", Assert.Throws<OrderPriceCorrectionException>(() =>
            MeasureAuthorityV1.BaseQuantity("1", "1", "3")).Message);
        Assert.Throws<OrderPriceCorrectionException>(() => MeasureAuthorityV1.BaseQuantity("1", "1", "0"));
    }

    [Fact]
    public void WP1136_Specific_current_FX_ties_original_price_to_ledger_amount()
    {
        var a = Layer(1, "2", "70");
        var b = Layer(2, "3", "15");
        var i = Policy("5") with { Method = "SPECIFIC_IDENTIFICATION" };
        var fx = new MeasureFxV1("SIM-FX", "1", "USD", "CNY", "7", "1", Day, Day.AddDays(6), "QUALIFIED");
        var head = Ref("TREASURY-FX", fx.Id, fx.Version, fx);
        var basis = new SpecificFxV1(i.Scope, a.LayerRef, new("5", "USD", 2), fx, head, head);
        MeasureInputV1 Input(SpecificFxV1 x)
        {
            LayerAllocationV1[] set = [
                new(a.LayerRef, a.SourcePortionRef, 1, "2", "EA", "CNY", [new("0","2")], x),
                new(b.LayerRef, b.SourcePortionRef, 1, "3", "EA", "CNY", [new("0","3")])];
            return i with { Specific = new(set, Hash(set)) };
        }
        var plan = Calc(Input(basis), [b, a], "5", "85").Plan;
        Assert.Equal(["70.00", "15.00"], plan.Uses.Select(x => x.Cost.Final));
        Assert.Equal("85.00", plan.Total);
        foreach (var bad in new[] { basis with { Scope = i.Scope with { LedgerKey = "ELSEWHERE" } },
            basis with { Current = head with { Version = "2" } }, basis with { Rate = fx with { Numerator = "8" } },
            basis with { RateRef = head with { Digest = "" } }, basis with { LayerRef = b.LayerRef },
            basis with { OriginalUnit = new("6", "USD", 2) } })
            Assert.Throws<OrderPriceCorrectionException>(() => Calc(Input(bad), [a, b], "5", "85"));
    }

    [Fact]
    public void WP1136_Specific_checks_range_identity_unit_currency_and_exact_coverage()
    {
        var a = Layer(1, "10", "50");
        var i = Policy("5") with { Method = "SPECIFIC_IDENTIFICATION" };
        var good = new LayerAllocationV1(a.LayerRef, a.SourcePortionRef, 1, "5", "EA", "CNY", [new("0","2"), new("3","6")]);
        MeasureInputV1 Input(LayerAllocationV1 row)
        {
            LayerAllocationV1[] entries = [row];
            return i with { Specific = new(entries, Hash(entries)) };
        }
        Assert.Equal("25.00", Calc(Input(good), [a], "10", "50").Plan.Total);
        foreach (var bad in new[] { good with { Currency = "USD" }, good with { Uom = "KG" }, good with { ExpectedLayerVersion = 2 },
            good with { SourcePortionRef = a.SourcePortionRef with { Digest = new string('a',64) } },
            good with { LayerRef = a.LayerRef with { Owner = "OTHER" } }, good with { Ranges = [new("0","3"), new("2","4")] },
            good with { Ranges = [new("0","2"), new("8","10")] }, good with { Ranges = [new("6","11")] } })
            Assert.Throws<OrderPriceCorrectionException>(() => Calc(Input(bad), [a], "10", "50"));
        Assert.Throws<OrderPriceCorrectionException>(() => Calc(i with { Specific = new([good], new string('c',64)) }, [a], "10", "50"));
    }
}
