using System.Text.Json.Serialization;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProductEstimateCommandV2(Guid CommandKey, Guid ProductId, string ProductVersion, long ExpectedRevision,
    EstimateVersionRefV2? Version, long? ExpectedControlRevision, EstimatePriceBindingRefV2[] AcceptedAssumptions,
    string? DisclosureDigest, EstimateCorrectionV2? Correction, string Reason);
public sealed record EstimateCorrectionV2(Guid CorrectionKey, Guid OriginalReferenceId,
    string ExpectedOriginalReceiptDigest, EstimatePriceSourceRefV2 OriginalConsumer);
public sealed record ProductEstimateResultV2(Guid CommandKey,long Revision,EstimatePriceSourceRefV2 Consumer,
    EstimateUseReceiptV2? Usage, EstimateCorrectionReceiptV2? Correction);
internal sealed record ProductEstimateReferenceV2(ProductEstimateCommandV2 Intent, Guid Actor, DateTimeOffset DecidedAt,
    EstimatePriceSourceRefV2 Product, EstimatePriceSourceRefV2? Previous, ProductEstimateResultV2 Result);

internal sealed record EstimateUseInputV2(EstimateVersionRefV2 Version, long ExpectedControlRevision, string Purpose,
    EstimatePriceSourceRefV2 Consumer, string ConsumerIntentDigest, Guid UseKey, EstimatePriceBindingRefV2[] AcceptedAssumptions,
    EstimatePriceEvidenceRefV2 Decision);
public sealed record EstimateUseGuardV2(EstimatePriceBindingRefV2? Binding, EstimatePriceSourceRefV2 Source,
    string Operation, string BusinessIntentDigest, string OwnerControlVersion, string CurrentState, EstimatePriceEvidenceRefV2 Proof,
    EstimatePriceSourceRefV2[] ResolvedConflicts, EstimatePriceEvidenceRefV2? ResolutionEvidence, bool HeldUntilTransactionEnd);
public sealed record EstimateUseReceiptV2(Guid ReferenceId, Guid UseKey, EstimateVersionRefV2 Version, string Purpose,
    EstimatePriceSourceRefV2 Consumer, string ConsumerIntentDigest, long ControlRevision, EstimateUseGuardV2[] SourceGuards,
    EstimatePriceBindingRefV2[] AcceptedAssumptions, EstimatePriceEvidenceRefV2 Decision, DateTimeOffset AdoptedAt, string Digest,
    bool IsReusablePermit);
internal sealed record EstimateCorrectionInputV2(Guid CorrectionKey, Guid OriginalReferenceId, string ExpectedOriginalReceiptDigest,
    EstimatePriceSourceRefV2 OriginalConsumer, EstimatePriceSourceRefV2 SuccessorConsumer, EstimatePriceEvidenceRefV2 Decision, string Reason);
public sealed record EstimateCorrectionReceiptV2(Guid CorrectionKey, Guid OriginalReferenceId, string OriginalReceiptDigest,
    EstimatePriceSourceRefV2 SuccessorConsumer, string State, DateTimeOffset CorrectedAt, string Digest);
internal sealed record EstimateCorrectionOriginalV2(EstimateCorrectionInputV2 Input, string Digest, EstimateCorrectionReceiptV2 Receipt);

internal sealed record EstimateTierV2(int Slot,string Quantity,string Unit,string Currency,string? SuggestedUnitPrice,
    string? ProposedUnitPrice,string EstimatedUnitCost);
internal sealed record EstimateBasisV2(EstimatePriceSourceRefV2 Source, EstimateVersionRefV2 Version, long ControlRevision,
    string ControlState, string SourceSetDigest,
    EstimatePriceBindingRefV2[] Assumptions, EstimateTierV2[] Tiers, EstimatePriceEvidenceRefV2 Proof);
internal sealed record EstimateBasisEvidenceV2(EstimateBasisV2 Basis, EstimateCalculationModelV2 Model,
    EstimateDisclosureV2 Disclosure, EstimateVersionContentV2 Original, byte[] SignedProjection);
