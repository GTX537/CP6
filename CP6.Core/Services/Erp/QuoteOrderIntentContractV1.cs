using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteIntentLineV1(Guid LineId, string Unit, string RequestedQuantity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOrderIntentInputV1(string ClientIntentRef, QuoteIntentLineV1[] Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteIntentCancelInputV1(string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOrderSourceInputV1(Guid OrderIntentId, Guid PlanId);

public sealed record QuoteSalesLineV1(Guid OrderLineId, QuoteAllocatedLineV1 Allocation, QuoteUnitV1 Unit);
public sealed record QuoteSalesMappingV1(Guid AccountId, string Revision, string SemanticHash, Guid? RenewalId);
public sealed record QuoteSalesFactV1(Guid DecisionId, string DecisionDigest, QuoteAcceptanceFactV1 Current,
    QuoteAcceptanceFactV1[] Predecessors, QuoteCustomerEvidenceV1 EffectiveEvidence);
public sealed record QuoteSalesSourceV1(Guid QuoteId, long VersionNo, string SealDigest, Guid OrderIntentId,
    string SalesOrganization, string? SourceHandoff, QuoteRefV1 Customer, QuoteSalesMappingV1? Mapping,
    string Currency, QuoteRefV1 CurrencyPolicy, QuoteRefV1 TaxPolicy, string EngineeringBasisDigest,
    QuoteSalesFactV1 AcceptanceFact, QuoteSalesLineV1[] Lines);
public sealed record QuoteOrderReceiptV1(Guid OrderId, string Number, Guid SalesCommandId, Guid ReceiptId, Guid PlanId,
    Guid AllocationId, long AllocationSetRevision, string AllocationDigest, Guid UseId, string UseReceiptHash,
    string SourceDigest, string FactSnapshotDigest, QuoteSalesSourceV1 Source);

public sealed record QuoteOrderIntentReadV1(Guid QuoteId, long VersionNo, Guid OrderIntentId, long Revision,
    string State, string ETag, string ClientIntentRef, QuoteIntentLineV1[] Lines,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Released = null);

public sealed record QuoteIntentCommandV1(Guid CommandKey, string Action, QuoteOrderIntentReadV1 Intent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteOrderSourcePreviewV1? Preview = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteOrderReceiptV1? Order = null);

internal sealed record QuoteIntentAttemptV1(Guid QuoteId, long? VersionNo, Guid? IntentId, Guid CommandKey,
    string? IfMatch, string? IntentIfMatch, QuoteOrderIntentInputV1? Prepare, QuoteIntentCancelInputV1? Cancel,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteOrderSourcePreviewInputV1? Preview = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteOrderSourceInputV1? Order = null)
{
    internal string Action => Order != null ? "ORDER_SOURCE_REQUEST" :
        Preview != null ? "ORDER_SOURCE_PREVIEW" : IntentId.HasValue ? "CANCEL_INTENT" : "PREPARE_INTENT";
    internal string Route => $"/api/main/v1/quotations/{QuoteId:D}/" + (Order != null
        ? $"versions/{VersionNo}/order-source-requests" : IntentId.HasValue
        ? $"order-intents/{IntentId:D}/cancel" : Preview != null
            ? $"versions/{VersionNo}/order-source-preview" : $"versions/{VersionNo}/order-intents");
}

internal sealed record QuoteIntentSubjectV1(Guid Tenant, Guid Environment, Guid QuoteId, Guid IntentId,
    long Revision, string IntentDigest);

internal sealed record QuoteOrderAbsenceV1(QuoteIntentSubjectV1 Subject, string Owner, Guid ProofId,
    string Version, string Digest, string State);

// 仅销售侧能在同一事务排除已创建、在途和未知订单，保护必须持续到提交。
internal interface IQuoteOrderAbsenceV1
{
    Task<QuoteOrderAbsenceV1?> Hold(CP6Context db, QuoteIntentSubjectV1 subject, CancellationToken ct);
}
