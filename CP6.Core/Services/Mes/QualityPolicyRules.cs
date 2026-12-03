using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Mes;

internal static class QualityPolicyRules
{
    internal static OrderPriceCorrectionException Error(string code, int status = 422) => new(code, status);
    internal static string Digest<T>(T value) => MainOwnerOperationJournalV1.Digest(QualityPolicyEvidenceV1.Encode(value));

    internal static decimal Quantity(string? value)
    {
        if (value is not { Length: > 0 and <= 22 } ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ||
            number >= 10000000000000m || number.ToString("0.########", CultureInfo.InvariantCulture) != value)
            throw Error("QAP_QUANTITY_INVALID", 400);
        return number;
    }

    internal static void ValidateCountTable(QualityCountBandV1[] bands, long minimum, long maximum)
    {
        var next = minimum;
        if (minimum <= 0 || minimum > maximum || maximum >= 10000000000000L || bands is not { Length: > 0 })
            throw Error("UNSUPPORTED_PLAN");
        foreach (var band in bands.OrderBy(b => b.MinimumPopulation))
        {
            if (band.MinimumPopulation != next) throw Error("PLAN_COVERAGE_GAP");
            if (band.MaximumPopulation < band.MinimumPopulation || band.MaximumPopulation > maximum ||
                band.SampleCount <= 0 || band.SampleCount > band.MinimumPopulation || band.AcceptanceNumber < 0 ||
                band.RejectionNumber <= band.AcceptanceNumber || band.RejectionNumber > band.SampleCount + 1)
                throw Error("UNSUPPORTED_PLAN");
            next = band.MaximumPopulation + 1;
        }
        if (next != maximum + 1) throw Error("PLAN_COVERAGE_GAP");
    }

    internal static void ValidateGround(string mode, QualityRequirementV1[] requirements,
        QualityGroundDecisionV1[] decisions, string? budgetKind)
    {
        if (budgetKind != "NONCONSUMPTIVE") throw Error("UNSUPPORTED_BUDGET");
        if (mode is not ("NONE" or "EXEMPT") || decisions.Length != requirements.Length ||
            decisions.DistinctBy(d => d.RequirementId).Count() != decisions.Length)
            throw Error("QUALITY_REQUIREMENTS_INCOMPLETE");
        foreach (var requirement in requirements)
        {
            var decision = decisions.SingleOrDefault(d => d.RequirementId == requirement.Id);
            if (decision == null) throw Error("QUALITY_REQUIREMENTS_INCOMPLETE");
            if (requirement.Applicability == "NOT_APPLICABLE")
            {
                if (decision.Disposition != "NOT_APPLICABLE" || requirement.ApplicabilityBasis == null ||
                    decision.Basis != requirement.ApplicabilityBasis || decision.WaiverAuthority != null)
                    throw Error("REQUIREMENT_NOT_APPLICABLE_UNPROVEN");
                continue;
            }
            if (requirement.Applicability != "APPLIES") throw Error("QUALITY_REQUIREMENTS_INCOMPLETE");
            if (mode != "EXEMPT" || !requirement.Waivable || requirement.WaiverBasis == null)
                throw Error(requirement.Mandatory ? "MANDATORY_NOT_WAIVABLE" : "WAIVER_AUTHORITY_MISSING");
            if (decision.Disposition != "WAIVED" || decision.WaiverAuthority != requirement.WaiverBasis ||
                decision.Basis != requirement.WaiverBasis)
                throw Error("WAIVER_AUTHORITY_MISSING");
        }
        if (mode == "EXEMPT" && !requirements.Any(r => r.Applicability == "APPLIES")) throw Error("NO_APPLICABLE_WAIVER");
    }

    internal static void ValidatePlan(QualityPolicyScopeV1 scope, QualityRequirementV1[] requirements,
        QualityCharacteristicV1[] characteristics, QualityCharacteristicV1[] approved)
    {
        if (requirements.Any(r => r.Applicability == "UNKNOWN")) throw Error("QUALITY_REQUIREMENTS_INCOMPLETE");
        var applicable = requirements.Where(r => r.Applicability == "APPLIES").ToArray();
        if (applicable.Length == 0 || characteristics.Length != applicable.Length ||
            characteristics.DistinctBy(c => c.RequirementId).Count() != applicable.Length)
            throw Error("QUALITY_REQUIREMENTS_INCOMPLETE");
        foreach (var item in characteristics)
        {
            var r = applicable.SingleOrDefault(r => r.Id == item.RequirementId) ?? throw Error("QUALITY_REQUIREMENTS_INCOMPLETE");
            if (item.StandardDocument != r.StandardDocument || !approved.Any(p => p.RequirementId == r.Id && Digest(p) == Digest(item)))
                throw Error("UNSUPPORTED_PLAN");
            switch (item.Kind)
            {
                case "COUNT_TABLE" when item.Selection == "CANONICAL_HASH_ORDER" && item.PointTemplate == null &&
                    Evidence(item.SamplingTable) && Evidence(item.Homogeneity):
                    var min = Quantity(scope.Minimum);
                    if (scope.Maximum == null) throw Error("UNSUPPORTED_PLAN");
                    var max = Quantity(scope.Maximum);
                    if (min != decimal.Truncate(min) || max != decimal.Truncate(max)) throw Error("UNIT_NOT_EXACT");
                    ValidateCountTable(item.Bands, (long)min, (long)max);
                    break;
                case "FULL_COUNT" when item.Bands.Length == 0 && item.Selection == "ALL" && item.PointTemplate == null:
                case "MEASUREMENT_POINTS" when item.Bands.Length == 0 && item.Selection == "POINTS_ONLY" &&
                    Evidence(item.PointTemplate) && Evidence(item.Method):
                    break;
                default: throw Error("UNSUPPORTED_PLAN");
            }
        }
    }

    internal static bool Evidence(EngineeringSourceRefV1? value) => value != null && value.Id != Guid.Empty &&
        !string.IsNullOrWhiteSpace(value.Owner) && !string.IsNullOrWhiteSpace(value.Version) &&
        EngineeringProductValuesV1.ValidDigest(value.Digest);

    internal static void Input(string kind, QualityPolicyInputV1? input)
    {
        if (input == null || !EngineeringProductValuesV1.ValidText(input.Name, 120, true) ||
            input.Bindings is not { Length: > 0 and <= 64 } || input.Bindings.Any(b => b?.Scope == null))
            throw Error("QAP_INPUT_INVALID", 400);
        if (kind == "PLAN" && (input.Mode != "REQUIRED" || input.Decisions != null || input.Plan != null || input.Ground != null) ||
            kind == "GROUND" && (input.Mode is not ("NONE" or "EXEMPT") || input.Characteristics != null || input.Plan != null || input.Ground != null) ||
            kind == "POLICY" && (input.Mode is not ("REQUIRED" or "NONE" or "EXEMPT") || input.Characteristics != null ||
                input.Decisions != null || input.ProfessionalTerms != null ||
                (input.Mode == "REQUIRED" ? input.Ground != null : input.Plan != null)))
            throw Error("QAP_INPUT_INVALID", 400);
        if (input.Characteristics?.Any(c => c == null || c.Bands == null || c.Bands.Any(b => b == null)) == true ||
            input.Decisions?.Any(d => d == null || d.Basis == null) == true)
            throw Error("QAP_INPUT_INVALID", 400);
        foreach (var b in input.Bindings)
        {
            var s = b.Scope;
            QualitySpecificationValuesV1.Ref(b.Specification);
            QualitySpecificationValuesV1.Ref(b.SpecificationControl, QualitySpecificationValuesV1.ControlOwner);
            EngineeringProductValuesV1.Reference(s.Product);
            QualitySpecificationValuesV1.Ref(s.Site, EngineeringProductValuesV1.SiteOwner);
            UomProfileValuesV1.Reference(s.PopulationUnit);
            if ((s.Stage, s.SourceKind) is not (("IQC","PURCHASE_RECEIPT") or ("IPQC","OPERATION") or ("FQC","OUTPUT") or ("TRIAL_INSPECTION","TRIAL_OUTPUT")) ||
                !EngineeringProductValuesV1.ValidText(s.Purpose,256,true) || s.From >= s.Until ||
                s.Supplier != null && s.SupplierNotApplicable != null || s.Operation == Guid.Empty ||
                b.TechnicalNa == null && b.TechnicalNaControl != null ||
                b.Baseline != null && b.TechnicalNa != null || (b.DispatchId == null) != (b.UseAuthorization == null) ||
                b.DispatchId != null && b.Baseline == null) throw Error("QAP_SCOPE_INVALID", 400);
            var minimum = Quantity(s.Minimum);
            if (s.Maximum != null && Quantity(s.Maximum) < minimum) throw Error("QAP_SCOPE_INVALID", 400);
            if (s.Domains != null)
            {
                if (s.Domains.Length == 0 || s.Domains.Any(d => d?.Domain == null) ||
                    s.Domains.DistinctBy(d => d.Domain).Count() != s.Domains.Length) throw Error("QAP_SCOPE_INVALID", 400);
                foreach (var d in s.Domains) _ = Ranges(d.Ranges);
            }
        }
    }

    internal static (decimal From, decimal To)[] Ranges(QualityRangeV1[]? ranges)
    {
        if (ranges is not { Length: > 0 } || ranges.Any(r => r == null)) throw Error("QAP_RANGES_INVALID",400);
        var result = new List<(decimal From,decimal To)>();
        foreach (var range in ranges.Select(r => (From: Quantity(r.From), To: Quantity(r.To))).OrderBy(r => r.From))
        {
            if (range.From >= range.To || result.Count > 0 && range.From < result[^1].To) throw Error("QAP_RANGES_INVALID",400);
            if (result.Count > 0 && result[^1].To == range.From) result[^1] = (result[^1].From,range.To);
            else result.Add(range);
        }
        return result.ToArray();
    }

    internal static bool SameAxes(QualityTechnicalBindingV1 a, QualityTechnicalBindingV1 b) =>
        a.Scope.Product == b.Scope.Product && a.Scope.Site == b.Scope.Site && a.Scope.Stage == b.Scope.Stage &&
        a.Scope.SourceKind == b.Scope.SourceKind && a.Scope.Purpose == b.Scope.Purpose &&
        a.Scope.Supplier == b.Scope.Supplier && a.Scope.Configuration == b.Scope.Configuration &&
        a.Scope.Operation == b.Scope.Operation && a.Baseline == b.Baseline && a.TechnicalNa == b.TechnicalNa;

    internal static bool Intersects(QualityTechnicalBindingV1 a, QualityTechnicalBindingV1 b)
    {
        var x = a.Scope; var y = b.Scope;
        if (!SameAxes(a,b) || x.From >= y.Until || y.From >= x.Until) return false;
        if (x.PopulationUnit == y.PopulationUnit && (x.Maximum != null && Quantity(x.Maximum) < Quantity(y.Minimum) ||
            y.Maximum != null && Quantity(y.Maximum) < Quantity(x.Minimum))) return false;
        return x.Domains == null || y.Domains == null || x.Domains.Any(d =>
            y.Domains.Any(e => d.Domain == e.Domain && (x.PopulationUnit != y.PopulationUnit ||
                Ranges(d.Ranges).Any(r => Ranges(e.Ranges).Any(s => r.From < s.To && s.From < r.To)))));
    }

    internal static bool Matches(QualityTechnicalBindingV1 binding, QualityPopulationV1 source)
    {
        var scope = binding.Scope;
        if (!SameAxes(binding,source.Binding) || scope.SupplierNotApplicable != source.Binding.Scope.SupplierNotApplicable ||
            scope.PopulationUnit != source.Binding.Scope.PopulationUnit ||
            source.OccurredAt < scope.From || source.OccurredAt >= scope.Until) return false;
        var qty = Quantity(source.PopulationQuantity);
        var actual = Ranges(source.Ranges);
        if (actual.Sum(r => r.To-r.From) != qty) throw Error("SOURCE_QUANTITY_MISMATCH");
        if (qty < Quantity(scope.Minimum) || scope.Maximum != null && qty > Quantity(scope.Maximum)) return false;
        if (scope.Domains == null) return true;
        var permitted = scope.Domains.SingleOrDefault(d => d.Domain == source.Domain);
        return permitted != null && actual.All(r => Ranges(permitted.Ranges).Any(p => p.From <= r.From && p.To >= r.To));
    }
}
