using System.Globalization;
using System.Numerics;
using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Plm;

internal sealed record SubstitutionBasisV1(string RequiredQuantity, UomProfileInputV1 RequiredProfile, SubstitutionMeasureV1[] Members);
internal sealed record SubstitutionMeasureV1(SubstitutionMaterialV1 Material, string Quantity, string? Loss,
    UomProfileRefV1 Target, UomProfileRefV1 Base, UomProfileInputV1 FromProfile, UomProfileInputV1 ToProfile);

internal static class ConfigurationSubstitutionRulesV1
{
    private const string Applicable = "APPLICABLE";
    private const string Unproven = "UNPROVEN";
    private const string Incomplete = "COMBINATION_INCOMPLETE";

    internal static SubstitutionResolutionV1 Resolve(SubstitutionResolveV1 query, SubstitutionCatalogueV1 catalogue,
        IReadOnlyDictionary<Guid, SubstitutionBasisV1> bases)
    {
        var at = EngineeringBomValuesV1.MaterialTime(query.At);
        var scoped = catalogue.Rules.Where(rule => InScope(rule, query, at)).ToArray();
        var allowed = scoped.Where(rule => rule.Disposition != "PROHIBITED").ToArray();
        var denials = scoped.Where(rule => rule.Disposition == "PROHIBITED").ToArray();
        var available = query.Available?.ToDictionary(member => member.Material, member => member.Quantity);
        var results = new List<SubstitutionCandidateV1>();
        foreach (var rule in allowed)
        {
            if (denials.Any(prohibited => SameCombination(prohibited, rule)))
            {
                results.Add(Candidate(rule, "PROHIBITED"));
                continue;
            }
            if (rule.Scope.RequiresSequence || !bases.TryGetValue(rule.Id, out var basis) || available is null)
            {
                results.Add(Candidate(rule, Unproven));
                continue;
            }
            if (rule.Provided.Any(member => !available.ContainsKey(member)))
            {
                results.Add(Candidate(rule, Incomplete));
                continue;
            }

            try
            {
                UomProfileValuesV1.ConvertExact(query.RequiredQuantity, basis.RequiredProfile, basis.RequiredProfile);
                var consumption = basis.Members.Select(member => Consumption(rule, basis, member, query.RequiredQuantity)).ToArray();
                var enough = basis.Members.Zip(consumption).All(pair =>
                    Exact(UomProfileValuesV1.ConvertExact(available[pair.First.Material], pair.First.FromProfile, pair.First.FromProfile)) >=
                    Exact(pair.Second.Quantity));
                results.Add(Candidate(rule, enough ? Applicable : Incomplete, consumption));
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 400 or 422)
            {
                results.Add(Candidate(rule, "QUANTITY_UNPROVEN"));
            }
        }

        var facts = Dependencies(query, scoped.SelectMany(rule => new[] { rule.BasisBom }
            .Concat(rule.Provided.SelectMany(member => new[] { member.Item, Reference(member.Unit) }))));
        var matches = results.Where(candidate => candidate.Reason == Applicable).ToArray();
        var mandatory = results.Where(candidate => candidate.Disposition == "MANDATORY").ToArray();
        SubstitutionResolutionV1 Result(string status, string reason, Guid? id = null) =>
            new(status, reason, catalogue.Reference, id, results.ToArray(), facts, ["REL", "QUALITY", "COMMERCIAL", "EXECUTION"]);

        if (mandatory.Length > 1)
            return Result("CONFLICT", "MANDATORY_RULE_CONFLICT");
        if (results.Any(candidate => candidate.Reason is Unproven or "QUANTITY_UNPROVEN") ||
            denials.Any(rule => rule.Scope.RequiresSequence || !bases.ContainsKey(rule.Id)))
            return Result("UNKNOWN", "APPLICABILITY_UNPROVEN");
        if (mandatory.Length == 1 && mandatory[0].Reason != Applicable)
            return Result("NO_MATCH", "MANDATORY_RULE_UNAVAILABLE");
        if (query.Choice is { } choice)
        {
            if (choice.Catalogue != catalogue.Reference) return Result("CONFLICT", "CHOICE_STALE");
            var selected = matches.SingleOrDefault(candidate => candidate.RuleId == choice.RuleId);
            if (selected is null || mandatory.Length == 1 && selected.RuleId != mandatory[0].RuleId)
                return Result("CONFLICT", "CHOICE_NOT_APPLICABLE");
            return Result("MATCH", "EXPLICIT_CHOICE", selected.RuleId);
        }
        if (mandatory.Length == 1) return Result("MATCH", "MANDATORY_RULE", mandatory[0].RuleId);
        return matches.Length switch
        {
            0 => Result("NO_MATCH", "NO_APPLICABLE_RULE"),
            1 => Result("MATCH", "UNIQUE_RULE", matches[0].RuleId),
            _ => Result("UNKNOWN", "CHOICE_REQUIRED")
        };
    }

    internal static EngineeringSourceRefV1[] Dependencies(SubstitutionResolveV1 query, IEnumerable<EngineeringSourceRefV1> bases) =>
        new[] { query.Configuration, query.Required.Bom, query.Required.Material.Item, query.Site,
            Reference(query.Customer), Reference(query.Required.Material.Unit) }
            .Concat(bases).Distinct().ToArray();

    internal static bool InScope(SubstitutionRuleV1 rule, SubstitutionResolveV1 query, DateTimeOffset at) =>
        rule.Required == query.Required && rule.Scope.Site == query.Site && rule.Scope.Customer == query.Customer &&
        rule.Scope.Activity == query.Activity && EngineeringBomValuesV1.SameOptions(rule.Scope.Options, query.Options) &&
        EngineeringBomValuesV1.MaterialTime(rule.Scope.ValidFrom) <= at && at < EngineeringBomValuesV1.MaterialTime(rule.Scope.ValidTo);

    internal static EngineeringSourceRefV1 Reference(BusinessPartnerIdentityRefV1 source) =>
        new(source.Owner, source.Id, source.Version, source.Digest);

    internal static EngineeringSourceRefV1 Reference(UomProfileRefV1 source) =>
        new(source.Owner, source.Id, source.Version, source.Digest);

    internal static bool SameCombination(SubstitutionRuleV1 left, SubstitutionRuleV1 right) =>
        left.Provided.Length == right.Provided.Length && left.Provided.ToHashSet().SetEquals(right.Provided);

    private static SubstitutionCandidateV1 Candidate(SubstitutionRuleV1 rule, string reason, SubstitutionConsumptionV1[]? quantities = null) =>
        new(rule.Id, rule.BasisBom, rule.BasisApproval, rule.Disposition, reason, quantities ?? []);

    private static BigInteger Exact(string value) => UomProfileValuesV1.NonNegativeQuantityUnits(value, UomProfileValuesV1.MaxDigits);

    private static SubstitutionConsumptionV1 Consumption(SubstitutionRuleV1 rule, SubstitutionBasisV1 basis,
        SubstitutionMeasureV1 member, string requiredQuantity)
    {
        var originalDemand = Exact(basis.RequiredQuantity);
        var quantity = Exact(member.Quantity);
        var loss = member.Loss is null ? BigInteger.Zero : Exact(member.Loss);
        var (perUnitNumerator, perUnitDenominator) = Ratio(quantity, originalDemand);
        var (lossNumerator, lossDenominator) = Ratio(loss, originalDemand);
        var from = member.FromProfile;
        var to = member.ToProfile;
        var scale = from.QuantityScale!.Value;
        var increment = from.PackMultiple is { } pack
            ? UomProfileValuesV1.NonNegativeQuantityUnits(pack, scale)
            : BigInteger.One;
        var count = BigInteger.DivRem((quantity + loss) * Exact(requiredQuantity) * BigInteger.Pow(10, scale),
            originalDemand * increment * BigInteger.Pow(10, UomProfileValuesV1.MaxDigits), out var remainder);
        if (!remainder.IsZero)
        {
            if (rule.Rounding != "CEILING") throw UomProfileValuesV1.Error("CFG_QUANTITY_NOT_EXACT");
            count += BigInteger.One;
        }
        var text = DecimalText(count * increment, scale);
        var targetQuantity = UomProfileValuesV1.ConvertExact(text, from, to);
        return new(member.Material, perUnitNumerator, perUnitDenominator, lossNumerator, lossDenominator, text, rule.Rounding,
            member.Target, targetQuantity, member.Base, from.Numerator, from.Denominator, to.Numerator, to.Denominator);
    }

    private static string DecimalText(BigInteger units, int scale)
    {
        var digits = units.ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
        return scale == 0 ? digits : digits.Insert(digits.Length - scale, ".");
    }

    private static (string Numerator, string Denominator) Ratio(BigInteger numerator, BigInteger denominator)
    {
        var divisor = BigInteger.GreatestCommonDivisor(numerator, denominator);
        return ((numerator / divisor).ToString(CultureInfo.InvariantCulture), (denominator / divisor).ToString(CultureInfo.InvariantCulture));
    }
}
