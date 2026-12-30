using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

internal sealed record ReceiptCommercialLineV1(string Legal, string Currency, Guid Revision, Guid Release,
    Guid Line, Guid Schedule, PoSourcePart Share, string OriginalDigest, string TermsDigest);
internal sealed record InventoryReceiptLineV1(GoodsReceiptDiscoveryLeafV1 Leaf, ReceiptCommercialLineV1 Commercial,
    FulfilmentRefV1 Grant, ReturnStockPartV1 Manifest, ReturnStockReceiptLineV1 Input,
    string Numerator, string Denominator, FulfilmentRefV1 ConversionBasis);

public sealed partial class GoodsReceiptProviderV1
{
    // 只在取得采购、Stock、IN 原锁并完成同一许可披露后，按原 GR 叶解出商业份额与换算。
    internal async Task<InventoryReceiptLineV1> InventoryLine(ReceiptAdmission held, OperationsAccessV1 reader,
        Guid part, InboundOriginalResultV1 inbound, CancellationToken ct)
    {
        var posted = await ReadPostedGrantForAdmission(held, reader, ct, p =>
            p.Grant.Permit == inbound.RequestKey && p.Grant.StockPlan == inbound.StockPlanRef &&
            RmaFormalStoreV1.Digest(p.Stock) == RmaFormalStoreV1.Digest(inbound.StockResult)) ?? throw Hidden();
        var leaf = await ReadPostedLeafForAdmissionAsync(held, reader, part, ct);
        return await ResolveInventoryLine(posted, leaf, ct);
    }

    // 调用方已在同一读快照披露整单和原采购订单。许可与换算始终取首次实收，当前切片另按更正范围给出。
    internal async Task<InventoryReceiptLineV1> HandoffLine(OperationsAccessV1 reader, GoodsReceiptViewV1 view,
        Guid part, string cut, CancellationToken ct)
    {
        if (!reader.OwnsContext(db)) throw Hidden();
        var receipt = await ReceiptForRead(view.Id, reader.ActorId, cut, ct);
        var facts = await store.Facts(view.Id, cut, ct);
        if (View(receipt, facts).ScopeTag != view.ScopeTag) throw Hidden();
        var original = facts.Where(f => f.Kind != "VOID").ToArray();
        var grant = GoodsReceiptStoreV1.Read<StoredGrant>((original.SingleOrDefault(f => f.Kind == "GRANT") ?? throw Hidden()).Body);
        var posted = ValidatePostedGrant(receipt, grant, original);
        var leaf = PostedLeaves(posted, view).SingleOrDefault(l => l.Part.Id == part) ?? throw Hidden();
        return await ResolveInventoryLine(posted, leaf, ct);
    }

    private async Task<InventoryReceiptLineV1> ResolveInventoryLine(PostedGrant posted, GoodsReceiptDiscoveryLeafV1 leaf,
        CancellationToken ct)
    {
        var part = leaf.Part.Id;
        var commercial = await po.InventoryLine(posted.Receipt, leaf.Part, posted.Grant.PoRelease, ct);
        var manifest = posted.Grant.Manifest.Parts.SingleOrDefault(p => Guid.TryParse(p.ClientLineKey, out var id) && id == part)
            ?? throw Hidden();
        var line = posted.Grant.Posting.Data.GetProperty("lines").Deserialize<ReturnStockReceiptLineV1[]>(RmaFormalStoreV1.Json)!
            .SingleOrDefault(p => Guid.TryParse(p.ClientLineKey, out var id) && id == part) ?? throw Hidden();
        if (!MatchesPurchaseSource(leaf.Part.Source, manifest.Source) || manifest.Occurrence != leaf.Part.Occurrence ||
            manifest.InputUomRef != leaf.Part.Unit || line.SourceUse.AllowanceRef != manifest.AllowanceRef ||
            manifest.InputQuantity != leaf.Part.Quantity || posted.Grant.Manifest.OccurredAt != leaf.OccurredAt ||
            line.Dimensions.BaseUomRef != manifest.BaseUomRef || line.Destination.Kind != "LOCATION") throw Hidden();
        var conversion = line.SourceUse.ConversionRef is { } reference
            ? posted.Grant.Conversions.SingleOrDefault(c => c.Ref == reference && c.From == manifest.InputUomRef &&
                c.To == manifest.BaseUomRef) ?? throw Hidden() : null;
        if (conversion == null && manifest.InputUomRef != manifest.BaseUomRef) throw Hidden();
        return new(leaf, commercial, posted.Grant.Reference, manifest, line, conversion?.Numerator ?? "1",
            conversion?.Denominator ?? "1", conversion?.Ref ?? manifest.AllowanceRef);
    }
}

public sealed partial class PurchaseOrderCommercialOwner
{
    internal async Task<ReceiptCommercialLineV1> InventoryLine(GoodsReceiptFrozenV1 receipt, GoodsReceiptLeafV1 leaf,
        Guid release, CancellationToken ct)
    {
        var header = await Headers(committedOnly: true).SingleOrDefaultAsync(h => h.Id == receipt.PoId, ct) ?? throw Missing();
        if (header.Revision != receipt.PoRevisionId || header.Mode != "REAL" || header.Supplier != receipt.Supplier ||
            header.SiteKey != receipt.Site) throw Missing();
        var content = await ReceiptContentForAdmission(header, ct);
        var digest = RfqCommercialWire.Hash(Canonical(content));
        var issue = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_po_v1.events WHERE tenant_id={Tenant} AND po_id={receipt.PoId}
              AND revision_id={receipt.PoRevisionId} AND id={release} AND kind='PO_RELEASED'
              AND cp6_pur_gr_v1.committed_tuple(xmin)
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        var line = content.Lines.SingleOrDefault(l => l.Id == leaf.PoLineId) ?? throw Missing();
        var schedule = line.Schedules.SingleOrDefault(s => s.Id == leaf.ScheduleId) ?? throw Missing();
        var share = schedule.Portions.SingleOrDefault(p => p.EffectId == leaf.PortionId) ?? throw Missing();
        if (Parse<Release>(issue).Hash != digest || content.SiteKey != receipt.Site || content.SupplierKey != receipt.Supplier ||
            line.ItemKey != leaf.Item || schedule.UomCode != leaf.Unit.Id || share.Share.UomCode != leaf.Unit.Id ||
            decimal.Parse(share.Share.Quantity, CultureInfo.InvariantCulture) < InboundReceiptContractV1.Quantity(leaf.Quantity))
            throw Missing();
        return new(header.Legal, content.Currency, receipt.PoRevisionId, release, line.Id, schedule.Id, share,
            digest, RfqCommercialWire.Hash(Canonical(line)));
    }
}
