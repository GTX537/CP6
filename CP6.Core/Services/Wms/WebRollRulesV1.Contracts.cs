using System.Collections.Immutable;
using static CP6.Core.Services.Wms.RmaRangeSetV1;

namespace CP6.Core.Services.Wms;

// 仅供内部判定。调用方负责从各 Owner 取得原件、固定准确版本和复核当前授权。
internal static partial class WebRollRulesV1
{
    internal sealed record Scope(Guid TenantId, Guid EnvironmentId);
    internal sealed record Reference(string Owner, Guid Id, string Version, string Digest);
    internal sealed record Dimensions(Reference Product, Reference Technical, Reference Owner, ReturnStockCodeV1 BaseUom);
    internal sealed record Measure(decimal Value, string Unit);
    internal sealed record PaperData(string Grade, decimal BasisWeight);
    internal sealed record Material(string Kind, string Specification, string Direction, PaperData? Paper);
    internal sealed record Profile(Reference Approval, string Kind, bool UniformWidth, Material Required,
        ReturnStockCodeV1 BaseUom, string WidthUom, int WidthScale, string LengthUom, int LengthScale, string MappingOwner);

    // 本段只接受一个原 IN 行产生的完整 Root。区间是库存数量份额，不代表卷上的米位。
    internal sealed record Source(Scope Scope, string Producer, string PhysicalKey, Reference Receipt,
        string LineKey, Guid MovementId, Guid RootId, Dimensions Dimensions, decimal Quantity);
    internal sealed record Identity(Guid RollId, Source Source, Reference Purpose, Profile Profile, Reference Mapping,
        Material Material, Measure Width, Measure OriginalLength, Measure? Threshold, Guid MeasurementCut,
        DateTimeOffset MeasuredAt);
    internal sealed record LengthMap(Identity Subject, ImmutableArray<Segment> Spans, string Distribution,
        string Coverage, ReturnStockCodeV1 BaseUom, string LengthUom, decimal Numerator, decimal Denominator);

    internal sealed record Demand(Scope Scope, Guid CutId, Reference DemandRef, Reference Purpose, Reference Rule,
        Guid LocationId, Dimensions Dimensions, Reference Profile, Material Material, Measure Width, Measure Length,
        bool AllowSlit);
    internal sealed record Stock(decimal Quantity, ImmutableArray<Segment> Spans);

    // 整组事实取自同一请求和切点。可用份额来自 Stock，不由本地余长或预留推算。
    internal sealed record Current(Demand Request, Identity Subject, Guid LocationId, Stock? Physical, Stock? Free,
        bool? Authorized, bool? SourceVerified, bool? ApprovalCurrent, bool? QualityAllowed, bool? LocationAllowed,
        bool? OwnerAllowed, bool? TechnicalAllowed);

    internal abstract record Intake(Guid RollId);
    internal sealed record Observation(Guid RollId, Measure? ObservedLength) : Intake(RollId);
    internal sealed record Exact(Guid RollId, Identity Identity, Source? Inbound, LengthMap? Map, Current? Facts)
        : Intake(RollId);
    internal sealed record Balance(decimal OriginalM, decimal Physical, decimal RemainingM, decimal Available,
        decimal AvailableM, string State);
    internal sealed record Selection(Demand Request, Identity Identity, decimal Numerator, decimal Denominator,
        ImmutableArray<Segment> Mapped, ImmutableArray<Segment> Physical, ImmutableArray<Segment> Free);
    internal sealed record Decision(Guid RollId, string Status, string Reason, Measure? ObservedLength = null,
        Identity? Identity = null, decimal? WidthMm = null, Balance? Balance = null, Selection? Selection = null,
        bool RequiredSlit = false);
}
