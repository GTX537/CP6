using System.Numerics;
using static CP6.Core.Services.Fin.GlSourceWireV1;

namespace CP6.Core.Services.Fin;

internal static class GlPostingPlanV1
{
    internal static bool Verifies(GlSourceEnvelopeV1 envelope, byte[] core, GlSourceOriginalV1 original) =>
        original.BusinessCore.AsSpan().SequenceEqual(core) && original.PolicyReference == envelope.PolicyRef
        && original.ContractReference == envelope.SourceContractRef && original.Policy.SourceContractRef == envelope.SourceContractRef
        && original.Contract.SourceOwner == envelope.ProducerOwner
        && original.Contract.EventTypes.Contains(envelope.EventType, StringComparer.Ordinal)
        && original.Policy.EventTypes.Contains(envelope.EventType, StringComparer.Ordinal)
        && Covers(original.Contract.Interval, envelope.BusinessDate) && Covers(original.Policy.Interval, envelope.BusinessDate);

    internal static bool CompleteSourceEvidence(GlSourceEnvelopeV1 envelope, GlSourceOriginalV1 original) =>
        original.Contract.RequiredEvidenceKeys.All(key => envelope.Evidence.Any(item => item.RequirementKey == key));

    internal static (GlEventPlanV1 Plan, Dictionary<string, GlPlannedLineV1[]> Journals) Build(
        Guid eventId, long revision, Guid period, GlSourceEnvelopeV1 envelope, GlSourceOriginalV1 original,
        IReadOnlyDictionary<string, GlPlanLegV1> previous)
    {
        var rules = original.Policy.LegRules;
        Ensure(rules is { Length: > 0 and <= 32 }
            && rules.All(rule => rule is not null && Key(rule.LegKey))
            && rules.Select(rule => rule.LegKey).Distinct(StringComparer.Ordinal).Count() == rules.Length, "GL_POLICY_LEGS_UNPROVEN");
        ValidateDependencies(rules);
        var evidence = new Dictionary<string, GlOwnerLegEvidenceV1>(StringComparer.Ordinal);
        foreach (var item in original.Legs)
            Ensure(item is not null && rules.Any(rule => rule.LegKey == item.LegKey)
                && evidence.TryAdd(item.LegKey, item), "GL_SOURCE_LEGS_CONFLICT");

        var planned = new List<GlPlanLegV1>(rules.Length);
        var journals = new Dictionary<string, GlPlannedLineV1[]>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            Reference(rule.RuleRef);
            previous.TryGetValue(rule.LegKey, out var prior);
            var leg = new GlPlanLegV1(rule.LegKey, rule.DependsOn, "UNRESOLVED", prior?.JournalId ?? Guid.NewGuid(),
                prior?.ResultId ?? Guid.NewGuid(), null, rule.RuleRef, null, [], null, []);
            var missing = rule.RequiredEvidenceKeys.Where(key => !envelope.Evidence.Any(item => item.RequirementKey == key)).ToList();
            if (!evidence.TryGetValue(rule.LegKey, out var fact))
            {
                missing.Add("LEG_AMOUNT");
                planned.Add(leg with { MissingKeys = [.. missing] });
                continue;
            }

            Amount(fact.Amount, envelope.Currency);
            leg = leg with { Amount = fact.Amount };
            if (fact.Amount.Kind == "MISSING") missing.AddRange(fact.Amount.MissingKeys!);
            if (missing.Count != 0)
            {
                planned.Add(leg with { MissingKeys = missing.Distinct(StringComparer.Ordinal).ToArray() });
                continue;
            }

            var units = Number(fact.Amount.Value!, 8);
            var reason = fact.NotApplicableReason ?? (units.IsZero ? "ZERO_NO_EFFECT" : null);
            if (reason is not null)
            {
                if ((reason == "ZERO_NO_EFFECT" && (!units.IsZero || original.Policy.ZeroTreatment != "NO_EFFECT"))
                    || reason is not ("ZERO_NO_EFFECT" or "OUTSIDE_POLICY")
                    || fact.DecisionRef is null || fact.EvidenceRefs.Length == 0 || fact.Lines.Length != 0)
                {
                    planned.Add(leg with { MissingKeys = ["NOT_APPLICABLE_BASIS"] });
                    continue;
                }
                Reference(fact.DecisionRef);
                foreach (var reference in fact.EvidenceRefs) Reference(reference);
                planned.Add(leg with
                {
                    Applicability = "NOT_APPLICABLE",
                    DecisionRef = fact.DecisionRef,
                    EvidenceRefs = fact.EvidenceRefs,
                    NotApplicableReason = reason,
                    NoEffectReceiptId = Guid.NewGuid(),
                });
                continue;
            }

            if (rule.AccountMappingRefs.Length == 0 || fact.MappingRefs.Length != rule.AccountMappingRefs.Length
                || !rule.AccountMappingRefs.ToHashSet().SetEquals(fact.MappingRefs) || fact.Lines.Length < 2)
            {
                planned.Add(leg with { MissingKeys = ["JOURNAL_MAPPING"] });
                continue;
            }
            ValidateJournal(envelope, original.Policy, fact.Lines, units);
            journals.Add(rule.LegKey, fact.Lines);
            planned.Add(leg with { Applicability = "APPLICABLE" });
        }

        var unresolved = planned.Any(leg => leg.Applicability == "UNRESOLVED");
        var effectless = !unresolved && planned.All(leg => leg.Applicability == "NOT_APPLICABLE");
        var plan = new GlEventPlanV1(eventId, revision, period, envelope.Scope, envelope.SourceRef, envelope.PolicyRef,
            unresolved ? "UNRESOLVED" : "READY", effectless ? "NO_ACCOUNTING_EFFECT" : "PENDING", [.. planned],
            effectless ? Guid.NewGuid() : null, DateTimeOffset.UtcNow, original.Policy, Hash(original.BusinessCore));
        return (plan, journals);
    }

    private static bool Covers(FinancePolicyIntervalV1 interval, DateOnly businessDate) =>
        interval.From <= businessDate && (interval.ToExclusive is null || businessDate < interval.ToExclusive);

    private static void ValidateDependencies(FinancePolicyLegV1[] rules)
    {
        var keys = rules.Select(rule => rule.LegKey).ToHashSet(StringComparer.Ordinal);
        Ensure(rules.All(rule => rule.DependsOn.Distinct(StringComparer.Ordinal).Count() == rule.DependsOn.Length
            && rule.DependsOn.All(keys.Contains)), "GL_PLAN_DEPENDENCY_INVALID");
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (visited.Count < rules.Length)
        {
            var ready = rules.Where(rule => !visited.Contains(rule.LegKey) && rule.DependsOn.All(visited.Contains)).ToArray();
            Ensure(ready.Length != 0, "GL_PLAN_DEPENDENCY_CYCLE");
            foreach (var rule in ready) visited.Add(rule.LegKey);
        }
    }

    private static void ValidateJournal(GlSourceEnvelopeV1 envelope, FinanceAccountingPolicyInputV1 policy,
        GlPlannedLineV1[] lines, BigInteger expected)
    {
        Ensure(lines.Length <= 500 && lines.All(line => line is not null && Key(line.LineKey))
            && lines.Select(line => line.LineKey).Distinct(StringComparer.Ordinal).Count() == lines.Length
            && lines.Select(line => line.AccountRef).Distinct().Count() <= 64
            && policy is { CurrencyScale: >= 0 and <= 8, BaseScale: >= 0 and <= 8, FxScale: >= 0 and <= 12 }
            && policy.Rounding is "HALF_UP" or "HALF_EVEN" && policy.ConversionBasis == "LINE", "GL_JOURNAL_LINES_INVALID");
        var sourceLines = envelope.SourceLines.ToDictionary(line => line.LineId, StringComparer.Ordinal);
        var totals = new Dictionary<(string Side, string Purpose, string SourceLine), (BigInteger Amount, BigInteger Quantity)>();
        BigInteger originalNet = 0, debits = 0, baseNet = 0;
        foreach (var line in lines)
        {
            Ensure(line.Currency == envelope.Currency && line.Side is "DEBIT" or "CREDIT"
                && line.Allocations is { Length: > 0 and <= 1000 }, "GL_JOURNAL_LINES_INVALID");
            Reference(line.AccountRef);
            Reference(line.RateEvidenceRef);
            var original = Number(line.OriginalAmount, 8);
            var converted = Number(line.BaseAmount, 8);
            var rate = Number(line.Rate, 12);
            Ensure(original > 0 && converted > 0 && rate > 0
                && original % BigInteger.Pow(10, 8 - policy.CurrencyScale) == 0
                && rate % BigInteger.Pow(10, 12 - policy.FxScale) == 0
                && converted == ConvertAmount(original, rate, policy), "GL_JOURNAL_AMOUNT_INVALID");

            var allocations = new HashSet<string>(StringComparer.Ordinal);
            BigInteger allocated = 0;
            foreach (var allocation in line.Allocations)
            {
                Ensure(allocation is not null && Key(allocation.AllocationKey) && allocations.Add(allocation.AllocationKey)
                    && Key(allocation.Purpose) && sourceLines.TryGetValue(allocation.SourceLineId, out var source)
                    && source.Version == allocation.SourceLineVersion && source.OriginalRef == allocation.SourceRef,
                    "GL_SOURCE_ALLOCATION_INVALID");
                var amount = Number(allocation.Amount, 8);
                var quantity = Number(allocation.Quantity, 8);
                var key = (line.Side, allocation.Purpose, allocation.SourceLineId);
                var prior = totals.GetValueOrDefault(key);
                totals[key] = (prior.Amount + amount, prior.Quantity + quantity);
                allocated += amount;
            }
            Ensure(allocated == original * expected.Sign, "GL_SOURCE_ALLOCATION_AMOUNT_MISMATCH");
            var sign = line.Side == "DEBIT" ? 1 : -1;
            originalNet += sign * original;
            baseNet += sign * converted;
            if (sign == 1) debits += original;
        }
        foreach (var (key, total) in totals)
        {
            var source = sourceLines[key.SourceLine];
            Ensure(source.Amount.Kind == "KNOWN" && source.Amount.Value is not null
                && BigInteger.Abs(total.Amount) <= BigInteger.Abs(Number(source.Amount.Value, 8))
                && BigInteger.Abs(total.Quantity) <= BigInteger.Abs(Number(source.Quantity, 8)), "GL_SOURCE_ALLOCATION_OVERFLOW");
        }
        Ensure(originalNet.IsZero && baseNet.IsZero && debits == BigInteger.Abs(expected), "GL_JOURNAL_NOT_BALANCED");
    }

    private static BigInteger ConvertAmount(BigInteger amount, BigInteger rate, FinanceAccountingPolicyInputV1 policy)
        => ConvertAmount(amount, rate, policy.BaseScale, policy.Rounding);

    internal static BigInteger ConvertAmount(BigInteger amount, BigInteger rate, int baseScale, string rounding)
    {
        var unit = BigInteger.Pow(10, 8 - baseScale);
        var divisor = BigInteger.Pow(10, 12) * unit;
        var rounded = BigInteger.DivRem(amount * rate, divisor, out var remainder);
        if (2 * remainder > divisor || 2 * remainder == divisor && (rounding == "HALF_UP" || !rounded.IsEven))
            rounded++;
        return rounded * unit;
    }
}
