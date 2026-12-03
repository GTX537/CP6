namespace CP6.Core.Services.Wms.StockKernel;

// 记录新根出生时的事实。退回已有根只追加移动份额，不能用退回地点重建出生身份。
internal sealed record StockReceivedDimensionV1(
    FulfilmentRefV1 Product,
    ReturnStockTechnicalV1 Technical,
    ReturnStockOwnerV1 Owner,
    ReturnStockCodeV1 OriginPurpose,
    ReturnStockCodeV1 BaseUnit);

internal sealed record StockReceivedPoolV1(Guid SiteId, StockReceivedDimensionV1 Dimension);
internal sealed record StockSourceCanonicalV1(string Producer, string ExecutionKey);
internal sealed record StockReceivedIdentityV1(
    Guid TenantId,
    StockSourceCanonicalV1 Canonical,
    ReturnStockOccurrenceV1 Occurrence,
    string SourceLineKey,
    string SourceSetDigest,
    StockReceivedPoolV1 OriginPool,
    Guid WarehouseId,
    Guid LocationId,
    FulfilmentRefV1 SourceSnapshot,
    ReturnStockLotV1 Lot,
    FulfilmentRefV1? Serial);

internal static class StockReceivedIdentitiesV1
{
    // 只为来源成员集建立索引；原清单、命令正文和有业务顺序的回执明细保持原序。
    internal static string SourceSetDigest(ReturnStockManifestV1 manifest) => RmaFormalStoreV1.Digest(new
    {
        Schema = "Main.Wms.ReceivedSourceSet.v1",
        manifest.Parent,
        Parts = manifest.Parts.OrderBy(p => p.ClientLineKey, StringComparer.Ordinal).ToArray()
    });

    internal static IReadOnlyDictionary<Guid, StockReceivedIdentityV1> FromReceipt(Guid tenant, StockRmaPlanV1 plan)
    {
        var manifest = plan.Preparation.ExecutionManifest;
        if (tenant == Guid.Empty || manifest.PostingKind != "RECEIPT" || manifest.RequestedAction != "RECEIVE" ||
            manifest.Parent != plan.Preparation.StockPostingPlanRequest.Source || manifest.Parts.Length != plan.Lines.Length)
            throw RmaFormalStoreV1.Error("STOCK_RECEIPT_MANIFEST_MISMATCH");

        // 本入口的 part 是 WMS-IN 产生的原物理行 UUID，叶的三个业务键仍按来源原值保存。
        var parts = new Dictionary<Guid, ReturnStockPartV1>();
        var leaves = new HashSet<ReturnStockOccurrenceV1>();
        foreach (var part in manifest.Parts)
        {
            if (!Guid.TryParse(part.ClientLineKey, out var lineId) || lineId == Guid.Empty ||
                !parts.TryAdd(lineId, part) || !leaves.Add(part.Occurrence))
                throw RmaFormalStoreV1.Error("STOCK_RECEIPT_MANIFEST_MISMATCH");
        }

        var result = new Dictionary<Guid, StockReceivedIdentityV1>();
        var sourceSetDigest = SourceSetDigest(manifest);
        foreach (var item in plan.Lines)
        {
            var line = item.Line;
            var dimensions = item.Source.Dimensions;
            if (!parts.Remove(line.Input.LineId, out var part) ||
                part.Source != manifest.Parent || part.Occurrence.Producer != manifest.Parent.Producer ||
                !Guid.TryParse(part.Occurrence.OccurrenceKey, out var occurrence) || occurrence != line.Input.LineId ||
                part.Occurrence.EffectKey != "RECEIVE" || part.BaseUomRef != dimensions.BaseUomRef ||
                StockRmaPostingV1.Number(part.BaseQuantity) != StockRmaPostingV1.Number(line.Input.Quantity.Value) ||
                item.Source.OriginalMovementRef != null || item.Source.RootMap.Length != 0 ||
                dimensions.SiteId == Guid.Empty || line.Location.WarehouseId == Guid.Empty || line.Location.LocationId == Guid.Empty)
                throw RmaFormalStoreV1.Error("STOCK_RECEIPT_MANIFEST_MISMATCH");

            var received = new StockReceivedDimensionV1(dimensions.ProductRef, dimensions.TechnicalIdentity,
                dimensions.Owner, dimensions.OriginPurposeRef, dimensions.BaseUomRef);
            result.Add(line.Input.LineId, new(tenant, new(manifest.Parent.Producer, manifest.Parent.ExecutionKey),
                part.Occurrence, part.ClientLineKey, sourceSetDigest, new(dimensions.SiteId, received), line.Location.WarehouseId,
                line.Location.LocationId, item.Source.Reference, dimensions.Lot, dimensions.SerialRef));
        }
        return result;
    }
}
