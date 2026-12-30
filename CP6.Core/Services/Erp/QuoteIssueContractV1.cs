using System.Text.Json.Serialization;
using CP6.Core.Services.ErpIntegration;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOfferLookupV1(string Kind, QuoteBodyV1 Body, Guid? HandoffId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? MappingRenewalId = null);

public sealed record QuoteOfferSelectionV1(Guid QuoteId, string IfMatch, string Kind, Guid? HandoffId,
    string? IntakeId, Guid Customer, string OfferKey, string Context, DateTimeOffset ExpiresAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? MappingRenewalId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOfferCopyV1(Guid Parent, long Version, string OfferKey, string BaseCd, string StaffCd);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOfferRequestV1(string Action, Guid QuoteId, string Reason, QuoteBodyV1? Body = null,
    string? Context = null, QuoteOfferCopyV1? Copy = null, Guid? ApprovalId = null, QuoteCorrectionV1[]? Corrections = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? MappingRenewalId = null);

public sealed record QuoteControlV1(Guid QuoteId, long VersionNo, long Revision, string Status, string Digest,
    string Net, string Currency, string ETag);

public sealed record QuoteOfferResultV1(Guid CommandKey, string IfMatch, QuoteOfferRequestV1 Request, string Outcome,
    string ETag, long Revision, long VersionNo, QuoteControlV1? Control);

public sealed record QuoteOfferCheckV1(string Knowledge, bool NoEffectProven, QuoteOfferResultV1? Result, string? Reason);

internal sealed record QuoteOfferBindingV1(QuotePartnerOriginV1 Origin, QuotePartnerOriginV1 Authority,
    CommercialRouteV1? Route, BpUseSourceRef? Request, BpUseSourceRef? Result);

internal sealed record QuoteOfferTicketV1(Guid Selection, Guid Actor, string IfMatch, QuoteOfferBindingV1 Binding,
    QuoteOfferLookupV1 Criteria, QuoteObservationV1 Candidate, QuoteEstimateDisclosureV1[] Estimates,
    string Permission, DateTimeOffset ExpiresAt);

internal sealed record QuoteOfferHeadersV1(string[] IfMatch, string[] Intent, string[] Fact, string[] Keys);
internal sealed record QuoteOfferInputV1(Guid Tenant, Guid Actor, Guid Key, string Operation, string Method, string Route,
    QuoteOfferRequestV1 Body, string IfMatch, string? Intent, string? Fact);

internal sealed record QuoteSealSubjectV1(Guid Quote, string DraftRevision, string DraftDigest, Guid Submission,
    string Policy, Guid Decision, string DecisionDigest, Guid Application, string? Predecessor, QuoteEstimateV1[] Estimates);

// I16 的适配器必须以同一事务锁住目录和授权空槽，直到外层提交。生产缺省拒绝。
public interface IQuoteTemplateSourceV1
{
    Task<QuoteTemplateOriginalV1[]> ReadAsync(QuoteTemplateScopeV1 scope, Npgsql.NpgsqlTransaction transaction,
        bool hold, CancellationToken ct);
}

public sealed record QuoteTemplateScopeV1(Guid Tenant, Guid EnvironmentId, Guid Actor, Guid QuoteId, long VersionNo,
    string LegalEntity, Guid Customer);
public sealed record QuoteLayoutV1(int Width, int Height, int Margin, int FontSize, int LineHeight);
public sealed record QuoteTemplateSpecV1(string TemplateId, string Version, string Locale, string[] Fields,
    QuoteLayoutV1 Layout, string LayoutDigest, string FontDigest);
public sealed record QuoteTemplateOriginalV1(QuoteTemplateSpecV1 Spec, string Digest, byte[] Font, DateTimeOffset ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteTemplateQueryV1(long VersionNo);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteTemplateChoiceV1(string TemplateId, string Version, string Locale, string TemplateDigest);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuotePreviewInputV1(QuoteTemplateChoiceV1 Template, Guid? PreviousPlanId, [property: JsonRequired] bool SubmitEstimate);

public sealed record QuoteTemplateReadV1(Guid QuoteId, long VersionNo, string IfMatch, string ControlTag,
    QuoteTemplateChoiceV1[] Templates, Guid? PreviousPlanId, QuotePreviewV1? Latest);
public sealed record QuotePreviewV1(Guid QuoteId, long VersionNo, string ControlTag, Guid CommandKey,
    QuotePreviewInputV1 Request, Guid PlanId, string DocumentType, int ByteLength, string Sha256, DateTimeOffset ExpiresAt);
public sealed record QuotePreviewAttemptV1(Guid QuoteId, long VersionNo, string ControlTag, Guid CommandKey, QuotePreviewInputV1 Request);
public sealed record QuotePreviewCheckV1(string Knowledge, QuotePreviewV1? Plan, string? Reason = null,
    QuotePreviewAttemptV1? Attempt = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteIssueInputV1(Guid PlanId, QuoteTemplateChoiceV1 Template, string Sha256, int ByteLength,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? MappingRenewalId = null);
public sealed record QuoteIssueAttemptV1(Guid QuoteId, long VersionNo, string ControlTag, Guid CommandKey, QuoteIssueInputV1 Request);
public sealed record QuoteIssuedV1(Guid QuoteId, long VersionNo, string ControlTag, Guid CommandKey, QuoteIssueInputV1 Request,
    string Status, Guid DocumentId, string IssuedTag, DateTimeOffset IssuedAt);
public sealed record QuoteIssueCheckV1(string Knowledge, QuoteIssuedV1? Result, string? Reason = null, QuoteIssueAttemptV1? Attempt = null);

// 对客视图不含封存摘要、来源、签发经办人、用途和内部备注。
public sealed record QuotePublicDocumentV1(Guid QuoteId, long VersionNo, Guid DocumentId, DateTimeOffset IssuedAt,
    string Sha256, int ByteLength, string OfferKey, string Currency, string Net);
public sealed record QuoteDownloadAccessV1(QuotePublicDocumentV1 Document, string Ticket, DateTimeOffset ExpiresAt);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteDownloadRequestV1(string Ticket);

internal sealed record QuoteIssueManifestV1(Guid Tenant, Guid Environment, Guid Actor, string SealDigest,
    QuoteIssuedV1 Issue, QuotePublicDocumentV1 Document, QuoteTemplateSpecV1 Template, QuotePreviewV1 Plan,
    Guid UseKey, string ReceiptHash, string EvidenceDigest);
