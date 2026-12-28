using System.Text.Json.Serialization;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcRetestTargetV1(string SlotId, EngineeringSourceRefV1 Failure, EngineeringSourceRefV1 Basis);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcProposeV1(Guid OperationId, long ExpectedRevision, string TaskDigest, string Reason,
    IpqcRetestTargetV1[] Targets);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcActivateV1(Guid OperationId, long ExpectedRevision, string TaskDigest,
    EngineeringSourceRefV1 Packet, Guid DecisionId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcRuleV1(Guid OperationId, long ExpectedRevision, string TaskDigest,
    EngineeringSourceRefV1 Episode, string Reason, string[] SlotIds);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcResultItemV1(string SlotId, EngineeringSourceRefV1 Observation);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcFreezeV1(Guid OperationId, long ExpectedRevision, string TaskDigest,
    IpqcResultItemV1[] Slots, EngineeringSourceRefV1[] Failures, EngineeringSourceRefV1[] Corrections,
    EngineeringSourceRefV1[] Episodes, EngineeringSourceRefV1[] Rulings);

// 送审内容包含准确的失败、原采集依据、职责分离名单和拟开位置。提交号及审批运行时原字节另存。
public sealed record IpqcPacketDataV1(Guid TenantId, Guid EnvironmentId, string Mode, Guid RootId,
    Guid TaskId, string TaskDigest, long TaskRevision, string PlanId, EngineeringSourceRefV1 Policy,
    Guid Id, Guid Proposer, string Permission, string Reason, IpqcRetestTargetV1[] Targets,
    Guid[] Inspectors, IpqcSlotV1[] Slots, DateTimeOffset CreatedAt);
public sealed record IpqcPacketV1(EngineeringSourceRefV1 Reference, IpqcPacketDataV1 Data,
    Guid SubmissionId, byte[] Submission);
public sealed record IpqcApprovalEvidenceV1(EngineeringSourceRefV1 Decision, Guid StreamId, Guid InstanceId,
    Guid Approver, EngineeringSourceRefV1 Packet, EngineeringSourceRefV1 Authority, string EvidenceDigest,
    DateTimeOffset DecidedAt);
public sealed record IpqcEpisodeV1(EngineeringSourceRefV1 Reference, IpqcPacketV1 Packet, IpqcApprovalEvidenceV1 Approval,
    IpqcSlotV1[] Slots);
public sealed record IpqcRulingV1(EngineeringSourceRefV1 Reference, EngineeringSourceRefV1 Episode,
    IpqcApprovalEvidenceV1 Approval, string Reason, string[] SlotIds);
public sealed record IpqcResultSlotV1(IpqcSlotV1 Slot, IpqcObservationV1 Current, IpqcReviewRecordV1 Review, string Outcome);
public sealed record IpqcRequirementOutcomeV1(string RequirementId, string[] SlotIds, string Outcome);
public sealed record IpqcResultSetV1(EngineeringSourceRefV1 Reference, long TaskRevision, IpqcPopulationV1 Population,
    IpqcResultSlotV1[] Slots, IpqcRequirementOutcomeV1[] Requirements, IpqcObservationV1[] Failures,
    IpqcObservationV1[] Corrections, IpqcObservationV1[] History, IpqcEpisodeV1[] Episodes, IpqcRulingV1[] Rulings);
