using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Plm;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BomProvidedMaterialV1(EngineeringSourceRefV1 Item, string Quantity, UomProfileRefV1 Unit,
    string? Loss, string LossBasis, string InstallationEvidence);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BomMaterialScopeV1(EngineeringSourceRefV1 Rule, EngineeringMappingRefV1 Mapping,
    EngineeringSourceRefV1 BusinessProduct, string WorkOrderBaseCode, string CustomerCode, string ValidFrom,
    string ValidTo, EngineeringOptionV1[] Options);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BomMaterialDecisionV1(Guid OperationId, string Action, EngineeringSourceRefV1 Bom,
    Guid ExpectedEtag, string Reason, Guid? WorkOrderId = null, EngineeringOptionV1[]? Options = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EngineeringSourceRefV1[]? Replaces = null);

public sealed record BomMaterialQuantityV1(EngineeringSourceRefV1 Item, string BindingVersion, string BindingDigest, string ConversionSource,
    UomProfileRefV1 From, UomProfileRefV1 To, UomProfileRefV1 Base, string Dimension,
    string FromNumerator, string FromDenominator, string ToNumerator, string ToDenominator,
    string Quantity, string ConvertedQuantity, string? Loss, string? ConvertedLoss);
public sealed record BomApprovedOccurrenceV1(Guid OccurrenceId, BomMaterialQuantityV1 Required,
    BomMaterialQuantityV1[] EffectiveMaterials);
public sealed record BomMaterialApprovalV1(Guid TenantId, EngineeringSourceRefV1 Bom, Guid OperationId,
    Guid ActorId, string Reason, DateTimeOffset ApprovedAt, BomApprovedOccurrenceV1[] Occurrences, EngineeringSourceRefV1[] Replaces);
public sealed record BomWorkOrderMaterialRefV1(Guid TenantId, Guid WorkOrderId, string WorkOrderNo,
    Guid OperationId, DateTimeOffset FixedAt, EngineeringOptionV1[] Options, BomMaterialApprovalV1 Approval);
