using System.Text.Json;
using CP6.Core.Services.Fin;

namespace CP6.Core.Services.Pur;

internal sealed record RfqResponsibility(string Owner, string SourceType, string SourceId, string SourceLineId,
    string AuthorizationScopeId);
internal sealed record RfqSourceLink(string? LinkId, RfqResponsibility Responsibility, string SourceBusinessVersion,
    string Quantity, string UomCode, RfqRef ObservationRef);
internal sealed record RfqTechnical(string ItemKey, RfqRef? RevisionRef, string Purpose, string SiteKey,
    string Result, RfqRef? EvidenceRef);
internal sealed record RfqTechnicalProof(string ItemKey, string SiteKey, string Purpose, RfqRef? RevisionRef, string Result,
    DateTimeOffset ValidFrom, DateTimeOffset ValidUntil, RfqRef AuthorityRef);
internal sealed record RfqDisclosureProof(RfqRef Attachment, string SupplierKey, string RecipientKey, string Purpose,
    bool Allowed, DateTimeOffset ValidUntil);
internal sealed record RfqLineInput(string? LineId, string? ItemKey, string? RequestedQty, string? RequestUom,
    DateOnly? RequiredDate, string? DestinationKey, RfqTechnical? TechnicalBasis, RfqSourceLink[] SourceLinks);
internal sealed record RfqInvited(string SupplierKey, string RecipientKey, string Channel);
internal sealed record RfqDraft(string Purpose, string SiteKey, string BuyerKey, string? Title, DateTimeOffset? ReplyDeadline,
    string? Notes, RfqLineInput[] Lines, RfqInvited[] Suppliers, RfqRef[] AttachmentRefs);
internal sealed record RfqQuoteLine(string? QuoteLineId, string RfqLineId, string Bid, string? OfferedQty,
    RfqTerms? Terms, RfqTechnical? OfferedTechnicalBasis, string? DeviationText);
internal sealed record RfqQuoteInput(string RfqRevisionId, string SupplierKey, string? SupplierQuoteNo,
    RfqRef? ReplacementVoucherRef, DateTimeOffset ReceivedAt, string Channel, RfqRef[] EvidenceRefs,
    RfqQuoteLine[] Lines, string? Notes);
internal sealed record RfqNewRevision(string PredecessorRevisionId, string ExpectedRfqVersion, string Reason);
internal sealed record RfqQuoteSuccessor(string ExpectedVersion, string Reason, RfqRef[] NewEvidenceRefs, string? RespondsToRevisionId);
internal sealed record RfqMutation(string ExpectedVersion);
internal sealed record RfqLineReplacement(string OldLineId, string NewLineId, string[] SourceShareGrantIds);
internal sealed record RfqReplacement(RfqBinding[] ExpectedBindings, RfqRef PredecessorRef, string[] ScopeAtomKeys,
    RfqLineReplacement[] OldToNew, DateTimeOffset EffectiveAt, RfqRef PolicyRef, string Reason);
internal sealed record RfqIssue(string ExpectedVersion, DateTimeOffset EffectiveAt, RfqReplacement? Replacement, string? ApprovalIntentId);
internal sealed record RfqQuoteWithdrawal(string ExpectedVersion, string Reason, DateTimeOffset EffectiveAt,
    string[] QuoteLineIds, RfqRef SupplierEvidenceRef);
internal sealed record RfqWithdrawalProof(string SupplierKey, Guid QuoteVersionId, Guid[] QuoteLineIds,
    DateTimeOffset EffectiveAt, RfqRef SourceRef);
internal sealed record RfqComparisonLine(string RfqLineId, string EvaluationQty, string EvaluationUom, string[] QuoteVersionIds);
internal sealed record RfqCompare(string RfqRevisionId, string Mode, DateTimeOffset EvaluationAt, string ComparisonCurrency,
    RfqRef AmountPolicyRef, RfqComparisonLine[] Lines);
internal sealed record RfqDecisionPick(string? AllocationId, string RfqLineId, string QuoteVersionId, string QuoteLineId,
    string SupplierKey, string Qty, string UomCode, RfqRef[] SourceShareGrantRefs);
internal sealed record RfqBinding(string ScopeAtomKey, string Epoch, string Revision);
internal sealed record RfqDecisionInput(string? PredecessorDecisionId, string ComparisonId, string Purpose,
    RfqDecisionPick[] Allocations, string Reason, RfqBinding[] ExpectedBindings, RfqReplacement? Replacement);
internal sealed record RfqBasisInput(string DecisionId, string ExpectedDecisionVersion, string[] AllocationIds, string Reason);
internal sealed record RfqFreeze(string ExpectedVersion, RfqRef ExpectedDecisionApplicationRef, RfqRef AdapterContractRef);
internal sealed record RfqRelease(string ExpectedVersion, string ExpectedContentHash);
internal sealed record RfqPriceInput(string ExpectedDecisionVersion, string AllocationId, string Reason);
internal sealed record RfqReasonMutation(string ExpectedVersion, string Reason);
internal sealed record RfqPublishPrice(string ExpectedVersion, string? ApprovalIntentId, string[] SupersedePriceVersionIds, RfqRef? ScopeManifestRef);
internal sealed record RfqStopPrice(string ExpectedVersion, string Reason, DateTimeOffset EffectiveAt, string[] SiteKeys);
internal sealed record RfqPriceSearch(int Page, int PageSize, string? SupplierKey, string? ItemKey, string? SiteKey, string Status,
    DateTimeOffset? AsOf, string Sort);
internal sealed record RfqPriceScope(Guid[] PriceVersionIds, string SupplierKey, string ItemKey, string SiteKey, string CurrencyCode);
internal sealed record RfqPoCapabilities(string[] BillingModes, bool AllowsZeroPrice, bool CarriesChargeOccurrences,
    bool CarriesForeignCharges, bool CarriesPendingAnchor, bool CarriesCommercialHash, bool CarriesDeliveryHash);
internal sealed record RfqApprovalSubject(string Kind, string Id, string ExpectedVersion);
internal sealed record RfqApproval(RfqApprovalSubject Subject, RfqRef PolicyRef, string? ReplacementIntentId, string Reason);
internal sealed record RfqSubmitGroup(string BasisId, string ExpectedVersion, string ExpectedBasisVersion, string ExpectedManifestHash);

// 由准确源 Owner 提供的版本化映射。报价人、价格维护人不能在业务命令中自签这些事实。
internal sealed record RfqSourceOriginal(string Kind, string Key, string Version);
internal sealed record RfqMapping(string Owner, Guid Id, string Version, string Digest);
internal sealed record RfqSourceObservation(Guid PrId, Guid GrantId, long PrRevision, RfqResponsibility Responsibility,
    RfqRef GrantRef, string ScopeAtomKey, string Epoch, string RequirementKind)
{
    internal static RfqSourceObservation Read(byte[] bytes)
    {
        var r = RfqCommercialWire.Parse<RfqSourceObservation>(bytes);
        if (r.GrantRef.Owner != PrIntakeWire.Owner || !Guid.TryParse(r.GrantRef.Id, out var grant) || grant != r.GrantId ||
            r.Responsibility.Owner != PrIntakeWire.Owner || !Guid.TryParse(r.Responsibility.SourceId, out var pr) || pr != r.PrId ||
            !Guid.TryParse(r.Responsibility.SourceLineId, out var line))
            throw RfqCommercialWire.Error("RFQ_NOT_FOUND", 404);
        return r with
        {
            GrantRef = r.GrantRef with { Id = grant.ToString("D") },
            Responsibility = r.Responsibility with { SourceId = pr.ToString("D"), SourceLineId = line.ToString("D") }
        };
    }
}
internal sealed record RfqAdapterTerms(RfqRef PaymentTermsRef, RfqRef PricingScopeRef, RfqRef AdapterContractRef,
    RfqRatio ToQuoteUom, RfqRatio ToThresholdUom, string RequestUom, string QuoteUom, string ThresholdUom,
    RfqRef? TaxVersion, string? Jurisdiction, string? TaxCategory, Guid? FxSelectionId, RfqRef? FxVersionRef = null,
    bool CoversRequestedQty = false);
internal sealed record RfqFxMapping(Guid SeriesId, FxExactRef Version, string QuoteCurrency, string BaseCurrency, DateOnly BusinessDate);
internal sealed record RfqFxBody(Guid CommandId, Guid SelectionId, Guid DecisionId, FxExactRef UseRef,
    RfqRef SourceRef, string Rate, string AmountUsage);
internal sealed record RfqDecisionProof(string Purpose, Guid Subject, string ContentHash, string Decision,
    DateTimeOffset ValidUntil, RfqRef PolicyRef, RfqRef EvidenceRef);
internal sealed record RfqTaxMapping(FinancialSourceRefV1 Reference, string Jurisdiction, string Category);
internal sealed record RfqComparisonRate(string FromCurrency, string ToCurrency, string Rate, string AmountUsage, RfqRef EvidenceRef);
internal sealed record RfqAmountPolicy(string ComparisonCurrency, string Stage, DateTimeOffset ValidFrom, DateTimeOffset ValidTo,
    RfqComparisonRate[] Rates);
internal sealed record RfqMoneyComponent(string ComponentKey, string? Amount, string CurrencyCode, string? ComparisonAmount,
    string ComparisonCurrency, string Inclusion, RfqRef? FxRef, RfqRef[] EvidenceRefs);
internal sealed record RfqCompared(Guid RfqLineId, Guid QuoteVersionId, Guid QuoteLineId, string SupplierKey, bool Comparable,
    string? GoodsAmount, string? ComparableAmount, string[] Reasons, int? Rank, RfqMoneyComponent[] Components);
internal sealed record RfqComparisonBody(RfqCompare Input, RfqCompared[] Candidates, string? CompleteTotal);
internal sealed record RfqFrozenGroup(Guid GroupId, string Version, string ManifestHash, RfqBasisGroup Manifest);
internal sealed record RfqSelectionBody(Guid RevisionId, RfqDecisionInput Input, RfqBasisLine[] Allocations);
internal sealed record RfqBasisBody(Guid DecisionId, RfqFrozenGroup[] Groups);
internal sealed record RfqBasisDraft(Guid DecisionId, Guid[] AllocationIds, string Reason);
internal sealed record RfqPriceBody(Guid DecisionId, Guid AllocationId, RfqBasisLine Source, string Reason)
{
    public string SourceKind => "RFQ_DECISION";
}
internal sealed record RfqProtectedBody(Guid BasisId, Guid GroupId, string ManifestHash, RfqShare[] SourceShares);
internal sealed record RfqContent<T>(T Data, RfqSourceOriginal[] Sources);
internal sealed record RfqReply(int Status, byte[] Body);
internal sealed record RfqSite(string Legal, string Site, string Mode, DateTimeOffset Until, Guid? Finance);
internal sealed record RfqDoc(Guid Id, Guid Root, string Number, Guid RootCreator, Guid? Department, string Site,
    string Legal, string Purpose, string Kind, Guid Family, long Revision, Guid? Predecessor, Guid Creator,
    byte[] Token, byte[] Content, string Hash, DateTimeOffset UpdatedAt);
internal sealed record RfqCommandRow(Guid Actor, string Legal, string Site, string Journal, Guid? Record,
    int Status, byte[] Response, byte[] Sources);
internal sealed record RfqUseFinal(FinMasterUseParticipantV1 Participant, FinancialSourceRefV1 Intent,
    FinMasterUseSubjectV1 Subject, FinancialSourceRefV1 Receipt, Guid Ledger);
