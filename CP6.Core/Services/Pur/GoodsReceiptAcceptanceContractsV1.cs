using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Wms;

namespace CP6.Core.Services.Pur;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GrQualityInputV1(
    [property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid TaskId,
    [property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid OriginalId,
    [property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid MessageId, JsonElement Envelope);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GrStockInputV1([property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid TaskId,
    [property: JsonConverter(typeof(GoodsReceiptRequestIdV1))] Guid MessageId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GrApplyV1(string Heads);

public sealed record GrIngressV1(Guid ReceiptId, Guid PartId, Guid MessageId, Guid OriginalId, string State);
public sealed record GrAcceptanceResultV1(Guid RequestKey, Guid ReceiptId, string Tag, string Heads,
    Guid ApplicationId, string State);
public sealed record GrAcceptanceRegistrationV1(Guid RequestKey, Guid ReceiptId, string Tag, string Heads,
    string Registration, GrAcceptanceResultV1? Result);
public sealed record GrAcceptanceLineV1(Guid PartId, string Effective, string Unit, Guid? TaskId,
    Guid? DecisionId, string Professional, string Stock, string? Accepted, string? Rejected, string? Hold, string? Pending,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ConversionError = null);
public sealed record GrAcceptanceViewV1(Guid ReceiptId, string RequiredScope, string? ProjectedScope, string ScopeTag,
    string Tag, string Heads, Guid? ApplicationId, Guid? TargetApplicationId, string Professional, string Commercial, string Stock, string Po,
    string? Accepted, string? PoAccepted, string? Available, GrAcceptanceLineV1[] Lines);
public sealed record GrAcceptanceSourceV1(Guid PartId, Guid TaskId, Guid OriginalId, ReturnStockWireSourceV1 Source,
    IqcScopeProofV1 Proof, string Stream, string Epoch, long Sequence, string SemanticDigest, string EnvelopeDigest);
public sealed record GrAcceptancePartV1(Guid PartId, Guid LineId, Guid ScheduleId, Guid PortionId,
    FulfilmentRangeV1 ArrivalRange, ReturnStockCodeV1 Unit, ReturnStockCodeV1 OrderUnit,
    string OriginalQuantity, string OrderQuantity, Guid RootId, GoodsReceiptLineScopeV1 Scope,
    GrAcceptanceSourceV1? Source, IqcSegmentV1[] Segments, string Accepted, string Rejected, string Hold, string Pending);
public sealed record GrAcceptanceFactV1(Guid Id, Guid ReceiptId, Guid PoId, Guid PoRevisionId, Guid StockOperation,
    long Revision, Guid? PreviousId, string ScopeVersion, string ScopeTag, string Heads, GrAcceptancePartV1[] Lines);
public sealed record GrSupplyAcceptanceV1(string State, string Cut, GrAcceptanceFactV1? Fact, string? Available);
public sealed record GrScopeSetV1(Guid ReceiptId, string Version, string ScopeTag, GoodsReceiptLineScopeV1[] Lines);
// Segments 按采购单位的原叶坐标，Inspected 按检验总体的坐标。
internal sealed record GrVerifiedDecisionV1(GrAcceptanceSourceV1 Source, IqcSegmentV1[] Segments, IqcSegmentV1[] Inspected,
    bool Discrete, IqcFrozenTaskV1 Task, GoodsReceiptProviderV1.StockScope? Trace);
internal sealed record GrClaimV1(Guid ReceiptId, long Epoch, Guid ActorId);
