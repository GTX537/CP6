using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Plm;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubstitutionMaterialV1(EngineeringSourceRefV1 Item, UomProfileRefV1 Unit);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubstitutionDemandV1(EngineeringSourceRefV1 Bom, Guid OccurrenceId, SubstitutionMaterialV1 Material);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubstitutionScopeV1(EngineeringSourceRefV1 Site, BusinessPartnerIdentityRefV1 Customer,
    EngineeringOptionV1[] Options, string Activity, string ValidFrom, string ValidTo,
    [property: JsonRequired] bool RequiresSequence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubstitutionRuleV1(Guid Id, SubstitutionDemandV1 Required, SubstitutionMaterialV1[] Provided,
    SubstitutionScopeV1 Scope, string Disposition, string Rounding, EngineeringSourceRefV1 BasisBom, Guid BasisApproval);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubstitutionPublicationV1(Guid OperationId, EngineeringSourceRefV1 Configuration,
    string ExpectedTag, SubstitutionRuleV1[] Rules, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubstitutionSupplyV1(SubstitutionMaterialV1 Material, string Quantity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubstitutionChoiceV1(EngineeringSourceRefV1 Catalogue, Guid RuleId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubstitutionCloseV1(EngineeringSourceRefV1 Configuration);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubstitutionResolveV1(Guid OperationId, EngineeringSourceRefV1 Configuration, SubstitutionDemandV1 Required,
    EngineeringSourceRefV1 Site, BusinessPartnerIdentityRefV1 Customer, EngineeringOptionV1[] Options, string Activity,
    string At, string RequiredQuantity, SubstitutionSupplyV1[]? Available, SubstitutionChoiceV1? Choice = null);

public sealed record SubstitutionCatalogueV1(EngineeringSourceRefV1 Reference, string Tag, EngineeringSourceRefV1 Configuration,
    SubstitutionRuleV1[] Rules, Guid PublishedBy, string Reason, string PublishedAt);

public sealed record SubstitutionConsumptionV1(SubstitutionMaterialV1 Material, string PerUnitNumerator, string PerUnitDenominator,
    string LossPerUnitNumerator, string LossPerUnitDenominator, string Quantity, string Rounding,
    UomProfileRefV1 TargetUnit, string TargetQuantity, UomProfileRefV1 BaseUnit,
    string FromNumerator, string FromDenominator, string ToNumerator, string ToDenominator);

public sealed record SubstitutionCandidateV1(Guid RuleId, EngineeringSourceRefV1 BasisBom, Guid BasisApproval,
    string Disposition, string Reason, SubstitutionConsumptionV1[] Consumption);

public sealed record SubstitutionResolutionV1(string Status, string Reason, EngineeringSourceRefV1? Catalogue,
    Guid? SelectedRuleId, SubstitutionCandidateV1[] Candidates, EngineeringSourceRefV1[] Dependencies,
    string[] FurtherChecks);

public sealed record SubstitutionReceiptV1(Guid OperationId, string Kind, EngineeringSourceRefV1 Configuration,
    EngineeringSourceRefV1? Catalogue, SubstitutionResolutionV1? Resolution);

public sealed record SubstitutionOperationV1(Guid OperationId, string State, SubstitutionReceiptV1? Result = null);
