using System.Collections.Immutable;
using CP6.Core.Services.Wms.StockKernel;

namespace CP6.Core.Services.Wms;

// 仅供 Owner 内部传递已核对的读取结果。没有外部请求、交易行或位置编码到这些原件的转换。
internal sealed record SlottingScopeV1(Guid TenantId, Guid EnvironmentId, string WarehouseCd);
internal sealed record SlottingDimensionV1(StockRefV1 Product, StockRefV1 Technical, StockRefV1 Owner, StockRefV1 BaseUom);
internal sealed record SlottingFrequencyV1(string LineKey, SlottingDimensionV1 Dimension, long OutCount, string OutQuantity);
internal sealed record SlottingFrequencyCutV1(SlottingScopeV1 Scope, DateTimeOffset From, DateTimeOffset To,
    StockRefV1? SourceCut, StockRefV1? OccurrencePolicy, StockRefV1? CorrectionPolicy, string Coverage,
    ImmutableArray<SlottingFrequencyV1> Rows);
internal sealed record SlottingInputV1(SlottingScopeV1 Scope, Guid AnalysisId, Guid PlanId, DateTimeOffset From,
    DateTimeOffset To, SlottingFrequencyCutV1? Cut);

internal sealed record SlottingRankV1(SlottingFrequencyV1 Frequency, string PrefixCount, string Rank, string DimensionTotalQuantity);
internal sealed record SlottingBasisV1(SlottingScopeV1 Scope, Guid AnalysisId, Guid PlanId, DateTimeOffset From,
    DateTimeOffset To, StockRefV1 SourceCut, StockRefV1 OccurrencePolicy, StockRefV1 CorrectionPolicy);
internal sealed record SlottingAnalysisV1(string State, string Algorithm, string? TotalCount,
    ImmutableArray<SlottingRankV1> Rows, SlottingBasisV1? Basis, string? Digest);

internal sealed record SlottingPlaceV1(SlottingScopeV1 Scope, StockRefV1 LocationRef, StockRefV1? KindRef,
    StockRefV1? ConditionRef, bool Blocked);
internal sealed record SlottingStockV1(StockRefV1? Observation, SlottingDimensionV1 Dimension, SlottingPlaceV1 Source,
    ImmutableArray<StockSpanV1> Available);
internal sealed record SlottingCapacityV1(StockRefV1 TargetRef, StockRefV1 Domain, StockRefV1 Metric, StockRefV1 Unit,
    StockRefV1 Observation, string Mode, string? Free, string Required);
internal sealed record SlottingMoveV1(string LineKey, SlottingStockV1 Stock, SlottingPlaceV1 Target,
    ImmutableArray<StockSpanV1> Spans, ImmutableArray<SlottingCapacityV1> Capacities, string Reason);
internal sealed record SlottingOmissionV1(string LineKey, string Reason);
internal sealed record SlottingSelectionV1(ImmutableArray<SlottingMoveV1> Moves, ImmutableArray<SlottingOmissionV1> Omitted);
internal sealed record SlottingFrozenMoveV1(SlottingMoveV1 Selection, string Quantity);
internal sealed record SlottingDraftV1(SlottingScopeV1 Scope, Guid AnalysisId, Guid PlanId, StockRefV1 SourceCut,
    string AnalysisDigest, long Version, string? PreviousDigest, ImmutableArray<SlottingFrozenMoveV1> Moves,
    ImmutableArray<SlottingOmissionV1> Omitted, string Digest)
{
    public string State => "DRAFT_SELECTION";
    public bool PhysicalEffect => false;
}

internal sealed record SlottingPreviewV1(SlottingAnalysisV1 Analysis, SlottingDraftV1? Draft, string? Blocker);
