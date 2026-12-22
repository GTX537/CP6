using System.Globalization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

internal sealed record QuoteFactResultV1(string Status, string Owner, EstimatePriceSourceRefV2 ContractBindingRef,
    Guid GuardRequestId, string GuardRole, string RequestDigest, EstimateFactSubjectV2 SubjectEcho,
    EstimatePriceSourceRefV2 CurrentHead, string FactDigest, string[] AllowedFieldPaths, string FactKnowledge,
    string DecisionReason, EstimatePriceEvidenceRefV2 NativeEvidenceRef, bool HeldUntilTransactionEnd);

public sealed partial class FormalQuoteOwnerV1
{
    internal static EstimateFactQuoteV2 FactQuote(QuoteSealedV1 version) => new(version.Content.QuoteId,
        version.Content.Body.OfferKey, version.Content.VersionNo,
        version.Content.VersionNo.ToString(CultureInfo.InvariantCulture), version.Digest);

    internal static EstimatePriceSourceRefV2 FactHead(QuoteStateV1 state) => new("Main.QTN",
        state.QuoteId.ToString("D"), state.Revision.ToString(CultureInfo.InvariantCulture), Digest(state), "QTN_HEAD");

    internal async Task<(QuoteFactResultV1 Quote, EstimateFactResultV2 Estimate)> HoldExactAsync(
        OperationsAccessV1 access, EstimateFactRequestV2 quoteRequest, EstimateFactRequestV2 estimateRequest,
        CancellationToken ct)
    {
        if (!access.HoldsWriteFence || !access.OwnsContext(db) || !scope.Owns(db) || !authority.Owns(db) ||
            estimates == null) throw Invalid("OWNER_PARTICIPANT_UNPROVEN", 503);
        var quote = OperationsOwnerV1.Freeze(quoteRequest);
        var estimate = OperationsOwnerV1.Freeze(estimateRequest);
        if (quote?.Subject?.QuoteRef is not { } reference || quote.Subject.Tenant != db.CurrentTenantId ||
            quote.GuardRole != "QTN_RELATION_FACT" || estimate?.GuardRole != "EST_FACT_READ" ||
            quote.GuardRequestId == Guid.Empty || quote.GuardRequestId == estimate.GuardRequestId ||
            quote.ActorPolicyRef != access.ReadScopeVersion ||
            Digest(quote with { GuardRequestId = estimate.GuardRequestId, GuardRole = estimate.GuardRole }) != Digest(estimate))
            throw Invalid("QUOTE_FACT_REQUEST_INVALID");
        var read = await access.SourceAsync(Resource, ct);
        read.RequirePriceRead();
        read.RequireAmountRead();
        if (!await read.HasEstimateDraftScope(ct)) throw Missing();
        var lease = await scope.AcquireAsync(ct);
        var store = new FormalQuoteStoreV1(db, scope.EnvironmentId, Mode, protection);
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var head = (await store.Head(reference.QuoteId, ct))?.Receipt.State ?? throw Missing();
        if (!await read.CanAccessEstimateDraft(head.Creator, head.Department, ct) ||
            head.Body.LegalEntityKey != quote.Subject.LegalEntityKey || head.Body.BaseCd != quote.Subject.BaseCd) throw Missing();
        await RequireScope(access, head.Body, ct);
        if (head is not { Phase: "SEALED", Version: { } version } || FactQuote(version) != reference ||
            FactHead(head) != quote.ExpectedQtnHead) throw Invalid("QUOTE_FACT_CHANGED", 412);
        var relation = version.Content.Disclosures.SingleOrDefault(item =>
            item.Relation == quote.Subject.SourceRelationRef && item.Detail == quote.Subject.SourceDetailRef &&
            item.Version == quote.Subject.EstimateVersion) ?? throw Missing();
        var selection = version.Content.Body.Lines.Single(item => item.LineId == relation.LineId).Estimate;
        if (selection == null || selection.SourceSetDigest != quote.ExpectedEstimateSourceSetDigest ||
            selection.ControlRevision != quote.ExpectedEstimateControlRevision ||
            !version.Usages.Any(item => item.Version == selection.Version && item.Consumer.Digest == version.Digest &&
                item.Consumer.Owner == "Main.QTN" && item.Purpose == "QUOTE_BASIS"))
            throw Invalid("QUOTE_RELATION_CHANGED", 412);
        var facts = await estimates.HoldEstimateFacts(access, estimate, ct);
        await store.Hold("root", reference.QuoteId, ct);
        if ((await store.Head(reference.QuoteId, ct))?.Receipt.ETag != FormalQuoteStoreV1.Tag(head))
            throw Invalid("TECHNICAL_RETRY", 503);
        if (facts is not { Status: "HELD", Owner: "Main.EST", HeldUntilTransactionEnd: true } ||
            facts.SubjectEcho != quote.Subject || facts.FactDigest != quote.CapturedFactDigest ||
            !facts.AllowedFieldPaths.SequenceEqual(quote.RequiredFieldPaths)) throw Invalid("QUOTE_FACT_CHANGED", 412);
        var current = FactHead(head);
        var digest = Digest(quote);
        var binding = new EstimatePriceSourceRefV2("Main.QTN", quote.RequirementVersion, "1",
            Digest(new { quote.RequirementVersion, quote.GuardRole, quote.Purpose }), quote.Purpose);
        var proof = new EstimatePriceEvidenceRefV2("Main.QTN", quote.GuardRequestId.ToString("D"),
            Digest(new { access.ActorId, digest, relation, current, facts.NativeEvidenceRef }));
        access.AtCommit(last => scope.ValidateAsync(lease, last));
        return (new("HELD", "Main.QTN", binding, quote.GuardRequestId, quote.GuardRole, digest, quote.Subject, current,
            facts.FactDigest, facts.AllowedFieldPaths, "KNOWN", "EXACT", proof, true), facts);
    }
}
