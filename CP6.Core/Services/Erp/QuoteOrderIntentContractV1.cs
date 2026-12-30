using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteIntentLineV1(Guid LineId, string Unit, string RequestedQuantity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOrderIntentInputV1(string ClientIntentRef, QuoteIntentLineV1[] Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteIntentCancelInputV1(string Reason);

public sealed record QuoteOrderIntentReadV1(Guid QuoteId, long VersionNo, Guid OrderIntentId, long Revision,
    string State, string ETag, string ClientIntentRef, QuoteIntentLineV1[] Lines);

public sealed record QuoteIntentCommandV1(Guid CommandKey, string Action, QuoteOrderIntentReadV1 Intent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteOrderSourcePreviewV1? Preview = null);

internal sealed record QuoteIntentAttemptV1(Guid QuoteId, long? VersionNo, Guid? IntentId, Guid CommandKey,
    string? IfMatch, string? IntentIfMatch, QuoteOrderIntentInputV1? Prepare, QuoteIntentCancelInputV1? Cancel,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuoteOrderSourcePreviewInputV1? Preview = null)
{
    internal string Action => Preview != null ? "ORDER_SOURCE_PREVIEW" : IntentId.HasValue ? "CANCEL_INTENT" : "PREPARE_INTENT";
    internal string Route => $"/api/main/v1/quotations/{QuoteId:D}/" + (IntentId.HasValue
        ? $"order-intents/{IntentId:D}/cancel" : Preview != null
            ? $"versions/{VersionNo}/order-source-preview" : $"versions/{VersionNo}/order-intents");
}

internal sealed record QuoteIntentSubjectV1(Guid Tenant, Guid Environment, Guid QuoteId, Guid IntentId,
    long Revision, string IntentDigest);

internal sealed record QuoteOrderAbsenceV1(QuoteIntentSubjectV1 Subject, string Owner, Guid ProofId,
    string Version, string Digest, string State);

// 仅销售侧能在同一事务排除已创建、在途和未知订单，保护必须持续到提交。生产尚无提供方。
internal interface IQuoteOrderAbsenceV1
{
    Task<QuoteOrderAbsenceV1?> Hold(CP6Context db, QuoteIntentSubjectV1 subject, CancellationToken ct);
}
