using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftCreateV2(string LegalEntityKey, string BaseCd, EstimateDraftBodyV2 Body);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftBodyV2(string Title, string Profile, string ProductType, DateOnly BasisDate,
    EstimateDraftPaperV2? Paper, EstimatePriceBindingRefV2? Customer, EstimatePriceBindingRefV2? Product,
    EstimatePriceBindingRefV2? Currency, EstimatePriceBindingRefV2? OutputUnit,
    string MaterialDisposition, string? NoMaterialReason, EstimateDraftMaterialV2[] Materials,
    EstimateDraftProcessV2[] Processes, EstimateDraftCostLineV2[] CostLines, string[] Quantities, EstimateDraftPricePlanV2 PricePlan);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftPaperV2(string PrimaryModel, EstimatePaperCompositionV2? Composition,
    string? SheetWidth, string? SheetLength);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftMaterialV2(Guid MaterialId, EstimatePriceMaterialIdentityV2 Identity,
    string CostDisposition, string? NoCostReason, string PositionRequirement, EstimatePricePositionV2? Position,
    string? PositionReason, string? PaperRole);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftProcessV2(Guid ProcessId, int DisplaySequence, string Label,
    EstimatePriceBindingRefV2? RoutingStep, string CostDisposition, string? NoCostReason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftCostLineV2(Guid LineId, string BasisKey, string Kind, string Label, Guid? MaterialId,
    Guid? ProcessId, string Mode, string? GrossUsage, string? UsageReason, EstimatePriceBindingRefV2 MeasureUnit,
    EstimatePriceBindingRefV2? Usage, EstimatePriceBindingRefV2? Rate, EstimatePriceBindingRefV2? Factor);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftPricePlanV2(string Kind, string? Value, string? Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EstimateDraftManualPriceV2[]? ManualPrices = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftManualPriceV2(int Slot, string UnitPrice, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateSourceQueryV2(string Kind, Guid? Id, string? Version, EstimatePriceLookupV2? PaperPrice,
    Guid? FinanceContext, EstimateDraftDependenciesV2? Roles, string? EvidenceDigest = null,
    EngineeringMappingRefV1? Mapping = null, Guid? OccurrenceId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftDependenciesV2(EstimatePriceBindingRefV2? Currency, EstimatePriceBindingRefV2? MeasureUnit,
    EstimatePriceBindingRefV2? OutputUnit, EstimatePriceBindingRefV2? Material, EstimatePriceBindingRefV2? Usage,
    EstimatePriceBindingRefV2? Engineering)
{
    internal IEnumerable<EstimatePriceBindingRefV2> Members() =>
        new[] { Currency, MeasureUnit, OutputUnit, Material, Usage, Engineering }.OfType<EstimatePriceBindingRefV2>().Distinct();
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateSourceSelectionV2(string Context, Guid CandidateId, string? OptionKey,
    EstimatePriceBindingRefV2? MainCustomer = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftAssumptionV2(string Kind, string Value, string Reason, string? ZeroReason,
    EstimateDraftDependenciesV2? Roles,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? MaterialId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EstimateMaterialCoverageV2? MaterialCoverage = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftCopyV2(long? DraftRevision, EstimateSealedVersionRefV2? Version, string TargetBaseCd,
    string? MainContext, Guid? MainCandidateId, string? OptionKey);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateSealedVersionRefV2(long VersionNo, string Digest);

public sealed record EstimateSourceLookupResultV2(Guid EstimateId, long DraftRevision, DateTimeOffset ExpiresAt,
    string State, string Context, EstimateSourceCandidateV2 Candidate);

public sealed record EstimateSourceCandidateV2(Guid CandidateId, string Kind, EstimatePriceSourceRefV2 Reference,
    JsonElement Value, EstimatePaperCoverageEvidenceV2? PaperCoverageEvidence, string? OwnerWatermark = null);

public sealed record EstimateDraftBindingV2(EstimatePriceBindingRefV2 Reference, string Kind, string Knowledge,
    EstimatePriceSourceRefV2? Source, JsonElement Value, EstimateDraftDependenciesV2? Roles,
    EstimatePaperCoverageEvidenceV2? PaperCoverageEvidence, string SelectorDigest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EstimateMaterialCoverageV2? MaterialCoverage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OwnerWatermark = null);

public sealed record EstimateDraftMainLinkV2(string Owner, string RootKey, string OptionKey, EstimatePriceSourceRefV2 Reference,
    CommercialSourceHandoffV1 SourceHandoff, BusinessPartnerIdentityRefV1? Customer, EstimateDraftMainMappingV2? Mapping = null);

public sealed record EstimateDraftMainMappingV2(Guid AccountId, string LegalEntityKey, Guid BpId, string MappingRevision,
    string State, string SemanticHash);

public sealed record EstimateDraftParentV2(Guid EstimateId, long? DraftRevision, EstimateSealedVersionRefV2? Version);

public sealed record EstimateFullDraftV2(Guid EstimateId, long DraftRevision, string LegalEntityKey, string BaseCd,
    EstimateDraftBodyV2 Body, EstimateDraftBindingV2[] Bindings, EstimateDraftMainLinkV2? MainSource,
    EstimateDraftParentV2? Parent, string[] IncompleteReasons)
{
    public string ETag => $"\"EST-DRAFT:{EstimateId:D}:{DraftRevision}\"";
    public string SchemaVersion => "EST-GENERAL/2";
    public string ProfileRevision => "1";
}

public sealed record EstimateDraftReceiptV2(Guid CommandKey, string Action, Guid EstimateId, long DraftRevision,
    string ETag, string State);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EstimateDraftListQueryV2(string LegalEntityKey, string BaseCd, Guid? After);

public sealed record EstimateDraftListItemV2(Guid EstimateId, long DraftRevision, string Title, string Profile);

public sealed record EstimateDraftListV2(EstimateDraftListItemV2[] Items, Guid? Next);
