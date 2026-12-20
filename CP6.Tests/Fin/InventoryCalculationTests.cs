using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin.InventoryValuation;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryMathV1;

namespace CP6.Tests.Fin;

public sealed class InventoryCalculationTests
{
    [Fact]
    public void WP1136_Third_carries_exact_value_and_drains_last_share()
    {
        var pool = Balance.Empty.Move(Qty("2"), Money("1")).Move(Qty("1"), Fraction.Zero);
        var first = pool.Snapshot("POOL-MA-1", 2, Balance.Empty.Move(Qty("2"), Money("1")));
        Assert.Equal(("1", "3", "0.333333333333333333", "1", "3000000000000000000"),
            (first.ExactAverageNumerator, first.ExactAverageDenominator, first.DisplayAverage18,
             first.DiscardedRemainderNumerator, first.DiscardedRemainderDenominator));
        var next = pool.Issue(Qty("1"));
        Assert.Equal("0.666666666666666667", next.Value.Wire());
        Assert.Equal("3", next.Snapshot("P", 3, pool).ExactAverageDenominator);
        var end = next.Issue(Qty("2"));
        var empty = end.Snapshot("P", 4, next);
        Assert.Equal(("EMPTY", "0", "0"), (empty.State, empty.AfterQty, empty.AfterUnroundedValue));
        Assert.All(new[] { empty.ExactAverageNumerator, empty.ExactAverageDenominator, empty.DisplayAverage18,
            empty.DiscardedRemainderNumerator, empty.DiscardedRemainderDenominator }, Assert.Null);
        Assert.Throws<OrderPriceCorrectionException>(() => pool.Move(-Qty("3"), Money("-0.99")));
        Assert.Throws<OrderPriceCorrectionException>(() => end.Issue(Qty("0.000000000001")));
        var huge = new string('9', 95) + ".000000000000000001";
        var rich = Balance.Empty.Move(Qty("3"), Money(huge));
        Assert.Equal(huge, (rich.Value - rich.Issue(Qty("3")).Value).Wire());
    }

    [Fact]
    public void WP1136_Full_rank_signed_residual_and_nonzero_denominator()
    {
        var result = Round([Money("0.3333"), Money("0.3333"), Money("0.3333")], 2, "HALF_EVEN");
        Assert.Equal(["0.34", "0.33", "0.33"], result.Select(x => x.Final));
        Assert.Equal(["0.01", "0.00", "0.00"], result.Select(x => x.Residue));
        var negative = Round([Money("0.005"), Money("0.005"), Money("0.005")], 2, "HALF_UP");
        Assert.Equal(["0.00", "0.01", "0.01"], negative.Select(x => x.Final));
        Assert.Equal("-0.01", negative[0].Residue);
        var thirds = Allocate(Money("1"), [Money("1"), Money("1"), Money("1")]);
        Assert.Equal(Money("1"), thirds[0] + thirds[1] + thirds[2]);
        Assert.Equal(["0.333333333333333333","0.333333333333333333","0.333333333333333334"],
            thirds.Select(x => x.Wire()));
        Assert.Throws<OrderPriceCorrectionException>(() => Allocate(Money("1"), [Money("0"), Money("0")]));
        Assert.Throws<OrderPriceCorrectionException>(() => Allocate(Money("1"), [Money("-1"), Money("2")]));
    }
}
