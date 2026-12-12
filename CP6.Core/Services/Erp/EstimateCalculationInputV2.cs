using CP6.Core.Services.ErpIntegration;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;

namespace CP6.Core.Services.Erp;

internal sealed class EstimateCalculationInputV2
{
    internal const string FormulaVersion = "EST-CALC-2";
    internal static readonly string FormulaDigest = CommercialCanonicalV1.Digest("EST-FORMULA-2", new
    {
        version = FormulaVersion, inputSchema = "EST-GENERAL/2", profileRevision = "1",
        costScale = 6, usageScale = 12, rounding = "HALF_EVEN",
        amountRule = "QUANTITY_X_ROUNDED_PRICE", perLotRule = "ONCE_PER_QUANTITY_SCENARIO",
        dimensionalProfile = "PAPER_SHEET", fx = false
    });

    internal EstimateFullDraftV2 Draft { get; }
    internal EstimateDraftBindingV2[] Bindings { get; }
    internal IReadOnlyDictionary<Guid, EstimateDraftBindingV2> ByBinding { get; }
    internal EstimateCalculationHeadV2 Head { get; }

    internal EstimateCalculationInputV2(EstimateFullDraftV2 draft)
    {
        Draft = draft;
        ByBinding = draft.Bindings.ToDictionary(x => x.Reference.BindingId);
        var body = draft.Body;
        var used = new Dictionary<Guid, EstimateDraftBindingV2>();
        var visiting = new HashSet<Guid>();
        foreach (var seed in new[] { body.Customer, body.Product, body.Currency, body.OutputUnit }
            .Concat(body.Materials.SelectMany(x => new[] { x.Identity.MaterialBinding, x.Position?.UsageBinding }))
            .Concat(body.Processes.Select(x => x.RoutingStep))
            .Concat(body.CostLines.SelectMany(x => new[] { x.MeasureUnit, x.Usage, x.Rate, x.Factor })))
            if (seed is not null) Include(seed);

        Bindings = used.Values.OrderBy(x => x.Reference.BindingId).ToArray();
        var gaps = Validate(body, draft.Bindings).ToHashSet(StringComparer.Ordinal);
        if (body.Paper is not null && !body.CostLines.Any(line => line.MaterialId is Guid materialId &&
            body.Materials.Any(material => material.MaterialId == materialId && material.PaperRole is not null)))
            gaps.Add("PAPER_PRIMARY_MATERIAL_REQUIRED");
        if (Bindings.Any(x => x.Knowledge == "UNKNOWN")) gaps.Add("SOURCE_REACQUISITION_REQUIRED");
        if (Bindings.Any(x => (x.Kind is "RATE" or "PAPER_PRICE") && x.OwnerWatermark is null))
            gaps.Add("RATE_REACQUISITION_REQUIRED");
        var references = Bindings.Select(x => x.Reference).ToArray();
        var digest = draft.MainSource is null
            ? CommercialCanonicalV1.Digest("EST-DRAFT-2", new { body, bindings = references })
            : CommercialCanonicalV1.Digest("EST-DRAFT-2", new { body, draft.MainSource, bindings = references });
        Head = new(draft.EstimateId, draft.DraftRevision, draft.ETag, digest,
            new(draft.SchemaVersion, FormulaVersion, FormulaDigest, body.Profile, draft.ProfileRevision),
            gaps.Order(StringComparer.Ordinal).ToArray(),
            body.ProductType is "SERVICE" or "PURCHASE_ONLY" ? "NOT_REQUIRED_FOR_ESTIMATE" : "UNKNOWN",
            gaps.Count == 0 ? "READY_TO_CHECK" : "INCOMPLETE");

        void Include(EstimatePriceBindingRefV2 reference)
        {
            if (!ByBinding.TryGetValue(reference.BindingId, out var binding) || binding.Reference != reference ||
                !visiting.Add(reference.BindingId))
                throw Invalid("EST_BINDING_DEPENDENCY_INVALID");
            if (used.TryAdd(reference.BindingId, binding) && binding.Roles is { } roles)
                foreach (var dependency in roles.Members()) Include(dependency);
            visiting.Remove(reference.BindingId);
        }
    }

    internal static EstimateMaterialCoverageV2? Coverage(EstimateDraftBodyV2 body, EstimateDraftMaterialV2? material)
    {
        if (material is null) return null;
        var coverage = material.PaperRole switch
        {
            null => "IDENTIFIED_MATERIAL",
            "WHOLE_SHEET" => EstimateSheetPriceValuesV2.CoverageBasis,
            _ => "PAPER_LAYER_ONLY"
        };
        return new(body.Profile, body.Paper?.PrimaryModel, material.PaperRole, coverage);
    }

    internal EstimateDraftBindingV2 Resolve(EstimatePriceBindingRefV2? reference, params string[] kinds) =>
        EstimateDraftRulesV2.Resolve(ByBinding, reference, kinds);
}
