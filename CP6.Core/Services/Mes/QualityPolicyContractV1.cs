using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using CP6.Core.EFDbContext;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityPolicyRefV1(Guid Id, int Version, long Revision, string Digest);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityRangeV1(string From, string To);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityDomainV1(EngineeringSourceRefV1 Domain, QualityRangeV1[] Ranges);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityPolicyScopeV1(EngineeringProductRefV1 Product, EngineeringSourceRefV1 Site,
    string Stage, string SourceKind, string Purpose, UomProfileRefV1 PopulationUnit,
    string Minimum, string? Maximum, DateTimeOffset From, DateTimeOffset Until,
    EngineeringSourceRefV1? Supplier, EngineeringSourceRefV1? SupplierNotApplicable,
    EngineeringSourceRefV1? Configuration, Guid? Operation, QualityDomainV1[]? Domains);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityTechnicalBindingV1(QualityPolicyScopeV1 Scope, EngineeringSourceRefV1 Specification,
    EngineeringSourceRefV1 SpecificationControl, EngineeringSourceRefV1? Baseline, EngineeringSourceRefV1? TechnicalNa,
    Guid? DispatchId, ReleaseUseRef? UseAuthorization, EngineeringSourceRefV1? TechnicalNaControl = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityCountBandV1(long MinimumPopulation, long MaximumPopulation, long SampleCount,
    long AcceptanceNumber, long RejectionNumber);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityCharacteristicV1(string RequirementId, string Kind, EngineeringSourceRefV1 StandardDocument,
    string Selection, QualityCountBandV1[] Bands, EngineeringSourceRefV1? PointTemplate,
    EngineeringSourceRefV1? SamplingTable = null, EngineeringSourceRefV1? Homogeneity = null,
    EngineeringSourceRefV1? Method = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityGroundDecisionV1(string RequirementId, string Disposition, EngineeringSourceRefV1 Basis,
    EngineeringSourceRefV1? WaiverAuthority);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityPolicyInputV1(string Name, string Mode, QualityTechnicalBindingV1[] Bindings,
    EngineeringSourceRefV1? ProfessionalTerms, QualityCharacteristicV1[]? Characteristics,
    QualityGroundDecisionV1[]? Decisions, QualityPolicyRefV1? Plan, QualityPolicyRefV1? Ground);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityPolicyExpectedV1(long Draft, long Control, long Catalog);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityPolicyCommandV1(Guid OperationId, Guid ObjectId, int Version, string Kind, string Action,
    QualityPolicyExpectedV1 Expected, QualityPolicyRefV1? Previous, Guid? ReviewPacketId, QualityPolicyInputV1? Input, string Reason);

public sealed record QualityReviewPacketDataV1(Guid Id, Guid Author, Guid SubmittedBy, string InputDigest, long DraftRevision);
public sealed record QualityPolicyApprovalV1(Guid Id, Guid Actor, string PermissionVersion, Guid? PacketId,
    string InputDigest, DateTimeOffset At);
public sealed record QualityPolicySnapshotV1(Guid Id, int Version, long Revision, string Kind, string State,
    long Draft, long Control, long Catalog, Guid Creator, Guid Author, QualityPolicyInputV1 Input,
    QualityPolicyRefV1? Previous, QualityReviewPacketDataV1? Packet, QualityPolicyApprovalV1? Approval,
    Guid OperationId, Guid Actor, string Reason, DateTimeOffset RecordedAt,Guid TenantId,Guid EnvironmentId,string EvidenceMode);
public sealed record QualityPolicyViewV1(QualityPolicyRefV1 Reference, QualityPolicySnapshotV1 Original,
    QualityPolicyExpectedV1 Expected);
public sealed record QualityPolicyReceiptV1(Guid OperationId, string Action, QualityPolicyRefV1 Reference,
    string State, long Draft, long Control, long Catalog);
public sealed record QualityPolicyResolutionV1(string Mode, string? Reason, long Catalog, QualityPolicyRefV1? Policy,
    QualityPolicyRefV1? Plan, QualityPolicyRefV1? Ground, QualityCharacteristicV1[] Instructions,
    QualitySamplingInstructionV1[]? Sampling = null);
public sealed record QualityMemberV1(string MemberId, QualityRangeV1 Range, EngineeringSourceRefV1 Evidence);
public sealed record QualityMembershipV1(long CompleteCount,string MemberSetDigest);
public sealed record QualitySamplingInstructionV1(string RequirementId, string Kind, long? RequiredCount,
    string? Seed, QualityMemberV1[] Members, EngineeringSourceRefV1? PointTemplate, bool MeasuredFactsPresent = false,
    bool DecisionPresent = false,EngineeringSourceRefV1? MemberSet = null,long? CompletePopulationCount = null,
    string[]? RankHashes = null);

// 原件由签发方提交。业务请求只携带准确引用，质量 Owner 不提供签发或补录接口。
public sealed record QualitySourceOriginalV1(EngineeringProductRefV1 Product, EngineeringSourceRefV1 Site,
    string Stage, string SourceKind, string Purpose, DateTimeOffset From, DateTimeOffset Until,
    EngineeringSourceRefV1[] OriginalRecords, EngineeringSourceRefV1 Reason, EngineeringSourceRefV1 ScopeAuthority,
    string? BudgetKind, QualityCharacteristicV1[]? Characteristics, QualityGroundDecisionV1[]? Decisions,
    QualityPolicyScopeV1? AuthorizedScope = null);
public sealed record QualityTechnicalNaReadV1(string AuthorityOwner,Guid TenantId,Guid EnvironmentId,string Mode,
    EngineeringSourceRefV1 Reference,EngineeringSourceRefV1 CurrentControl,bool Available,QualitySourceOriginalV1 Original);

// MASTER／ENG 注册自己的原件读取者。签发、撤回及当前头由同一签发方维护，质量域只持有外层事务内的读取能力。
public interface IQualityTechnicalNaSourceV1
{
    string AuthorityOwner { get; }
    Task<QualityTechnicalNaReadV1?> ReadAuthorizedAsync(CP6Context transaction,Guid reader,Guid environment,string evidenceMode,
        EngineeringSourceRefV1 reference,bool holdCurrent,CancellationToken ct);
}
public sealed record QualityInspectionSourceV1(EngineeringMappingRefV1 Mapping, QualityTechnicalBindingV1 Binding,
    string WorkOrderNo, string? ProcessCd, int InspectionType, DateTimeOffset OccurredAt, string PopulationQuantity,
    EngineeringSourceRefV1 Domain, QualityRangeV1[] Ranges, string UnitKind, EngineeringSourceRefV1 MemberSet,
    QualityMemberV1[] Members, EngineeringSourceRefV1? Lot, bool? RequiresReleaseUse = null,QualityMembershipV1? Membership = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QualityEffectMappingV1? EffectMapping = null);
public sealed record QualityPopulationV1(QualityTechnicalBindingV1 Binding,DateTimeOffset OccurredAt,string PopulationQuantity,
    EngineeringSourceRefV1 Domain,QualityRangeV1[] Ranges,string UnitKind,EngineeringSourceRefV1 MemberSet,
    QualityMemberV1[] Members,EngineeringSourceRefV1? Lot,bool? RequiresReleaseUse = null,QualityMembershipV1? Membership = null);
public sealed record QualityPolicySourceCutV1(Guid TenantId,Guid EnvironmentId,string Mode,EngineeringSourceRefV1 Source,
    EngineeringSourceRefV1 Control,QualityPopulationV1 Population);
public interface IQualityPolicyPopulationSourceV1
{
    string SourceOwner { get; }
    Task<QualityPolicySourceCutV1?> ReadAuthorizedCurrentAsync(CP6Context transaction,Guid reader,Guid environmentId,string mode,
        EngineeringSourceRefV1 source,CancellationToken ct);
}

// 独立证据由签发方按自身普通历史读门解析。部署注册的读者在调用方事务内核对当前主体和准确原件。
public interface IQualityPolicyEvidenceSourceV1
{
    string SourceOwner { get; }
    Task<bool> CanReadOriginalAsync(CP6Context transaction, Guid actor, Guid environment, string mode,
        EngineeringSourceRefV1 reference, CancellationToken ct);
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityPolicyInspectionCommandV1(Guid OperationId, string? InspectionNo, long ExpectedSource,
    long ExpectedCatalog, QualityPolicyRefV1 Policy, CP6.Entity.DTOs.Mes.QualityInspectionDto Inspection);
public sealed record QualityPolicyInspectionReceiptV1(Guid OperationId, string InspectionNo, Guid WorkOrderId,
    long SourceRevision, QualityPolicyResolutionV1 Resolution,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QualityTaskContextV1? TaskContext = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SubmittedContext = null);
public sealed record QualityPolicyInspectionPreviewV1(Guid WorkOrderId, long SourceRevision, QualityPolicyResolutionV1 Resolution,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QualityTaskContextV1? TaskContext = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContextStamp => TaskContext == null ? null : QualityPolicyRules.Digest(TaskContext);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QualityMappedInspectionCommandV1(QualityPolicyInspectionCommandV1 Entry, string ExpectedTaskContext);
