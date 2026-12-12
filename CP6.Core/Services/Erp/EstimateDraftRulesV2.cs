using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.SheetPriceProfileCatalogV1;

namespace CP6.Core.Services.Erp;

internal static class EstimateDraftRulesV2
{
    internal const long MaximumRevision = 9_007_199_254_740_991;

    internal static OrderPriceCorrectionException Invalid(string code = "EST_DRAFT_INVALID") => Failure(code, 422);

    internal static string Selector(EstimateDraftBodyV2 body) =>
        CommercialCanonicalV1.Digest("EST-DRAFT-SELECTOR-2",
            new { body.Profile, body.ProductType, body.BasisDate, body.Customer, body.Product, body.Currency,
                body.OutputUnit, body.Quantities, body.Paper });

    internal static bool SameModel(EstimateDraftBodyV2 prior, EstimateDraftBodyV2 next) =>
        prior.Profile == next.Profile && prior.Paper?.PrimaryModel == next.Paper?.PrimaryModel;

    internal static EstimateDraftBindingV2 Resolve(IReadOnlyDictionary<Guid, EstimateDraftBindingV2> bindings,
        EstimatePriceBindingRefV2? reference, params string[] kinds)
    {
        if (reference is null || !bindings.TryGetValue(reference.BindingId, out var item) ||
            reference != item.Reference || !kinds.Contains(item.Kind, StringComparer.Ordinal))
            throw Invalid("EST_BINDING_MISMATCH");
        return item;
    }

    internal static void ValidateRoles(IReadOnlyDictionary<Guid, EstimateDraftBindingV2> bindings,
        EstimateDraftDependenciesV2? roles, bool required)
    {
        if (roles is null)
        {
            if (required) throw Invalid("EST_RATE_DEPENDENCIES_REQUIRED");
            return;
        }
        Resolve(bindings, roles.Currency, "CURRENCY");
        Resolve(bindings, roles.MeasureUnit, "UOM");
        Resolve(bindings, roles.OutputUnit, "UOM");
        Optional(bindings, roles.Material, "MATERIAL");
        Optional(bindings, roles.Usage, "USAGE");
        Optional(bindings, roles.Engineering, "ENGINEERING", "ROUTE_STEP");
    }

    private static void Optional(IReadOnlyDictionary<Guid, EstimateDraftBindingV2> sources,
        EstimatePriceBindingRefV2? reference, params string[] kinds)
    {
        if (reference is not null) Resolve(sources, reference, kinds);
    }

    internal static string[] Validate(EstimateDraftBodyV2? body, EstimateDraftBindingV2[] bindings)
    {
        if (body is null || !Code(body.Title, 200) || body.BasisDate == default ||
            body.Profile is not ("PAPER_SHEET" or "GENERAL_MATERIAL") ||
            body.ProductType is not ("UNKNOWN" or "CUSTOM_MAKE" or "STANDARD" or "PURCHASE_ONLY" or "SERVICE") ||
            body.Materials is not { Length: <= 200 } || body.Processes is not { Length: <= 200 } ||
            body.CostLines is not { Length: <= 200 } || body.Quantities is not { Length: <= 8 } ||
            body.Materials.Any(x => x is null || x.MaterialId == Guid.Empty || x.Identity is null) ||
            body.Processes.Any(x => x is null || x.ProcessId == Guid.Empty || x.DisplaySequence is < 1 or > 200 || !Code(x.Label, 200)) ||
            body.CostLines.Any(x => x is null || x.LineId == Guid.Empty || !Code(x.BasisKey, 128) || !Code(x.Label, 200)))
            throw Invalid();
        if (body.Profile == "PAPER_SHEET")
        {
            if (body.Paper is not { PrimaryModel: "WHOLE_SHEET" or "LAYER_MATERIAL" } paper ||
                paper.Composition is not null && !Composition(paper.Composition)) throw Invalid("EST_PROFILE_CONTENT_CONFLICT");
            if (paper.SheetWidth is not null) EstUnits(paper.SheetWidth, positive: true);
            if (paper.SheetLength is not null) EstUnits(paper.SheetLength, positive: true);
        }
        else if (body.Paper is not null) throw Invalid("EST_PROFILE_CONTENT_CONFLICT");

        if (body.MaterialDisposition is not ("PRESENT" or "NONE_CONFIRMED" or "UNRESOLVED") ||
            body.MaterialDisposition == "PRESENT" && body.Materials.Length == 0 ||
            body.MaterialDisposition == "NONE_CONFIRMED" && (body.Materials.Length != 0 || !Code(body.NoMaterialReason, 1000)) ||
            body.MaterialDisposition != "NONE_CONFIRMED" && body.NoMaterialReason is not null)
            throw Invalid("EST_MATERIAL_COVERAGE_INVALID");
        if (body.Quantities.Select(x => EstUnits(x, positive: true)).Distinct().Count() != body.Quantities.Length ||
            body.Materials.Select(x => x.MaterialId).Distinct().Count() != body.Materials.Length ||
            body.Processes.Select(x => x.ProcessId).Distinct().Count() != body.Processes.Length ||
            body.Processes.Select(x => x.DisplaySequence).Distinct().Count() != body.Processes.Length ||
            body.CostLines.Select(x => x.LineId).Distinct().Count() != body.CostLines.Length ||
            body.CostLines.Select(x => x.BasisKey).Distinct(StringComparer.Ordinal).Count() != body.CostLines.Length)
            throw Invalid("EST_DUPLICATE_INPUT");
        var localIds = body.Materials.Select(x => x.MaterialId).Concat(body.Processes.Select(x => x.ProcessId))
            .Concat(body.CostLines.Select(x => x.LineId)).ToArray();
        if (localIds.Distinct().Count() != localIds.Length || bindings.Any(x => localIds.Contains(x.Reference.BindingId)))
            throw Invalid("EST_DUPLICATE_INPUT");

        var byBinding = bindings.ToDictionary(x => x.Reference.BindingId);
        Optional(byBinding, body.Customer, "CUSTOMER");
        Optional(byBinding, body.Product, "PRODUCT");
        Optional(byBinding, body.Currency, "CURRENCY");
        Optional(byBinding, body.OutputUnit, "UOM");
        var processes = body.Processes.ToDictionary(x => x.ProcessId);
        var materials = body.Materials.ToDictionary(x => x.MaterialId);
        var occurrences = new HashSet<(string Owner, string SourceId, string Occurrence)>();
        var gaps = new HashSet<string>(StringComparer.Ordinal);
        foreach (var material in body.Materials)
        {
            var identity = material.Identity;
            if (!Code(identity.DisplayName, 100) || identity.Kind is not ("OWNER_REFERENCE" or "ESTIMATE_SPECIFICATION"))
                throw Invalid("EST_MATERIAL_IDENTITY_INVALID");
            var binding = identity.Kind == "OWNER_REFERENCE" ? Resolve(byBinding, identity.MaterialBinding, "MATERIAL") : null;
            if (binding is null && (identity.MaterialBinding is not null || !Code(identity.Specification, 1000) ||
                !Code(identity.DeclaredReason, 1000)) || binding is not null && identity.DeclaredReason is not null)
                throw Invalid("EST_MATERIAL_IDENTITY_INVALID");
            if (material.PaperRole is not null && (body.Paper is null ||
                (body.Paper.PrimaryModel == "WHOLE_SHEET" ? material.PaperRole != "WHOLE_SHEET" :
                   material.PaperRole is not ("F" or "C" or "B"))))
                throw Invalid("EST_PROFILE_CONTENT_CONFLICT");
            ValidatePosition(material, binding, processes, byBinding, occurrences, gaps);
            var charged = body.CostLines.Any(x => x.MaterialId == material.MaterialId);
            ValidateDisposition(material.CostDisposition, material.NoCostReason, charged);
            if (material.CostDisposition == "COSTED" && !charged) gaps.Add("MATERIAL_COST_LINE_REQUIRED");
        }
        if (body.Materials.Where(x => x.PaperRole is not null).GroupBy(x => x.PaperRole).Any(x => x.Count() != 1))
            throw Invalid("EST_MATERIAL_COVERAGE_INVALID");
        foreach (var process in body.Processes)
        {
            if (process.RoutingStep is not null)
            {
                var routing = Resolve(byBinding, process.RoutingStep, "ROUTE_STEP");
                var product = Resolve(byBinding, body.Product, "PRODUCT").Source;
                var linked = routing.Value.Deserialize<EstimateDraftEngineeringOriginalV2>(CommercialCanonicalV1.Json);
                if (product is null || linked is null || linked.BusinessProduct.Id.ToString("D") != product.Id ||
                    linked.BusinessProduct.Owner != product.Owner || linked.BusinessProduct.Digest != product.Digest ||
                    linked.BusinessProduct.Version != product.Version)
                    throw Invalid("EST_ROUTING_SELECTOR_STALE");
                if (routing.Knowledge == "UNKNOWN") gaps.Add("ROUTING_REACQUISITION_REQUIRED");
            }
            var charged = body.CostLines.Any(x => x.ProcessId == process.ProcessId && x.Kind == "PROCESS");
            ValidateDisposition(process.CostDisposition, process.NoCostReason, charged);
            if (process.CostDisposition == "COSTED" && !charged) gaps.Add("PROCESS_COST_LINE_REQUIRED");
        }
        var selector = Selector(body);
        foreach (var line in body.CostLines)
            ValidateLine(body, line, processes, materials, byBinding, selector, gaps);
        if (body.ProductType == "UNKNOWN") gaps.Add("PRODUCT_TYPE_REQUIRED");
        if (body.Currency is null) gaps.Add("CURRENCY_REQUIRED");
        if (body.OutputUnit is null) gaps.Add("OUTPUT_UNIT_REQUIRED");
        if (body.Quantities.Length == 0) gaps.Add("QUANTITY_REQUIRED");
        if (body.CostLines.Length == 0) gaps.Add("COST_LINE_REQUIRED");
        if (body.MaterialDisposition == "UNRESOLVED") gaps.Add("MATERIAL_SCOPE_REQUIRED");
        ValidatePricePlan(body.PricePlan, body.Quantities.Length);
        return gaps.Order(StringComparer.Ordinal).ToArray();
    }

    private static void ValidatePosition(EstimateDraftMaterialV2 material, EstimateDraftBindingV2? identity,
        IReadOnlyDictionary<Guid, EstimateDraftProcessV2> processes, IReadOnlyDictionary<Guid, EstimateDraftBindingV2> bindings,
        HashSet<(string Owner, string SourceId, string Occurrence)> occurrences, HashSet<string> gaps)
    {
        var position = material.Position;
        if (position is null)
        {
            if (material.PositionRequirement == "REQUIRED") gaps.Add("MATERIAL_POSITION_REQUIRED");
            else if (material.PositionRequirement != "NOT_REQUIRED" || !Code(material.PositionReason, 1000))
                throw Invalid("EST_MATERIAL_POSITION_INVALID");
            return;
        }
        if (material.PositionRequirement != "REQUIRED" || material.PositionReason is not null)
            throw Invalid("EST_MATERIAL_POSITION_INVALID");
        if (position is { Kind: "ESTIMATE_PROCESS", ProcessId: Guid id, UsageBinding: null, OccurrenceId: null } && processes.ContainsKey(id))
            return;
        if (position is not { Kind: "OWNER_OCCURRENCE", OccurrenceId: string occurrence } ||
            !Code(occurrence, 128) || position.ProcessId is Guid process && !processes.ContainsKey(process))
            throw Invalid("EST_MATERIAL_POSITION_INVALID");
        var usage = Resolve(bindings, position.UsageBinding, "USAGE");
        if (usage.Source is null || identity?.Source is null ||
            usage.Value.Deserialize<EstimateDraftUsageOriginalV2>(CommercialCanonicalV1.Json) is not { } original ||
            original.OccurrenceId != occurrence || original.Material != identity.Source ||
            !occurrences.Add((usage.Source.Owner, usage.Source.Id, occurrence))) throw Invalid("EST_MATERIAL_POSITION_INVALID");
    }

    private static void ValidateDisposition(string disposition, string? reason, bool charged)
    {
        if (disposition == "COSTED" && reason is null || disposition == "NOT_COSTED" && !charged && Code(reason, 1000)) return;
        throw Invalid("EST_COST_DISPOSITION_INVALID");
    }

    private static void ValidateLine(EstimateDraftBodyV2 body, EstimateDraftCostLineV2 line,
        IReadOnlyDictionary<Guid, EstimateDraftProcessV2> processes, IReadOnlyDictionary<Guid, EstimateDraftMaterialV2> materials,
        IReadOnlyDictionary<Guid, EstimateDraftBindingV2> bindings, string selector, HashSet<string> gaps)
    {
        var material = line.MaterialId is Guid materialId ? materials.GetValueOrDefault(materialId) : null;
        if (line.Kind is not ("MATERIAL" or "PROCESS" or "OTHER") || (line.Kind == "MATERIAL") != (line.MaterialId is not null) ||
            line.MaterialId is not null && material is null || line.Kind == "PROCESS" && line.ProcessId is null ||
            line.ProcessId is Guid processId && !processes.ContainsKey(processId) ||
            material?.Position?.ProcessId is Guid positionProcess && positionProcess != line.ProcessId ||
            line.Mode is not ("PER_OUTPUT" or "PER_LOT" or "DIMENSIONAL") ||
            line.Mode == "DIMENSIONAL" && (body.Paper is null || material?.PaperRole is null))
            throw Invalid("EST_COST_LINE_INVALID");
        Resolve(bindings, line.MeasureUnit, "UOM");
        if (line.GrossUsage is not null) EstUnits(line.GrossUsage, positive: true);
        if (line.Usage is not null)
        {
            var usage = Resolve(bindings, line.Usage, "USAGE");
            var original = usage.Value.Deserialize<EstimateDraftUsageOriginalV2>(CommercialCanonicalV1.Json);
            if (original is null || line.GrossUsage != original.GrossUsage || line.Mode != original.Mode ||
                material?.Position?.UsageBinding is { } position && position != line.Usage ||
                Resolve(bindings, line.MeasureUnit, "UOM").Source != original.MeasureUnit ||
                Resolve(bindings, body.OutputUnit, "UOM").Source != original.OutputUnit ||
                !original.Quantities.SequenceEqual(body.Quantities))
                throw Invalid("EST_USAGE_SELECTOR_STALE");
        }
        else if (line.GrossUsage is not null && !Code(line.UsageReason, 1000)) throw Invalid("EST_USAGE_REASON_REQUIRED");
        if (line.GrossUsage is null && line.Mode != "DIMENSIONAL") gaps.Add("GROSS_USAGE_REQUIRED");
        if (line.Rate is null) gaps.Add("RATE_REQUIRED");
        else
        {
            var rate = Resolve(bindings, line.Rate, "RATE", "RATE_ASSUMPTION", "PAPER_PRICE");
            if (rate.Roles is not { } roles || roles.Currency != body.Currency || roles.OutputUnit != body.OutputUnit ||
                roles.MeasureUnit != line.MeasureUnit || roles.Material != material?.Identity.MaterialBinding ||
                roles.Usage != line.Usage || rate.SelectorDigest != selector)
                throw Invalid("EST_RATE_SELECTOR_STALE");
            if (material?.Identity.Kind == "ESTIMATE_SPECIFICATION" && rate.Kind != "RATE_ASSUMPTION")
                throw Invalid("EST_MATERIAL_ASSUMPTION_REQUIRED");
            if (rate.MaterialCoverage is { } coverage && coverage != EstimateCalculationInputV2.Coverage(body, material))
                throw Invalid("RATE_SELECTOR_STALE");
            if (rate.Knowledge == "UNKNOWN" || rate.Kind == "PAPER_PRICE" && rate.PaperCoverageEvidence is null)
                gaps.Add("RATE_REACQUISITION_REQUIRED");
        }
        if (line.Factor is not null)
        {
            var factor = Resolve(bindings, line.Factor, "FACTOR_ASSUMPTION");
            if (factor.SelectorDigest != selector) throw Invalid("EST_FACTOR_SELECTOR_STALE");
            if (factor.MaterialCoverage is { } coverage && coverage != EstimateCalculationInputV2.Coverage(body, material))
                throw Invalid("EST_FACTOR_SELECTOR_STALE");
            if (factor.Knowledge == "UNKNOWN") gaps.Add("FACTOR_REACQUISITION_REQUIRED");
        }
        if (line.Mode == "DIMENSIONAL" && (line.Factor is null || body.Paper?.SheetWidth is null || body.Paper.SheetLength is null))
            gaps.Add("PAPER_DIMENSIONS_OR_FACTOR_REQUIRED");
    }

    private static void ValidatePricePlan(EstimateDraftPricePlanV2? plan, int quantityCount)
    {
        if (plan?.ManualPrices is { } prices)
        {
            if (plan is not { Kind: "MANUAL", Value: null } || !Code(plan.Reason, 1000) ||
                prices.Length != quantityCount || prices.Any(x => x is null || !Code(x.Reason, 1000)) ||
                !prices.Select(x => x.Slot).Order().SequenceEqual(Enumerable.Range(1, quantityCount)))
                throw Invalid("EST_PRICE_PLAN_INVALID");
            foreach (var price in prices) EstUnits(price.UnitPrice, isRate: true);
            return;
        }
        if (plan is { Kind: "COST_ONLY", Value: null, Reason: null }) return;
        if (plan is not { Kind: "MARKUP" or "MANUAL" } || !Code(plan.Reason, 1000)) throw Invalid("EST_PRICE_PLAN_INVALID");
        EstUnits(plan.Value, isRate: true);
    }
}

internal sealed record EstimateDraftUsageOriginalV2(string OccurrenceId, EstimatePriceSourceRefV2 Material,
    EstimatePriceSourceRefV2 MeasureUnit, EstimatePriceSourceRefV2 OutputUnit, string GrossUsage, string Mode,
    string[] Quantities, EstimatePriceEvidenceRefV2? NormalizationEvidence = null,
    string? QuantityBasis = null, EstimatePriceSourceRefV2? Product = null, EstimatePriceSourceRefV2? Bom = null,
    EstimatePriceSourceRefV2? Route = null, string? RouteStepId = null);
