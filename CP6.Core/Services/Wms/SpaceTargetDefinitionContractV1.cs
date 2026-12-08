using System.Text.Json.Serialization;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Wms;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SpaceTargetCreationV1(string Code, int Level, [property: JsonRequired] Guid? ParentLocationId, Guid? DepartmentId)
{
    public Guid? ParentSourceLocationId { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SpaceTargetMappingV1(Guid SourceLocationId, Guid BinId, string Mode,
    Guid? OperationalLocationId, SpaceTargetCreationV1? PlannedCreation);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SpaceTargetPublishV1(Guid OperationId, [property: JsonRequired] EngineeringSourceRefV1? ExpectedDefinition,
    Guid[] MemberIds, SpaceTargetMappingV1[] Mappings);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SpaceTargetPrecheckCommandV1(Guid OperationId, EngineeringSourceRefV1 Definition,
    string Action, Guid[] MemberIds);

public sealed record SpaceTargetDefinitionV1(Guid WarehouseId, Guid SiteId, Guid TargetId, EngineeringSourceRefV1 Definition,
    EngineeringSourceRefV1 Site, EngineeringSourceRefV1? Predecessor, Guid[] MemberIds, SpaceTargetMappingV1[] Mappings)
{
    public string SourceContract => "SPACE.LOCATION";
    public bool AdmissionGrant => false;
}

public sealed record SpaceTargetNativePredecessorV1(string LocationEtag, string? BusinessRevision,
    string? ControlRevision, string? LocalControlRevision, bool IsBlocked, bool IsPickable, bool InitializationQuarantined);

public sealed record SpaceTargetMemberEvidenceV1(Guid SourceLocationId, Guid BinId, Guid OperationalLocationId,
    string Mode, string SourceNativeEtag, string SourcePublishRevision, int SourceStatus,
    string? BinNativeEtag, string? BinVersion, bool? BinActive,
    SpaceTargetNativePredecessorV1? OperationalPredecessor, string? InitializationCapability,
    EngineeringSourceRefV1? HierarchyPolicy, string? HierarchyRevision, SpaceTargetCreationV1? PlannedCreation)
{
    public EngineeringSourceRefV1? MappingDecision { get; init; }
    public string? ExistingParentEtag { get; init; }
}

public sealed record SpaceTargetPrecheckV1(Guid OperationId, Guid WarehouseId, Guid TargetId,
    EngineeringSourceRefV1 Definition, string Action, string State, string? CutDigest,
    SpaceTargetMemberEvidenceV1[] Members)
{
    public bool AdmissionGrant => false;
}

public sealed record SpaceTargetOperationV1(Guid OperationId, SpaceTargetDefinitionV1? Definition, SpaceTargetPrecheckV1? Precheck);
