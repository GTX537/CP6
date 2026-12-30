using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record QuoteOrderIntentV1(Guid QuoteId, long VersionNo, string SealDigest, Guid DecisionId,
    string DecisionDigest, Guid IntentId, string ClientIntentRef, QuoteAllocationRequestV1[] Lines);

internal sealed record QuoteIntentRevisionV1(QuoteOrderIntentV1 Intent, long Revision, string State);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record QuoteReviewHeadStampV1(Guid HeadId, long Revision, string Digest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record QuoteSourceStampV1(string Scope, string Watermark, long Generation, string Proof);

// 此处只存同一切点的原件。签发和采用时的权限、来源及有效期由各自的共同门复核。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record QuoteOrderVectorV1(long RootRevision, long DraftRevision, string ControlTag,
    long IntentRevision, string IntentDigest, long FactRevision, string FactDigest, Guid ReviewCase,
    QuoteReviewHeadStampV1[] ReviewHeads, string PolicyDigest, string IamDigest, QuoteSourceStampV1[] Sources,
    long ObservationRevision, string ObservationDigest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record QuoteOrderPreviewV1(Guid PlanId, Guid IntentId, QuoteOrderVectorV1 Expected, QuoteAllocationPlanV1 Plan,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteSalesProofV1? Sales = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record QuoteOrderClaimV1(Guid AllocationId, Guid PlanId, Guid OrderId, Guid ReceiptId, string SourceDigest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record QuoteReleaseHistoryV1(Guid ProofId, Guid AllocationId, Guid OrderId, Guid ReceiptId,
    string SourceDigest, string AllocationDigest, bool WholeOrderCancelled, bool NeverConfirmed,
    bool NoUnknownEffect, bool NoDemand, bool NoStock);

// 仅供复验历史。没有 Sales 已提交的独立证明就拒读，不提供释放写入口。
internal interface IQuoteReleaseHistoryV1
{
    Task<QuoteReleaseHistoryV1?> ReadCommitted(CP6Context db, Guid environment, Guid quote, Guid proof, CancellationToken ct);
}

internal sealed record QuoteOrderBookV1(QuoteAllocationSetV1 Set, QuoteIntentRevisionV1[] Intents,
    QuoteOrderPreviewV1[] Previews, QuoteOrderClaimV1[] Claims, QuoteReleaseHistoryV1[] Releases);
