using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using Npgsql;

namespace CP6.Core.Services.Erp;

// I08 只按可信主体和证据编号定位，不能拿报价方期望的答复充当客户证据。
// hold 时在原生事务内保护原件、代表权与代次至提交。复读只核已持门，不补锁、不访问网络。
public interface IQuoteCustomerEvidenceV1
{
    Task<QuoteEvidenceObservationV1?> ReadAsync(CP6Context context, NpgsqlTransaction transaction,
        QuoteEvidenceLookupV1 request, bool hold, CancellationToken ct);
}

public sealed record QuoteEvidenceLookupV1(Guid Tenant, Guid EnvironmentId, Guid Actor, Guid QuoteId, long VersionNo, Guid EvidenceId);
public sealed record QuoteEvidenceObservationV1(QuoteCustomerEvidenceV1 Evidence, bool Authorized, bool HeldUntilCommit,
    DateTimeOffset ExpiresAt, string AuthorityVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteEvidenceBasisV1(string Legal, Guid Customer, QuotePublicDocumentV1 Document, string CommercialContentDigest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteCustomerEvidenceV1(QuoteRefV1 Reference, QuoteEvidenceBasisV1 Basis, Guid CustomerActor,
    string Action, string Coverage, [property: JsonRequired] bool Amended, DateTimeOffset OccurredAt, DateTimeOffset ReceivedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteEvidenceQueryV1(long VersionNo, Guid EvidenceId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteEvidenceReadV1(QuoteCustomerEvidenceV1 Evidence, string ControlTag, DateTimeOffset ExpiresAt, string Proof);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteAcceptancePreviewInputV1(QuoteEvidenceReadV1 Read, Guid? MappingRenewalId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteAcceptanceInputV1(Guid PlanId, QuoteCustomerEvidenceV1 Evidence, Guid? MappingRenewalId = null);

public sealed record QuoteAcceptancePlanV1(Guid QuoteId, long VersionNo, string ControlTag,
    QuoteAcceptanceInputV1 Request, DateTimeOffset ExpiresAt);
public sealed record QuoteAcceptanceFactV1(Guid DecisionId, long Revision, string Status, QuoteRefV1 Evidence, string Digest);
public sealed record QuoteAcceptanceReceiptV1(Guid QuoteId, long VersionNo, Guid CommandKey, string IfMatch,
    QuoteAcceptanceInputV1 Request, string Status, string ControlTag, Guid DecisionId, string DecisionDigest,
    QuoteAcceptanceFactV1 Fact, DateTimeOffset RecordedAt, Guid RecordedBy, Guid UseKey, string ReceiptHash);
public sealed record QuoteAcceptanceAttemptV1(Guid QuoteId, long VersionNo, Guid CommandKey, string IfMatch, QuoteAcceptanceInputV1 Request);
public sealed record QuoteAcceptanceCheckV1(string Knowledge, QuoteAcceptanceReceiptV1? Result, string? Reason = null,
    QuoteAcceptanceAttemptV1? Attempt = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteCurrentQueryV1(long VersionNo);
public sealed record QuoteCurrentReadV1(Guid QuoteId, long VersionNo, string Knowledge, string? Status = null,
    string? ControlTag = null, QuoteAcceptanceFactV1? Fact = null, DateTimeOffset? ObservedAt = null, string? Proof = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteReasonV1(string Reason);

// 停止没有新用途或新接受事实。客户决定使用原证据计划，发行方操作只提交原因。
public sealed record QuoteActionAttemptV1(Guid QuoteId, long VersionNo, Guid CommandKey, string IfMatch,
    string Action, QuoteAcceptanceInputV1? Request, string? Reason);
public sealed record QuoteActionReceiptV1(Guid QuoteId, long VersionNo, Guid CommandKey, string IfMatch,
    string Action, QuoteAcceptanceInputV1? Request, string? Reason, string Status, string ControlTag,
    Guid DecisionId, string DecisionDigest, DateTimeOffset RecordedAt, Guid RecordedBy, string? DraftTag);
public sealed record QuoteActionCheckV1(string Knowledge, QuoteActionReceiptV1? Result, string? Reason = null,
    QuoteActionAttemptV1? Attempt = null);

// I18 由专业事实提供方独立签认。持锁读取与复读必须使用传入的本地事务。
public interface IQuoteAcceptanceAssessmentV1
{
    Task<QuoteAssessmentObservationV1?> ReadAsync(CP6Context context, NpgsqlTransaction transaction,
        QuoteAssessmentLookupV1 lookup, bool hold, CancellationToken ct);
}
public sealed record QuoteAssessmentLookupV1(Guid Tenant, Guid EnvironmentId, Guid Actor, Guid QuoteId, QuoteAssessmentQueryV1 Query);
public sealed record QuoteAssessmentObservationV1(QuoteAssessmentV1 Assessment, string AuthorityVersion, bool HeldUntilCommit,
    DateTimeOffset ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteAssessmentQueryV1(long VersionNo, Guid DecisionId, Guid AssessmentId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteAssessmentV1(QuoteRefV1 Reference, Guid QuoteId, long VersionNo, Guid DecisionId, string DecisionDigest,
    long FactRevision, string FactDigest, string Finding, QuoteCustomerEvidenceV1? Evidence,
    [property: JsonRequired] bool CustomerRevocationAsserted, string Reason);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteCorrectionReadV1(Guid ReadId, QuoteAssessmentV1 Assessment, QuoteAcceptanceFactV1 Fact,
    string ControlTag, string FactTag, string Status, long RootRevision, long LatestSealed,
    [property: JsonRequired] bool Stopped, [property: JsonRequired] bool Disputed, DateTimeOffset ExpiresAt);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteCorrectionPreviewV1(Guid ReadId, Guid CorrectionKey);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOrderImpactV1(Guid OrderId, Guid ReceiptId, Guid AllocationId, string SourceDigest);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteFactCorrectionInputV1(Guid CorrectionKey, Guid PlanId, QuoteCorrectionReadV1 Read,
    string CommercialEffect, [property: JsonRequired] bool CanApply, [property: JsonRequired] bool CanRestoreCurrent,
    QuoteOrderImpactV1[] Orders, DateTimeOffset ExpiresAt);
public sealed record QuoteFactCorrectionReceiptV1(Guid QuoteId, long VersionNo, Guid CommandKey, string IfMatch, string FactIfMatch,
    QuoteFactCorrectionInputV1 Request, QuoteAcceptanceFactV1 Fact, long RootRevision, string CommercialEffect, string ControlTag,
    string Status, bool CustomerRevocationAsserted, Guid EventId, DateTimeOffset RecordedAt, Guid RecordedBy, string Digest);
public sealed record QuoteFactCorrectionCheckV1(string Knowledge, QuoteFactCorrectionReceiptV1? Result,
    Guid QuoteId, Guid CommandKey, string IfMatch, string FactIfMatch, QuoteFactCorrectionInputV1 Request, string? Reason = null);
