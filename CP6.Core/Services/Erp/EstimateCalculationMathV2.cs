using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Fin;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;

namespace CP6.Core.Services.Erp;

internal static class EstimateCalculationMathV2
{
    private const int InputScale = 12;
    private const int CostScale = 6;
    private static readonly BigInteger MaximumAmount = Pow(24) - 1;
    private static readonly BigInteger MaximumIntermediate = Pow(38) - 1;

    private sealed record Line(EstimateDraftCostLineV2 Input, UomProfileInputV1 Unit, EstimateDraftMaterialV2? Material,
        EstimateMaterialCoverageV2? Coverage, BigInteger Usage, BigInteger Rate, BigInteger Factor, string? ZeroReason,
        string? OccurrenceId);

    internal static EstimateCalculationResultV2 Calculate(EstimateCalculationInputV2 input)
    {
        if (input.Head.IncompleteReasons.Length > 0) throw Invalid("INPUT_INCOMPLETE");
        var body = input.Draft.Body;
        var currency = Read<CurrencyPolicyInputV1>(input.Resolve(body.Currency, "CURRENCY"));
        if (currency is not { Enabled: true, Rounding: "HALF_EVEN", MinorDigits: >= 0 and <= 4, PriceDigits: >= 0 and <= 6 })
            throw Invalid("EST_CURRENCY_POLICY_UNSUPPORTED");
        var outputUnit = Unit(input, body.OutputUnit);
        var lines = body.CostLines.Select(line => Prepare(input, line)).ToArray();
        if (lines.Where(x => x.OccurrenceId is not null).GroupBy(x => x.Material?.Position?.UsageBinding)
            .Any(group => group.Count() > 1))
            throw Invalid("EST_MATERIAL_OCCURRENCE_DUPLICATE");
        if (lines.GroupBy(x => new
            {
                x.Input.Kind, x.Input.MaterialId, x.Input.ProcessId, x.Input.Mode, x.Input.MeasureUnit,
                x.Input.Rate, x.OccurrenceId, x.Usage
            }).Any(group => group.Count() > 1))
            throw Invalid("EST_COST_BASIS_DUPLICATE");

        var hasArea = lines.Any(x => x.Input.Mode == "DIMENSIONAL");
        var sheetArea = hasArea ? EstUnits(body.Paper?.SheetWidth, positive: true) *
            EstUnits(body.Paper?.SheetLength, positive: true) : BigInteger.Zero;
        var excluded = body.Materials.Where(x => x.CostDisposition == "NOT_COSTED")
            .Select(x => new EstimateCalculationExclusionV2(x.MaterialId, "MATERIAL", x.Identity.DisplayName, x.NoCostReason!))
            .Concat(body.Processes.Where(x => x.CostDisposition == "NOT_COSTED")
                .Select(x => new EstimateCalculationExclusionV2(x.ProcessId, "PROCESS", x.Label, x.NoCostReason!))).ToArray();
        var declared = body.Materials.Where(x => x.Identity.Kind == "ESTIMATE_SPECIFICATION").Select(x => x.MaterialId).ToArray();
        var assumptions = input.Bindings.Where(x => x.Knowledge == "ASSUMPTION").Select(x =>
            new EstimateCalculationAssumptionV2(x.Reference, x.Kind, x.Value.GetProperty("value").GetString()!,
                x.Value.GetProperty("reason").GetString()!,
                x.Value.TryGetProperty("zeroReason", out var zero) ? zero.GetString() : null)).ToArray();
        var tiers = body.Quantities.Select(CalculateTier).ToArray();
        return new(input.Head.Model, currency.Code, outputUnit.Code,
            assumptions.Length != 0 || declared.Length != 0 || lines.Any(x => x.Input.Usage is null) ? "HAS_ASSUMPTIONS" : "OWNER_SOURCED",
            excluded.Length == 0 ? "AS_DECLARED" : "HAS_EXCLUSIONS", excluded,
            assumptions.Select(x => x.Binding).ToArray(), assumptions, declared, tiers,
            body.ProductType is "SERVICE" or "PURCHASE_ONLY" ? "NOT_REQUIRED_FOR_ESTIMATE" :
                input.Bindings.Any(x => x.Kind == "ENGINEERING") ? "SOURCE_PROVEN" : "UNKNOWN",
            "SUCCEEDED");

        EstimateCalculationTierV2 CalculateTier(string text, int index)
        {
            var quantity = EstUnits(text, positive: true);
            RequireScale(quantity, outputUnit.QuantityScale!.Value);
            var total = BigInteger.Zero;
            var detail = lines.Select(line =>
            {
                var (exactUsage, scale, origin) = line.Input.Mode switch
                {
                    "DIMENSIONAL" => (sheetArea * quantity * line.Factor, InputScale * 4 + 6, "PAPER_DIMENSIONAL"),
                    "PER_OUTPUT" => (line.Usage * quantity, InputScale * 2, line.Input.Usage is null ? "MANUAL_INPUT" : "OWNER_PROJECTION"),
                    _ => (line.Usage, InputScale, line.Input.Usage is null ? "MANUAL_INPUT" : "OWNER_PROJECTION")
                };
                if (exactUsage > MaximumIntermediate * Pow(scale - InputScale))
                    throw Invalid("AMOUNT_OVERFLOW");
                var cost = Amount(RoundEven(exactUsage * line.Rate, Pow(scale + InputScale - CostScale)));
                total = Amount(total + cost);
                return new EstimateCalculationLineV2(line.Input.LineId, line.Input.BasisKey, line.Input.Kind, line.Input.Label,
                    line.Input.MaterialId, line.Input.ProcessId, line.OccurrenceId, line.Input.Mode, line.Unit.Code, line.Unit.DimensionKey,
                    origin, Format(RoundEven(exactUsage, Pow(scale - InputScale)), InputScale),
                    Format(line.Rate, InputScale), Format(cost, CostScale), line.Input.Rate!, line.Input.Usage,
                    line.Input.Factor, line.ZeroReason, line.Input.UsageReason, line.Coverage);
            }).ToArray();
            var unitCost = Amount(RoundEven(total * Pow(InputScale), quantity));
            var slot = index + 1;
            var area = hasArea ? Format(RoundEven(sheetArea * quantity, Pow(InputScale * 3)), CostScale) : null;
            var (suggested, proposed, amount, markup, margin) = Price(body.PricePlan, slot, quantity, unitCost, currency);
            return new(slot, text, area, detail, Format(total, CostScale), Format(unitCost, CostScale), suggested, proposed, amount, markup, margin);
        }
    }

    private static Line Prepare(EstimateCalculationInputV2 input, EstimateDraftCostLineV2 line)
    {
        var body = input.Draft.Body;
        var material = body.Materials.SingleOrDefault(x => x.MaterialId == line.MaterialId);
        var coverage = EstimateCalculationInputV2.Coverage(body, material);
        var rate = input.Resolve(line.Rate, "RATE", "PAPER_PRICE", "RATE_ASSUMPTION");
        if ((rate.MaterialCoverage ?? rate.PaperCoverageEvidence?.Criteria.MaterialCoverage) != coverage)
            throw Invalid("RATE_SELECTOR_STALE");
        var rateValue = rate.Kind == "RATE_ASSUMPTION" ? "value" : "amount";
        var amount = EstUnits(rate.Value.GetProperty(rateValue).GetString(), isRate: true);
        var zeroReason = rate.Value.TryGetProperty("zeroReason", out var reason) ? reason.GetString() : null;
        if (amount.IsZero)
        {
            if (rate is { Kind: "RATE", Source.Owner: ManufacturingRateOwnerV1.EstimateRateOwner })
            {
                if (!HasFinZeroRateApproval(rate.Value)) throw Invalid("EST_ZERO_REASON_INVALID");
                zeroReason = "Fin 已批准零费率";
            }
            else if (!SheetPriceProfileCatalogV1.Code(zeroReason, 1000))
                throw Invalid("EST_ZERO_REASON_INVALID");
        }
        var measure = Unit(input, line.MeasureUnit);
        if (line.Mode == "DIMENSIONAL")
        {
            var factor = input.Resolve(line.Factor, "FACTOR_ASSUMPTION");
            if (line.GrossUsage is not null || line.Usage is not null || material?.PaperRole is null ||
                factor.MaterialCoverage != coverage || measure.Code != "M2" || measure.DimensionKey != "AREA")
                throw Invalid("EST_DIMENSIONAL_USAGE_INVALID");
            return new(line, measure, material, coverage, BigInteger.Zero, amount,
                EstUnits(factor.Value.GetProperty("value").GetString(), positive: true), zeroReason, null);
        }
        if (line.Factor is not null) throw Invalid("EST_USAGE_FACTOR_NOT_APPLICABLE");
        var usage = EstUnits(line.GrossUsage, positive: true);
        RequireScale(usage, measure.QuantityScale!.Value);
        string? occurrence = null;
        if (line.Usage is not null)
        {
            var original = Read<EstimateDraftUsageOriginalV2>(input.Resolve(line.Usage, "USAGE"));
            if (material?.Position is not { Kind: "OWNER_OCCURRENCE" } position || position.UsageBinding != line.Usage ||
                original.OccurrenceId != position.OccurrenceId || original.NormalizationEvidence is not { } evidence ||
                original.QuantityBasis != "GROSS_PLANNED_CONSUMPTION" || !Reference(original.Bom) ||
                original.Product is null || body.Product is null || original.Product != input.Resolve(body.Product, "PRODUCT").Source ||
                (original.Route is null) != (original.RouteStepId is null) ||
                !SheetPriceProfileCatalogV1.Code(evidence.Owner, 128) || !SheetPriceProfileCatalogV1.Code(evidence.Id, 128) ||
                !SheetPriceProfileCatalogV1.Digest(evidence.Digest))
                throw Invalid("USAGE_MODEL_UNSUPPORTED");
            if (original.Route is { } route)
            {
                var process = body.Processes.SingleOrDefault(x => x.ProcessId == position.ProcessId);
                var step = input.Resolve(process?.RoutingStep, "ROUTE_STEP");
                var stepOriginal = Read<EstimateDraftEngineeringOriginalV2>(step);
                if (step.Source is not { } actual || actual.Owner != route.Owner || actual.Version != route.Version ||
                    actual.Digest != route.Digest || !Guid.TryParse(route.Id, out var routeId) ||
                    !Guid.TryParse(actual.Id, out var actualId) || routeId != actualId ||
                    !Guid.TryParse(original.RouteStepId, out var stepId) || stepOriginal.OccurrenceId != stepId)
                    throw Invalid("EST_USAGE_SELECTOR_STALE");
            }
            occurrence = original.OccurrenceId;
        }
        else if (material?.Position?.Kind == "OWNER_OCCURRENCE")
            throw Invalid("EST_USAGE_SELECTOR_STALE");
        return new(line, measure, material, coverage, usage, amount, BigInteger.Zero, zeroReason, occurrence);
    }

    private static bool HasFinZeroRateApproval(JsonElement value)
    {
        if (!value.TryGetProperty("zeroRateApproval", out var evidence) || evidence.ValueKind != JsonValueKind.Object)
            return false;
        var approval = evidence.Deserialize<ManufacturingRateOwnerV1.EstimateZeroRateApproval>(CommercialCanonicalV1.Json);
        return approval is not null &&
            Valid(approval.Policy, ManufacturingRateOwnerV1.ZeroRatePolicyPurpose) &&
            Valid(approval.Basis, ManufacturingRateOwnerV1.ZeroRateBasisPurpose);

        static bool Valid(EstimatePriceSourceRefV2? reference, string purpose) => Reference(reference) &&
            reference!.Owner == ManufacturingRateOwnerV1.EstimateRateOwner && reference.Purpose == purpose;
    }

    private static (string? Suggested, string? Proposed, string? Amount, string? Markup, string? Margin) Price(
        EstimateDraftPricePlanV2 plan, int slot, BigInteger quantity, BigInteger unitCost, CurrencyPolicyInputV1 currency)
    {
        if (plan.Kind == "COST_ONLY") return (null, null, null, null, null);
        var priceScale = currency.PriceDigits!.Value;
        var minorScale = currency.MinorDigits!.Value;
        BigInteger price;
        string? markup = null;
        if (plan.Kind == "MARKUP")
        {
            var percent = EstUnits(plan.Value, isRate: true);
            if (percent > 1000 * Pow(InputScale)) throw Invalid("EST_PRICE_PLAN_INVALID");
            var hundred = 100 * Pow(InputScale);
            price = RoundEven(unitCost * (hundred + percent), hundred * Pow(CostScale - priceScale));
            markup = Format(percent, InputScale);
        }
        else
        {
            var manual = plan.ManualPrices?.SingleOrDefault(x => x.Slot == slot) ?? throw Invalid("EST_MANUAL_TIER_PRICE_REQUIRED");
            var declared = EstUnits(manual.UnitPrice, isRate: true);
            RequireScale(declared, priceScale);
            price = declared / Pow(InputScale - priceScale);
            if (price.IsZero && string.IsNullOrWhiteSpace(manual.Reason))
                throw Invalid("EST_ZERO_REASON_INVALID");
        }
        var priceAtCostScale = Amount(price * Pow(CostScale - priceScale));
        var proposedAmount = RoundEven(price * quantity, Pow(priceScale + InputScale - minorScale));
        Amount(proposedAmount * Pow(CostScale - minorScale));
        var margin = price.IsZero ? null :
            Format(RoundEven((priceAtCostScale - unitCost) * 100 * Pow(CostScale), priceAtCostScale), CostScale);
        var formattedPrice = Format(price, priceScale);
        return (plan.Kind == "MARKUP" ? formattedPrice : null, formattedPrice,
            Format(proposedAmount, minorScale), markup, margin);
    }

    private static UomProfileInputV1 Unit(EstimateCalculationInputV2 input, EstimatePriceBindingRefV2? reference)
    {
        var unit = Read<UomProfileInputV1>(input.Resolve(reference, "UOM"));
        if (unit is not { Enabled: true, QuantityScale: >= 0 and <= InputScale })
            throw Invalid("EST_PRICE_PRECISION_UNSUPPORTED");
        return unit;
    }

    private static T Read<T>(EstimateDraftBindingV2 binding) where T : class =>
        binding.Value.Deserialize<T>(CommercialCanonicalV1.Json) ?? throw Invalid("EST_BINDING_MISMATCH");

    private static void RequireScale(BigInteger amount, int scale)
    {
        if (amount % Pow(InputScale - scale) != 0) throw Invalid("EST_PRICE_PRECISION_UNSUPPORTED");
    }

    private static BigInteger Pow(int power) => BigInteger.Pow(10, power);

    private static BigInteger Amount(BigInteger value) =>
        value <= MaximumAmount ? value : throw Invalid("AMOUNT_OVERFLOW");

    private static BigInteger RoundEven(BigInteger value, BigInteger divisor)
    {
        var rounded = BigInteger.DivRem(BigInteger.Abs(value), divisor, out var remainder);
        var half = (2 * remainder).CompareTo(divisor);
        if (half > 0 || half == 0 && !rounded.IsEven) rounded++;
        return value.Sign < 0 ? -rounded : rounded;
    }

    private static string Format(BigInteger value, int scale)
    {
        var magnitude = BigInteger.Abs(value).ToString(CultureInfo.InvariantCulture);
        var text = scale == 0 ? magnitude : magnitude.PadLeft(scale + 1, '0');
        if (scale != 0) text = text.Insert(text.Length - scale, ".").TrimEnd('0').TrimEnd('.');
        return value.Sign < 0 ? "-" + text : text;
    }
}
