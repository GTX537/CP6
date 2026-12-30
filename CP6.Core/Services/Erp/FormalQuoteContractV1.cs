using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Entity.DTOs.Erp;
using Npgsql;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteRefV1(string Owner, Guid Id, string Version, string Digest, string Purpose);

public sealed record QuotePriceV1(QuoteRefV1 Reference, Guid BpId, EngineeringSourceRefV1 Product, string Unit,
    string Currency, string UnitPrice, string MinimumQuantity, string? MaximumQuantity,
    DateTimeOffset ValidFrom, DateTimeOffset? ValidUntil, QuoteRefV1 Proof);

public sealed record QuoteUnitV1(QuoteRefV1 Reference, string UnitKey, string Dimension, int QuantityScale);
public sealed record QuoteFxBasisV1(Guid Root, QuoteRefV1 RateVersion, string Rate,
    string BaseCurrency, string QuoteCurrency, DateOnly BusinessDate);
public sealed record QuotePolicyV1(QuoteRefV1 Reference, bool AllowManualPrice, bool AllowZeroPrice, bool AllowNoEstimate,
    int MinimumApprovers);
public sealed record QuoteLineSourceV1(Guid LineId, EngineeringSourceRefV1 Product, string ProductType, QuoteUnitV1 Unit,
    QuotePriceV1? Price);
public sealed record QuoteSourcesV1(QuoteRefV1 Base, QuoteRefV1 Staff, QuoteRefV1 Customer, string CustomerKey,
    string CustomerDisplay, QuoteRefV1 Currency, string CurrencyCode, int PriceDigits, int MinorDigits,
    QuoteRefV1 Tax, string TaxKind, string TaxRate, QuotePolicyV1 Policy, QuoteLineSourceV1[] Lines, DateTimeOffset ValidUntil,
    QuoteFxBasisV1? Fx = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteTermsV1
{
    public string? ProjectNoParent { get; init; }
    public string? ProjectNoChild { get; init; }
    public string? ProjectNoMaterial { get; init; }
    public string? ContactPerson { get; init; }
    public string? DeliveryLocation { get; init; }
    public string? DeliveryDeadline { get; init; }
    public string? Freight { get; init; }
    public string? PaymentCondition { get; init; }
    public string? OrderType { get; init; }
    public string?[] QtnNotes { get; init; } = new string?[15];
    public string? DimensionPrint { get; init; }
    public string?[] CalcNotes { get; init; } = new string?[8];
    public string?[] Memo { get; init; } = new string?[3];
    public bool PrintTotal { get; init; } = true;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteEstimateV1(EstimateVersionRefV2 Version, long ControlRevision, int Slot,
    EstimatePriceBindingRefV2[] AcceptedAssumptions, string DisclosureDigest, string SourceSetDigest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteLineV1(Guid LineId, int DisplaySequence, string ItemName1, string? ItemName2,
    EngineeringSourceRefV1? Product, string? ProductType, string? Quantity, string? Unit, string? UnitPrice,
    string? PriceSource, QuoteRefV1? PriceRef, QuoteEstimateV1? Estimate, string? PriceReason, string? ZeroPriceReason,
    [property: JsonRequired] bool PrintTotal, string? LineTerms);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteBodyV1(string LegalEntityKey, string BaseCd, string StaffCd, string Title,
    string ManualOriginReason, string OfferKey, string Mode, QuoteRefV1? Customer, string? Currency,
    DateTimeOffset? ValidUntilUtc, DateOnly? RequiredDate, QuoteTermsV1 Terms, QuoteLineV1[] Lines, Guid? EngineeringLineId);

public sealed record QuoteLineTotalV1(Guid LineId, string Net, string Tax, string Gross);
public sealed record QuoteTotalsV1(string Net, string Tax, string Gross, QuoteLineTotalV1[] Lines);

public sealed record QuoteSourceRequestV1(Guid TenantId, Guid EnvironmentId, Guid ActorId, string ActorPolicyRef,
    Guid QuoteId, long Revision, string Purpose, QuoteBodyV1 Body, string BodyDigest);
public sealed record QuoteObservationV1(string Mode, string State, string RequestDigest, string Watermark,
    QuoteSourcesV1 Sources, bool HeldUntilTransactionEnd);
public sealed record QuoteCandidateV1(string Label, QuoteBodyV1 Body);
public sealed record QuoteCandidatesV1(string Mode, string RequestDigest, string Knowledge, QuoteCandidateV1[] Items);

public interface IQuoteFinanceContextV1
{
    Task<Guid> CurrentAsync(CP6Context context, NpgsqlTransaction transaction, Guid actor, string legalEntityKey,
        CancellationToken ct);
}

public interface IQuoteCommercialSourceV1
{
    Task<QuoteCandidatesV1> CandidatesAsync(CP6Context context, NpgsqlTransaction transaction,
        QuoteSourceRequestV1 request, CancellationToken ct);
    Task<bool> HoldScopeAsync(CP6Context context, NpgsqlTransaction transaction, Guid environmentId, Guid actorId,
        string legalEntityKey, string baseCd, string staffCd, string mode, CancellationToken ct);
    Task<QuoteObservationV1?> ObserveAsync(CP6Context context, NpgsqlTransaction transaction,
        QuoteSourceRequestV1 request, CancellationToken ct);
}

public sealed record QuoteSelectionV1(string Context, QuoteSourcesV1 Sources, DateTimeOffset ExpiresAt,
    EngineeringQuoteSubjectV1 Subject, QuoteTotalsV1 Totals);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteEngineeringV1(EngineeringQuoteRefV1 Policy, EngineeringQuoteRefV1 Finding);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteCommandV1(Guid OperationId, Guid QuoteId, string Action, string? IfMatch, string Reason,
    QuoteBodyV1? Body = null, string? Context = null, QuoteEngineeringV1? Engineering = null,
    Guid? CopyFrom = null, long? CopyVersion = null, Guid? SubmissionId = null, Guid? DecisionId = null,
    string? LegacyNo = null, QuoteCorrectionV1[]? Corrections = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteCorrectionV1(Guid ReferenceId, string OriginalDigest, Guid CorrectionKey, string Reason);

public sealed record QuoteReviewV1(Guid SubmissionId, ApprovalSubjectV2 Subject, ApprovalPolicyV2 Policy,
    Guid Editor, Guid SubmittedBy, DateTimeOffset SubmittedAt, EngineeringQuoteDecisionV1 Engineering,
    Guid? DecisionId = null, string? Decision = null, string? EvidenceDigest = null, Guid[]? Approvers = null,
    Guid? ApplicationId = null, ApprovalSubmitCommandV2? Submission = null, ApprovalDecisionEnvelopeV2? Envelope = null,
    ApprovalApplicationReceiptV2? Application = null, ApprovalWithdrawCommandV2? Withdrawal = null);

public sealed record QuoteVersionV1(Guid QuoteId, long VersionNo, long? ParentVersion, QuoteBodyV1 Body,
    QuoteSourcesV1 Sources, string Watermark, QuoteTotalsV1 Totals, QuoteReviewV1 Review, EngineeringQuoteDecisionV1 Engineering,
    QuoteEstimateDisclosureV1[] Disclosures, string EvidenceMode, DateTimeOffset SealedAt, Guid SealedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? MappingRenewalId = null);
public sealed record QuoteEstimateDisclosureV1(Guid LineId, EstimateVersionRefV2 Version, EstimateDisclosureV2 Disclosure,
    EstimatePriceEvidenceRefV2 Evidence, EstimatePriceSourceRefV2 Relation, EstimatePriceSourceRefV2 Detail);
public sealed record QuoteSealedV1(QuoteVersionV1 Content, string Digest, EstimateUseReceiptV2[] Usages,
    EstimateCorrectionReceiptV2[] Corrections);
public sealed record QuoteLegacyCalcV1(string QtnNo, string QtnCalcNo, string? FscManagementNo);
public sealed record QuoteLegacyLineV1(string QtnNo, int DetailNo, string? QtnCalcNo);
public sealed record QuoteLegacyFieldsV1(string QtnNo, int QtnNoMain, int QtnNoBranch, string? AcceptedContentSha256,
    QuoteLegacyCalcV1[] Calcs, QuoteLegacyLineV1[] Details);
public sealed record QuoteStateV1(Guid TenantId, Guid EnvironmentId, string EvidenceMode, Guid QuoteId, long Revision,
    long VersionNo, string Phase, Guid Creator, Guid? Department, Guid Editor, QuoteBodyV1 Body, QuotationDto? Legacy,
    QuoteSourcesV1? Sources, string? Watermark, QuoteReviewV1? Review, QuoteSealedV1? Version, Guid? CopiedFrom,
    long? CopiedVersion, string? ParentDigest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteLegacyFieldsV1? LegacyFields = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? SelectionExpiresAt { get; init; }
}
public sealed record QuoteReceiptV1(Guid OperationId, string Action, string IntentDigest, string ETag, QuoteStateV1 State,
    string Outcome = "COMMITTED")
{
    [JsonIgnore] public QuoteCommandV1? OriginalRequest { get; init; }
}
public sealed record QuoteSummaryV1(Guid QuoteId, long Revision, long VersionNo, string Title, string Phase,
    string EvidenceMode, string? Currency, string? Net, string? Tax, string? Gross, string[] RedactedFields);
