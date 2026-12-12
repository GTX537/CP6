using System.Text.Json.Serialization;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateCalculateV2(long ExpectedDraftRevision, string ExpectedInputDigest, string FormulaVersion,
    string ExpectedFormulaDigest, string Reason);

public sealed record EstimateCalculationModelV2(string SchemaVersion, string FormulaVersion, string FormulaDigest,
    string Profile, string ProfileRevision);

public sealed record EstimateCalculationHeadV2(Guid EstimateId, long DraftRevision, string ETag, string InputDigest,
    EstimateCalculationModelV2 Model, string[] IncompleteReasons, string EngineeringReadiness, string CalculationReadiness)
{
    public string QuoteReadiness => "OWNER_REQUIRED";
}

public sealed record EstimateCalculationRunRefV2(Guid RunId, long RunNo, string InputDigest, string ResultDigest);

public sealed record EstimateCalculationGuardV2(EstimatePriceBindingRefV2? Binding, EstimatePriceSourceRefV2 Source,
    string Role, string ControlVersion, EstimateMaterialCoverageV2? MaterialCoverage, string EvidenceDigest);

public sealed record EstimateCalculationLineV2(Guid LineId, string BasisKey, string Kind, string Label,
    Guid? MaterialId, Guid? ProcessId, string? OccurrenceId, string Mode, string MeasureUnit, string Dimension,
    string UsageOrigin, string UsageQuantity, string RateAmount, string Cost, EstimatePriceBindingRefV2 RateBinding,
    EstimatePriceBindingRefV2? UsageBinding, EstimatePriceBindingRefV2? FactorBinding, string? ZeroReason,
    string? UsageReason, EstimateMaterialCoverageV2? MaterialCoverage);

public sealed record EstimateCalculationTierV2(int Slot, string Quantity, string? Area, EstimateCalculationLineV2[] Lines,
    string TotalCost, string UnitCost, string? SuggestedPrice, string? ProposedPrice, string? ProposedAmount,
    string? MarkupPercent, string? GrossMarginPercent);

public sealed record EstimateCalculationExclusionV2(Guid Id, string Kind, string Label, string Reason);

public sealed record EstimateCalculationAssumptionV2(EstimatePriceBindingRefV2 Binding, string Kind, string Value,
    string Reason, string? ZeroReason);

public sealed record EstimateCalculationResultV2(EstimateCalculationModelV2 Model, string Currency, string OutputUnit,
    string BasisQuality, string CostScope, EstimateCalculationExclusionV2[] Exclusions,
    EstimatePriceBindingRefV2[] AssumptionBindings, EstimateCalculationAssumptionV2[] Assumptions, Guid[] DeclaredMaterialIdentityIds,
    EstimateCalculationTierV2[] Tiers, string EngineeringReadiness, string CalculationReadiness)
{
    public string SchemaVersion => "EST-RESULT/2";
    public bool IsCompleteManufacturingBomCost => false;
    public bool IsActualManufacturingCost => false;
    public bool IsApprovedPrice => false;
    public string QuoteReadiness => "OWNER_REQUIRED";
}

public sealed record EstimateCalculationRunV2(EstimateCalculationRunRefV2 Reference, Guid EstimateId, long DraftRevision,
    EstimateDraftBodyV2 Input, EstimateDraftBindingV2[] Bindings, EstimateDraftMainLinkV2? MainSource,
    string CommittedSourceCut, EstimateCalculationGuardV2[] Guards, EstimateCalculationResultV2 Result,
    DateTimeOffset CreatedAt, Guid CreatedBy)
{
    public string SchemaVersion => "EST-RUN/2";
    public string FormulaVersion => Result.Model.FormulaVersion;
    public string FormulaDigest => Result.Model.FormulaDigest;
    public string State => "SUCCEEDED";
}

public sealed record EstimateCalculationReceiptV2(Guid CommandKey, Guid EstimateId, long DraftRevision, string ETag,
    EstimateCalculationRunRefV2 Reference, string FormulaDigest, string State = "COMMITTED");
