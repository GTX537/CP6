using System.Text.Json.Serialization;

namespace CP6.Core.Services.Plm;

// 原 Owner 回执只由服务产生；外部重投仅接受其准确引用，不接受浏览器声明的证据内容。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ToolAssociationRedeliveryV1(Guid OperationId, Guid DeliveryId, ToolAssociationDecisionRefV1 Receipt);

internal sealed record ToolAssociationRoundV1(Guid TenantId, Guid ProposalId, string SubjectDigest,
    Guid RoundId, string ControlRevision, string Generation, string[] RequiredRoles,
    ToolAssociationSubjectV1 Subject, Guid ActorId, ToolAssociationAuthorityV1[] Authorities, DateTimeOffset StartedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ToolAssociationNativeEvidenceV1(Guid TenantId, Guid ProposalId, string SubjectDigest,
    Guid RoundId, string ControlRevision, string Generation, string QueryDigest, string Role, string Owner,
    string ContractId, string SchemaRevision, string SchemaDigest, string OwnerAdoptionRef,
    ToolAssociationDecisionRefV1 NativeReceipt, byte[] NativeBody, Guid ActorId, string Decision);

public sealed record ToolAssociationInboxReceiptV1(Guid Id, Guid DeliveryId, Guid ProposalId, Guid RoundId,
    ToolAssociationDecisionRefV1 NativeReceipt, string BodyDigest, string Outcome, Guid? DuplicateOf, DateTimeOffset ReceivedAt);

internal sealed record ToolAssociationApplicationInputV1(Guid TenantId, Guid ProposalId, string SubjectDigest,
    Guid RoundId, string ControlRevision, string Generation,
    ToolAssociationDecisionRefV1 Engineering, ToolAssociationDecisionRefV1 Physical);

public sealed record ToolAssociationApplicationV1(Guid Id, Guid ProposalId, Guid RoundId, string ControlRevision,
    string Generation, string BodyDigest, string ProjectionRevision, string ProjectionDigest,
    ToolAssociationDecisionRefV1 Engineering, ToolAssociationDecisionRefV1 Physical,
    bool RoundApplied, DateTimeOffset AppliedAt);

public sealed record ToolAssociationEvidenceHistoryV1(ToolAssociationInboxReceiptV1[] Items, int Page,
    ToolAssociationApplicationV1? Application, Guid[] HistoricalReceiptIds);
