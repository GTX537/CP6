using System.Text.Json.Serialization;
using CP6.Core.Services.Wms.StockKernel;

namespace CP6.Core.Services.Wms;

public sealed record AnalyticsScopeV1(Guid TenantId, Guid ActorId, string Revision, Guid? ReportId, string? Digest);

// 用途只能来自本人有权回读的完整库存问题。原始收货用途不是本次评估的授权。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AnalyticsUseV1(Guid CutId, string Revision, StockRequestedUseV1 RequestedUse,
    Guid[] PoolIds, string[] Evaluations);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AnalyticsRequestV1(string Definition, string Mode, Guid[] PoolIds,
    [property: JsonRequired] DateTimeOffset? AsOf, [property: JsonRequired] Guid? OriginalOperationId,
    [property: JsonRequired] AnalyticsUseV1? Context);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AnalyticsExportRequestV1(Guid ReportId, string Format);

public sealed record AnalyticsRegistrationV1<T>(Guid OperationId, string Resource, T Body, string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null);

// 仅在原件读取事务通过提交终检后交给控制器，不能由任意业务异常推断。
public sealed class AnalyticsReportRejectedExceptionV1(AnalyticsRegistrationV1<AnalyticsRequestV1> decision)
    : InvalidOperationException(decision.Reason)
{
    public AnalyticsRegistrationV1<AnalyticsRequestV1> Decision { get; } = decision;
}

public sealed record AnalyticsRowV1(Guid PoolId, string Warehouse, string? Location, string Product, string Lot,
    string Owner, string? OwnerCode, string? Unit, string? UnitVersion, string Position, string? Account,
    string? Quantity, string? Allocated, string? Free, string FreeState, string? QuantityReason,
    string? ControlReason, string? Value, string? Currency, string? ValueReason);

public sealed record AnalyticsTotalV1(string Owner, string? OwnerCode, string Unit, string UnitVersion,
    string Position, string? Quantity, string? Reason);

public sealed record AnalyticsEvidenceV1(Guid PoolId, string Kind, string Owner, string Id, string Version,
    string Digest, string Schema, string DigestDomain, string? LegId, string? OppositeLegId, string? ReversesLegId,
    string? Position, string? SignedQuantity, DateTimeOffset? EffectiveAt, ReturnStockSpanV1[] Ranges,
    Guid? RootId = null, StockNativeSourceHeadV1? NativeHead = null, StockSourceClaimV1? Claim = null,
    string? Account = null, string? LineKey = null, Guid? MovementId = null, string? ExecutionKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReportOccurrenceV2? Occurrence = null);

public sealed record ReportOccurrenceV2(string Schema, string Kind, string Mode, string Producer,
    string OccurrenceDigest, string EffectDigest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceKind = null);

public sealed record AnalyticsCardV1(string Metric, string Warehouse, Guid? SiteId, string? LocalDate,
    string? CalendarRevision, int? Count, int? Unresolved, string? Reason, string? MembershipDigest);

public sealed record AnalyticsPageV1(Guid OperationId, AnalyticsRequestV1 Request, string State, string Digest,
    StockSourceManifestV1 Source, DateTimeOffset AsOf, string Consistency, string[] Reasons,
    int TotalRows, int TotalEvidence, int Offset, Guid? NextCursor, AnalyticsRowV1[] Rows, AnalyticsTotalV1[] Totals,
    AnalyticsEvidenceV1[] Evidence, AnalyticsCardV1[] Cards, DateTimeOffset? CardsObservedAt, string CardsDefinition,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WarehouseAnalysisV2? Analysis = null);

public sealed record AnalyticsExportV1(Guid OperationId, Guid ReportId, string ReportDigest, string Format,
    int RowCount, long ByteCount, string Sha256, DateTimeOffset ExpiresAt);

// 仅从受信任的宿主配置读取站点日历。未装配或映射不唯一时不猜测租户时区。
public sealed class AnalyticsCalendarsV1
{
    public AnalyticsCalendarV1[] Sites { get; set; } = [];
}

public sealed record AnalyticsCalendarV1(Guid TenantId, Guid SiteId, string TimeZone, string Revision);

public sealed record AnalyticsResponseV1(int Code, object Data, string Proof)
{
    public static AnalyticsResponseV1 Create(object data) =>
        new(0, data, StockPlanContractV1.Digest("WMS-ANALYTICS-RESPONSE/1", data));
}
