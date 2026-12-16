using System.Text.Json.Serialization;

namespace CP6.Core.Services.Plan;

/// <summary>按准确冻结策略、单位及半开地平线固定查询。来源采用前只允许解释。</summary>
public sealed record SupplyWindowV1(Guid TenantId, ItemPlanningPolicyScopeV1 Scope, Guid PolicyVersion,
    Guid Control, DateTimeOffset At, DateTimeOffset Until);

public sealed record SupplyNativeV1(string Owner, Guid ObjectId, Guid LineId, int? Version);

public sealed record SupplyPeggingV1(Guid RunId, Guid DemandId,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] decimal Quantity);

/// <summary>原单位下的半开份额区间。Previous 是同源版本前驱，Parent 是跨阶段被替代的确切代表。</summary>
public sealed record SupplyFactV1(SupplyNativeV1 Native, Guid Lineage, string Stage, string Semantics,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] decimal Quantity,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] decimal Offset,
    Guid UnitId, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, DateTimeOffset AvailableAt, string Eligibility,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] decimal? Protected,
    SupplyNativeV1? Parent = null, Guid? TransferProof = null, SupplyNativeV1? Previous = null, SupplyPeggingV1? Pegging = null);

/// <summary>仅由可信来源适配器提交。水位从一开始连续，完整空页显式声明空集。</summary>
internal sealed record SupplySourcePageV1(SupplyWindowV1 Window, string Owner, Guid QueryId, long Watermark,
    int Ordinal, int Count, SupplyFactV1[] Facts);

internal sealed record SupplyCaptureV1(Guid OperationId, SupplyWindowV1 Window, int PageSize);
internal sealed record SupplyObservationV1(SupplySourcePageV1 Page, DateTimeOffset ReceivedAt, string Digest,
    bool NativeConflict = false);

public sealed record SupplyReceiptV1(Guid OperationId, Guid Id, string Kind, string State, Guid PolicyVersion, string Digest);
public sealed record SupplyWatermarkV1(string Owner, long Watermark, int Pages, int Expected, Guid? QueryId);
public sealed record SupplyPageRefV1(string Owner, long Watermark, Guid QueryId, int Ordinal, int Count,
    string Digest, DateTimeOffset ReceivedAt);

public sealed record SupplyRowV1(SupplyFactV1 Fact, DateTimeOffset ReceivedAt,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] decimal Remaining,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] decimal Eligible)
{
    public SupplyFactV1[] Replaces { get; init; } = [];
    public bool GrantsReservation => false;
}

internal sealed record SupplyCutV1(Guid Id, SupplyWindowV1 Window, string ItemCd, int PageSize, string Frontier,
    SupplyWatermarkV1[] Watermarks, SupplyPageRefV1[] SourcePages, SupplyRowV1[] Rows, string[] Reasons)
{
    public string State => Reasons.Length == 0 ? "COMPLETE" : "UNKNOWN";
}

public sealed record SupplyPageV1(Guid CutId, string View, SupplyWindowV1 Window, string ItemCd, int Ordinal,
    int PageCount, string CutDigest, string PageDigest, string State, string Current, string? Total,
    SupplyWatermarkV1[] Watermarks, SupplyPageRefV1[] SourcePages, SupplyRowV1[] Rows, string[] Reasons)
{
    public string Adoption => "UNPROVEN";
    public bool ExecutionPermit => false;
}
