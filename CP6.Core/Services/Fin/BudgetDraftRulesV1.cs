using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Fin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetPeriodValueV1(Guid PeriodId, string Value);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BudgetSpreadInputV1(string Kind, string? AnnualAmount = null,
    BudgetPeriodValueV1[]? PeriodWeights = null, BudgetPeriodValueV1[]? PeriodAmounts = null);

public sealed record BudgetVersionStampV1(Guid VersionId, long Revision);
public sealed record BudgetBucketV1(FinancialSourceRefV1 Account, FinancialSourceRefV1? Center,
    FinancialSourceRefV1? CostObject);
public sealed record BudgetDraftLineV1(Guid Id, BudgetBucketV1 Bucket, BudgetSpreadInputV1 SpreadInput,
    string SpreadAlgorithm, string AnnualAmount, BudgetPeriodValueV1[] PeriodAmounts, string? Memo,
    string? ControlMode = null, string? ControlBasis = null);

internal sealed record BudgetVersionBodyV1(string Name, BudgetCalendarV1 Calendar, BudgetDraftLineV1[] Lines,
    BudgetPlanningPolicyV1 Policy, BudgetVersionStampV1? VersionSource = null, Guid? MappingSource = null,
    FinancialSourceRefV1[]? MasterUses = null, string DefaultControlMode = "NONE", string DefaultControlBasis = "YTD");

internal sealed record BudgetPlanningPolicyV1(FinanceScopeV1 Scope, string Currency, int Scale, string Rounding, bool AllowsContra,
    string Digest)
{
    internal string Algorithm => $"FIN-BUD-R1/DECIMAL-{Scale}-{Rounding}/1";
}

internal static class BudgetDraftRulesV1
{
    internal const int MaxScale = 8;
    private static readonly BigInteger AmountLimit = BigInteger.Pow(10, 28) - 1;
    private static readonly BigInteger WeightLimit = BigInteger.Pow(10, 20) - 1;

    internal static OrderPriceCorrectionException Error(string code, int status = 422) => new(code, status);
    internal static OrderPriceCorrectionException Hidden() => Error("BUDGET_NOT_FOUND", 404);

    internal static string Rv(Guid version, long revision)
    {
        Span<byte> head = stackalloc byte[24];
        version.TryWriteBytes(head);
        BinaryPrimitives.WriteInt64BigEndian(head[16..], revision);
        return Convert.ToBase64String(SHA256.HashData(head));
    }

    internal static BudgetPeriodValueV1[] Spread(BudgetSpreadInputV1 input, Guid[] periods, BudgetPlanningPolicyV1 policy)
    {
        if (periods.Length is < 1 or > 53 || periods.Any(id => id == Guid.Empty) ||
            periods.Distinct().Count() != periods.Length) throw Error("BUDGET_CALENDAR_UNPROVEN");
        if (input is { Kind: "MANUAL", AnnualAmount: null, PeriodWeights: null, PeriodAmounts: { } amounts })
        {
            var manual = Ordered(amounts, periods, value => Amount(value, policy));
            return ToAmounts(periods, manual, policy.Scale);
        }

        BigInteger[] weights;
        switch (input)
        {
            case { Kind: "EVEN", AnnualAmount: not null, PeriodWeights: null, PeriodAmounts: null }:
                weights = Enumerable.Repeat(BigInteger.One, periods.Length).ToArray();
                break;
            case { Kind: "SEASONAL", AnnualAmount: not null, PeriodWeights: { } given, PeriodAmounts: null }:
                weights = Ordered(given, periods, value => Parse(value, MaxScale, WeightLimit, "BUDGET_WEIGHT_INVALID"));
                break;
            default:
                throw Error("BUDGET_SPREAD_INVALID");
        }

        var total = Sum(weights);
        if (total == 0) throw Error("BUDGET_WEIGHT_INVALID");
        var annual = Amount(input.AnnualAmount, policy);
        // 以最小货币单位计算整数比例，余数决定舍入，保留完整 decimal(28,8) 值域。
        var quantum = Quantum(policy.Scale);
        var annualMinor = BigInteger.Abs(annual) / quantum;
        var spread = new BigInteger[periods.Length];
        for (var i = 0; i < spread.Length - 1; i++)
        {
            var portion = BigInteger.DivRem(annualMinor * weights[i], total, out var remainder);
            var midpoint = (remainder * 2).CompareTo(total);
            if (midpoint > 0 || midpoint == 0 && (policy.Rounding == "HALF_UP" || !portion.IsEven)) portion++;
            spread[i] = portion * quantum * annual.Sign;
        }
        spread[^1] = annual - Sum(spread);
        if (!policy.AllowsContra && spread[^1] < 0) throw Error("ROUNDING_ALLOCATION_INVALID");
        return ToAmounts(periods, spread, policy.Scale);
    }

    internal static BudgetDraftLineV1 Line(Guid id, BudgetBucketV1 bucket, BudgetSpreadInputV1 input, Guid[] periods,
        string? memo, BudgetPlanningPolicyV1 policy, string? mode = null, string? basis = null)
    {
        var spread = Spread(input, periods, policy);
        var normalized = input with
        {
            PeriodWeights = input.PeriodWeights?.OrderBy(value => Array.IndexOf(periods, value.PeriodId)).ToArray(),
            PeriodAmounts = input.Kind == "MANUAL" ? spread : null,
        };
        return new(id, bucket, normalized, policy.Algorithm, Money(Total(spread.Select(p => p.Value)), policy.Scale),
            spread, memo, ControlMode(mode), ControlBasis(basis));
    }

    internal static (Guid, Guid?, string?, Guid?) BucketKey(BudgetBucketV1 bucket) =>
        (bucket.Account.Id, bucket.Center?.Id, bucket.CostObject?.Owner, bucket.CostObject?.Id);

    private static BigInteger Quantum(int scale) => BigInteger.Pow(10, MaxScale - scale);

    internal static string Money(BigInteger amount, int scale)
    {
        if (BigInteger.Abs(amount) > AmountLimit) throw Error("BUDGET_AMOUNT_INVALID");
        var minor = BigInteger.DivRem(BigInteger.Abs(amount), Quantum(scale), out var remainder);
        if (!remainder.IsZero) throw Error("BUDGET_AMOUNT_PRECISION_MISMATCH");
        var digits = minor.ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
        return (amount.Sign < 0 ? "-" : "") + (scale == 0 ? digits : digits.Insert(digits.Length - scale, "."));
    }

    internal static string ActualMoney(BigInteger amount)
    {
        var exact = Money(amount, MaxScale);
        return exact[..Math.Max(exact.TrimEnd('0').Length, exact.Length - MaxScale + 2)];
    }

    internal static BigInteger Total(IEnumerable<string> values, BudgetPlanningPolicyV1? policy = null) =>
        values.Aggregate(BigInteger.Zero, (total, value) => total + Amount(value, policy));
    private static BigInteger Sum(IEnumerable<BigInteger> values) => values.Aggregate(BigInteger.Zero, (total, value) => total + value);

    internal static BigInteger Amount(string? value, BudgetPlanningPolicyV1? policy = null) =>
        value?.StartsWith('-') == true && (policy is null || policy.AllowsContra)
            ? -Parse(value[1..], policy?.Scale ?? MaxScale, AmountLimit, "BUDGET_AMOUNT_INVALID")
            : Parse(value, policy?.Scale ?? MaxScale, AmountLimit, "BUDGET_AMOUNT_INVALID");
    internal static string? ControlMode(string? mode) => mode is null or "NONE" or "WARN" or "BLOCK"
        ? mode : throw Error("BUDGET_CONTROL_INVALID");
    internal static string? ControlBasis(string? basis) => basis is null or "PERIOD" or "YTD"
        ? basis : throw Error("BUDGET_CONTROL_INVALID");

    private static BudgetPeriodValueV1[] ToAmounts(Guid[] periods, BigInteger[] values, int scale)
    {
        if (BigInteger.Abs(Sum(values)) > AmountLimit) throw Error("BUDGET_AMOUNT_INVALID");
        return periods.Zip(values, (period, value) => new BudgetPeriodValueV1(period, Money(value, scale))).ToArray();
    }

    private static BigInteger[] Ordered(BudgetPeriodValueV1[] input, Guid[] periods, Func<string?, BigInteger> parse)
    {
        if (input.Length != periods.Length) throw Error("BUDGET_PERIODS_INCOMPLETE");
        var values = new Dictionary<Guid, BigInteger>();
        foreach (var item in input)
            if (item is null || !values.TryAdd(item.PeriodId, parse(item.Value)))
                throw Error("BUDGET_PERIODS_INCOMPLETE");
        return periods.Select(id => values.TryGetValue(id, out var value)
            ? value : throw Error("BUDGET_PERIODS_INCOMPLETE")).ToArray();
    }

    private static BigInteger Parse(string? value, int scale, BigInteger limit, string invalid)
    {
        if (value is not { Length: > 0 and <= 29 } || !char.IsAsciiDigit(value[0]) || !char.IsAsciiDigit(value[^1])) throw Error(invalid);
        var point = value.IndexOf('.');
        var fraction = point < 0 ? 0 : value.Length - point - 1;
        var digits = point < 0 ? value : value.Remove(point, 1);
        if (fraction > scale || !digits.All(char.IsAsciiDigit)) throw Error(invalid);
        var result = BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture) * Quantum(fraction);
        if (result > limit) throw Error(invalid);
        return result;
    }
}
