using System.Text.Json.Serialization;
using CP6.Core.Services.ErpIntegration;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOfferLookupV1(string Kind, QuoteBodyV1 Body, Guid? HandoffId = null);

public sealed record QuoteOfferSelectionV1(Guid QuoteId, string IfMatch, string Kind, Guid? HandoffId,
    string? IntakeId, Guid Customer, string OfferKey, string Context, DateTimeOffset ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOfferCopyV1(Guid Parent, long Version, string OfferKey, string BaseCd, string StaffCd);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOfferRequestV1(string Action, Guid QuoteId, string Reason, QuoteBodyV1? Body = null,
    string? Context = null, QuoteOfferCopyV1? Copy = null, Guid? ApprovalId = null, QuoteCorrectionV1[]? Corrections = null);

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
