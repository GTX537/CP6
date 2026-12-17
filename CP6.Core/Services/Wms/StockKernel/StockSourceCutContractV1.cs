using System.Text.Json.Serialization;

namespace CP6.Core.Services.Wms.StockKernel;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StockSourceCutRequestV1(
    [property: JsonRequired] Guid CutId,
    [property: JsonRequired] Guid[] PoolIds,
    [property: JsonRequired] StockRequestedUseV1? RequestedUse,
    int PageSize = 50, Guid? PreviousCutId = null, string Evaluation = "CURRENT", DateTimeOffset? EffectiveAt = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StockRequestedUseV1([property: JsonRequired] string Action,
    [property: JsonRequired] ReturnStockCodeV1 PurposeRef, [property: JsonRequired] FulfilmentRefV1? DemandRef,
    [property: JsonRequired] FulfilmentRefV1? TechnicalRequirementRef);

public sealed record StockNativeSourceHeadV1(FulfilmentRefV1 NativeRef, string Schema, string DigestDomain,
    string Stream, string Frontier);

public sealed record StockSourcePoolV1(string Warehouse, string Location, string Product, string Lot,
    string OwnerType, string? OwnerCode, string? BaseUnit, ReturnStockCodeV1? BaseUomRef, string? BookPhysical, string? BookAllocated,
    string BookCoverage, StockAvailabilityV1 Availability);

public sealed record StockSourceRootV1(Guid RootId, ReturnStockDimensionsV1 Dimensions, FulfilmentRefV1 Source,
    Guid OriginalId, string OriginalOwner, string LineKey);

public sealed record StockSourceSliceV1(ReturnStockSpanV1 Span, StockSourceControlV1[] Controls,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ControlCoverage = null);
public sealed record StockSourceControlV1(Guid SubjectId, Guid BindingId, string State);
public sealed record StockSourceRestrictionV1(string Kind, StockNativeSourceHeadV1 Head, ReturnStockSpanV1[] Spans);

public sealed record StockSourceClaimV1(Guid ClaimId, string Revision, string Granted, string Unbacked,
    string ReservedUnallocated, string AllocatedUnpicked, string PickedNotIssued, string ConsumedNet, string ReleasedNet);

// 非库位腿只有账腿身份，不占用库位流水号和池序列。新增字段为空时保留旧切点的原始摘要。
public sealed record StockSourceMovementV1(Guid? MovementId, string? Sequence, Guid OriginalId, string OriginalOwner,
    string Producer, string ExecutionKey, string WriteKind, string ResultDigest, string DimensionDigest,
    string? LineKey, int? Ordinal, string? LegKind, string? SignedQuantity, string? UnitDigest,
    DateTime TransactionAt, string? UnitPrice, ReturnStockSpanV1[] RootRanges,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LegId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OppositeLegId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AccountDigest = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? EffectiveAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReversesLegId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EffectiveCoverage = null);

public sealed record StockSourceFactV1(Guid PoolId, string Kind, StockSourcePoolV1? Pool = null,
    StockSourceRootV1? Root = null, StockSourceSliceV1? Slice = null, StockSourceRestrictionV1? Restriction = null,
    StockSourceClaimV1? Claim = null, StockSourceMovementV1? Movement = null);

public sealed record StockSourcePoolFrontierV1(Guid PoolId, string? Sequence, Guid? MovementId, string? RowVersion);

public sealed record StockSourceManifestV1(Guid CutId, Guid AnchorPoolId, Guid[] PoolIds, Guid? PreviousCutId,
    StockRequestedUseV1? RequestedUse, string Evaluation, DateTimeOffset? EffectiveAt, string Schema, string DigestDomain,
    DateTimeOffset ObservedAt, StockSourcePoolFrontierV1[] NativeFrontier, string Coverage, string? Reason, int FactCount, int PageSize,
    string ContentDigest);

public sealed record StockSourcePageV1(StockSourceManifestV1 Manifest, int Index, Guid? Cursor, Guid? NextCursor,
    StockSourceFactV1[] Facts, string Digest, string Status)
{
    public const string Schema = "WMS-STOCK-QUERY-1";
    public const string DigestDomain = "STK-SOURCE-CUT/1";
    private const string PageDomain = "STK-SOURCE-CUT-PAGE/1";

    internal static string Content(StockSourceManifestV1 manifest, IEnumerable<StockSourceFactV1> facts) =>
        StockPlanContractV1.Digest(DigestDomain, new
        {
            manifest.Schema, manifest.PoolIds, manifest.RequestedUse, manifest.Evaluation, manifest.EffectiveAt,
            manifest.NativeFrontier, manifest.Coverage, manifest.Reason, Facts = facts
        });

    internal string CalculateDigest() =>
        StockPlanContractV1.Digest(PageDomain, new { Manifest, Index, Cursor, NextCursor, Facts, Status });

    // 消费者使用首个可信响应的 manifest 校验整条分页链，单张末页不能证明全集。
    public static bool IsComplete(StockSourceManifestV1 manifest, IEnumerable<StockSourcePageV1> pages) =>
        manifest is { Coverage: "COMPLETE" } && HasAllPages(manifest, pages);

    // 实物可重述而历史限制未知时，仍可独立验证逐页原件。页齐不表示用途可用量已获证明。
    public static bool HasAllPages(StockSourceManifestV1 manifest, IEnumerable<StockSourcePageV1> pages)
    {
        if (manifest is not { Schema: Schema, DigestDomain: DigestDomain, Coverage: "COMPLETE" or "UNKNOWN", PageSize: > 0, FactCount: > 0 })
            return false;
        var count = (manifest.FactCount - 1) / manifest.PageSize + 1;
        var collected = pages.Take(count + 1).ToArray();
        if (collected.Length != count) return false;

        var expected = StockPlanContractV1.Digest(PageDomain, manifest);
        var status = manifest.Coverage == "COMPLETE" && count > 1 ? "PARTIAL" : manifest.Coverage;
        var cursors = new HashSet<Guid>();
        Guid? cursor = null;
        for (var index = 0; index < collected.Length; index++)
        {
            var page = collected[index];
            var last = index == collected.Length - 1;
            var expectedSize = last ? manifest.FactCount - index * manifest.PageSize : manifest.PageSize;
            if (StockPlanContractV1.Digest(PageDomain, page.Manifest) != expected || page.Index != index ||
                page.Cursor != cursor || page.Facts.Length != expectedSize || page.Digest != page.CalculateDigest() ||
                page.Status != status || last != (page.NextCursor is null) ||
                page.NextCursor is { } next && (next == Guid.Empty || !cursors.Add(next)))
                return false;
            cursor = page.NextCursor;
        }

        return Content(manifest, collected.SelectMany(page => page.Facts)) == manifest.ContentDigest;
    }
}

public interface IStockSourceCutReaderV1
{
    Task<StockSourcePageV1> CaptureSourceCutAsync(StockSourceCutRequestV1 request, CancellationToken ct = default);
    Task<StockSourcePageV1> ReadSourceCutAsync(Guid cutId, Guid anchorPoolId, Guid? cursor = null,
        CancellationToken ct = default);
    Task<StockSourcePageV1> ReadExactSourceCutAsync(Guid cutId, Guid anchorPoolId, StockSourcePoolFrontierV1[] vector,
        Guid? cursor = null, CancellationToken ct = default);
}
