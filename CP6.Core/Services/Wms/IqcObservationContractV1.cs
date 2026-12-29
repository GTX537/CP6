using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Wms;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcRegistrationV1(Guid ReceiptId, Guid PartId, ReturnStockWireSourceV1 Source, string ScopeTag);

public sealed record IqcCandidateV1(GoodsReceiptDiscoveryLeafV1 Source, Guid? TaskId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcAssignmentInputV1(long ExpectedTaskRevision, Guid Assignee, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcTaskActionInputV1(long ExpectedTaskRevision, string Reason);

public sealed record IqcTaskTransitionV1(string State, Guid Actor, Guid? Assignee, string Reason,
    EngineeringSourceRefV1[] Authorities);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcSamplingV1(Guid SlotId, DateTimeOffset TakenAt, EngineeringSourceRefV1 Scan,
    EngineeringSourceRefV1 Location, string? Seal);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcMeasurementInputV1(Guid SlotId, Guid SampleId, long ExpectedSlotRevision, Guid? MeasurementId,
    EngineeringSourceRefV1? Previous, DateTimeOffset ObservedAt, EngineeringSourceRefV1 Method,
    EngineeringSourceRefV1 Equipment, EngineeringSourceRefV1 Scan, EngineeringSourceRefV1[] Conditions,
    string ValueKind, string Value, UomProfileRefV1? Unit, EngineeringSourceRefV1? Conversion, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcMeasurementBatchV1(IqcMeasurementInputV1[] Items);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcReviewInputV1(Guid SlotId, EngineeringSourceRefV1 Measurement, string Disposition, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcSubmitInputV1(string ObservationSnapshotRef);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcEpisodeInputV1(Guid SlotId, string ObservationSnapshotRef, EngineeringSourceRefV1 Approval);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcRulingInputV1(Guid EpisodeId, string ObservationSnapshotRef, EngineeringSourceRefV1 Approval,
    EngineeringSourceRefV1? InvalidityProof);

public sealed record IqcTaskReceiptV1(Guid RequestKey, string Action, string State, Guid ReceiptId, Guid PartId,
    Guid? TaskId, long Revision, string? ObservationSnapshotRef,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcObservationSnapshotV1? Submission = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcDispositionReceiptV1? Disposition = null);

public sealed record IqcSampleV1(Guid Id, string MemberId, string Point, Guid Collector, DateTimeOffset TakenAt,
    EngineeringSourceRefV1 MemberEvidence, EngineeringSourceRefV1 Scan, EngineeringSourceRefV1 Location, string? Seal);

public sealed record IqcMeasurementV1(EngineeringSourceRefV1 Reference, Guid SlotId, long Revision, Guid Author,
    IqcMeasurementInputV1 Original, string Evaluation, string? NormalizedValue, UomProfileRefV1? NormalizedUnit,
    EngineeringSourceRefV1? Previous, EngineeringSourceRefV1 Qualification, string BasisDigest);

public sealed record IqcMeasurementReviewV1(Guid Id, Guid Reviewer, EngineeringSourceRefV1 Measurement, string Disposition,
    string Reason, EngineeringSourceRefV1 Qualification);

public sealed record IqcRetestRuleV1(EngineeringSourceRefV1 Reference, string Kind, int Observations, int MaxEpisodes);

public sealed record IqcApprovedPointV1(string MemberId, string Point, QualityRangeV1 CanonicalRange, EngineeringSourceRefV1 Evidence);

public sealed record IqcRequirementProgramV1(string RequirementId, EngineeringSourceRefV1 Method, EngineeringSourceRefV1 Standard,
    string[] Points, int Replicates, string ValueKind, UomProfileRefV1? Unit, string? Lower, bool LowerInclusive,
    string? Upper, bool UpperInclusive, string[] ObservationCodes, string[] AcceptCodes, IqcRetestRuleV1? Retest,
    EngineeringSourceRefV1? PointTemplate = null, IqcApprovedPointV1[]? ApprovedPoints = null);

public sealed record IqcObservationProgramV1(EngineeringSourceRefV1 Reference, QualityPolicyRefV1 Plan,
    IqcRequirementProgramV1[] Requirements);

public sealed record IqcSlotV1(Guid Id, string MemberId, EngineeringSourceRefV1 MemberEvidence, string RequirementId,
    string Point, Guid? EpisodeId, int Replicate, QualityRangeV1? MemberRange = null);

public sealed record IqcEpisodeV1(Guid Id, Guid BaseSlotId, Guid Author, string InputDigest, EngineeringSourceRefV1 Approval,
    IqcRetestRuleV1 Rule, EngineeringSourceRefV1 OriginalHead, Guid[] SlotIds);

public sealed record IqcRulingV1(Guid EpisodeId, Guid Reviewer, string InputDigest, EngineeringSourceRefV1 Approval,
    string Outcome, EngineeringSourceRefV1[] ConsideredMeasurements, Guid[] Reviews, EngineeringSourceRefV1? InvalidityProof);

// 复测失败不混入基础槽的版本链。按原任务、组和子槽追溯，后继周期不能改写其复核状态。
public sealed record IqcRetestFailureV1(Guid TaskId, Guid EpisodeId, Guid SlotId, EngineeringSourceRefV1 Measurement,
    Guid? Review, string ReviewDisposition);

public sealed record IqcSlotEntryV1(IqcSlotV1 Slot, IqcSampleV1? Sample, long HeadRevision, IqcMeasurementV1? Head,
    IqcMeasurementV1[] History, IqcMeasurementReviewV1[] Reviews, IqcMeasurementReviewV1? CurrentReview,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcRetestFailureV1[]? RetestFailures = null);

public sealed record IqcObservationSnapshotV1(Guid TaskId, long Revision, int TotalSlots, int VerifiedSlots,
    string State, IqcSlotEntryV1[] SlotEntries, IqcEpisodeV1[] Episodes, IqcRulingV1[] Rulings,
    EngineeringSourceRefV1[] MeasurementRefs, string ObligationDigest, string Digest);

public sealed record IqcTaskViewV1(Guid Id, Guid ReceiptId, Guid PartId, ReturnStockWireSourceV1 Source, string Site,
    string Quantity, ReturnStockCodeV1 Unit, Guid StockOperation, Guid StockRoot, string Etag,
    IqcObservationProgramV1 Program, QualityTaskContextV1 PolicyContext, IqcObservationSnapshotV1 Snapshot,
    IqcObservationSnapshotV1? Submission, long Revision, string ExecutionState, Guid? Assignee,
    IqcTaskTransitionV1[] Transitions);

// 业务请求只带准确引用。具名专业 Owner 负责将原件锁定在本次同连接事务内。
internal interface IIqcProfessionalSourceV1
{
    Task<IqcProgramCutV1?> HoldProgramAsync(CP6Context db, Guid actor, Guid environment,
        QualityTechnicalBindingV1 binding, QualityPolicyResolutionV1 policy, CancellationToken ct);
    Task<IqcProfessionalCutV1?> HoldActionAsync(CP6Context db, Guid actor, Guid environment,
        IqcProfessionalRequestV1 request, CancellationToken ct);
    Task<bool> CanReadAsync(CP6Context db, Guid actor, Guid environment, EngineeringSourceRefV1[] references,
        CancellationToken ct);
}

internal sealed record IqcProgramCutV1(Guid Tenant, Guid Environment, Guid Actor, IDbContextTransaction Transaction,
    IqcObservationProgramV1 Program);

internal sealed record IqcProfessionalRequestV1(string Action, Guid Task, ReturnStockWireSourceV1 Source,
    EngineeringSourceRefV1 Program, EngineeringSourceRefV1? Method, DateTimeOffset? OccurredAt,
    EngineeringSourceRefV1[] Evidence, EngineeringSourceRefV1? Approval, string InputDigest, Guid? QualificationSubject = null);

internal sealed record IqcProfessionalCutV1(Guid Tenant, Guid Environment, Guid Actor, IDbContextTransaction Transaction,
    string InputDigest, EngineeringSourceRefV1 Authority, Guid? ContentAuthor, Guid? ContentApprover,
    bool EvaluationUsable, string? NormalizedValue, UomProfileRefV1? NormalizedUnit,
    string? WithdrawalState = null);

internal sealed record IqcFrozenTaskV1(Guid Id, Guid Actor, Guid Receipt, Guid Part, Guid Environment,
    ReturnStockWireSourceV1 Source, string Site, string Quantity, ReturnStockCodeV1 Unit, string ScopeTag,
    Guid StockOperation, Guid StockRoot, FulfilmentRefV1 InboundRequest, QualityTaskContextV1 Context,
    QualityPolicyResolutionV1 Policy, IqcObservationProgramV1 Program, IqcSlotV1[] BaseSlots,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcCycleV1? Cycle = null);

internal sealed record IqcObservationEventV1(IqcSampleV1? Sample = null, IqcMeasurementV1? Measurement = null,
    IqcMeasurementReviewV1? Review = null, IqcEpisodeV1? Episode = null, IqcSlotV1[]? Slots = null,
    IqcRulingV1? Ruling = null, IqcObservationSnapshotV1? Submission = null, IqcMeasurementV1[]? MeasurementBatch = null,
    IqcTaskTransitionV1? Transition = null);
