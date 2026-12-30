using System.Globalization;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;

namespace CP6.Core.Services.Pur;

public sealed record GrAllocationSliceV1(Guid PartId, Guid RootId, Guid LineId, Guid ScheduleId, Guid PortionId,
    ReturnStockCodeV1 Unit, FulfilmentRangeV1 Range, FulfilmentRangeV1 ArrivalRange, FulfilmentRefV1? Decision);

public sealed record GrAllocationManifestV1(Guid ReceiptId, Guid PoId, Guid PoRevisionId, Guid StockOperation,
    string Kind, long Revision, string ScopeVersion, string ScopeTag, FulfilmentRefV1 Fact, GrAllocationSliceV1[] Slices);

public sealed partial class GoodsReceiptAcceptanceV1
{
    // 清单按不可变版本读取。实收依据原有效段，验收仅取有专业证明的接受段，二者均不重新编号。
    public async Task<GrAllocationManifestV1> ManifestAsync(Guid id, string kind, long version, CancellationToken ct)
    {
        if (kind == "ACCEPTANCE")
        {
            var fact = await FactAsync(id, version, ct);
            var slices = fact.Lines.SelectMany(l => l.Segments.Where(s => s.Quality == "ACCEPTED")
                .Select(s => new GrAllocationSliceV1(l.PartId, l.RootId, l.LineId, l.ScheduleId, l.PortionId, l.Unit,
                    new(s.From, s.To), l.ArrivalRange, l.Source?.Proof.DecisionRef ?? throw Conflict()))).ToArray();
            return new(id, fact.PoId, fact.PoRevisionId, fact.StockOperation, kind, fact.Revision, fact.ScopeVersion,
                fact.ScopeTag, Original(fact.Id, "1", fact), slices);
        }
        return await Execute(t => Visit(null, async (reader, _, token) =>
        {
            await Disclose(reader, id, token);
            if (kind != "RECEIPT") throw Missing();
            var receipt = await purchase.ReadScopeVersion(reader, id, version, token);
            return ReceiptManifest(receipt, version);
        }, t), ct);
    }

    private static GrAllocationManifestV1 ReceiptManifest(GoodsReceiptViewV1 receipt, long version)
    {
        var lines = receipt.Parts.OrderBy(p => p.Id).SelectMany(part =>
        {
            var amount = receipt.Amounts.Single(a => a.PartId == part.Id);
            var effective = receipt.Scope.Single(s => s.PartId == part.Id).Effective;
            return effective.Select(range => new GrAllocationSliceV1(part.Id, amount.PhysicalRoot ?? throw Missing(),
                part.PoLineId, part.ScheduleId, part.PortionId, amount.CoordinateUnit, range, part.ArrivalRange, null));
        }).ToArray();
        var reference = Original(receipt.Id, version.ToString(CultureInfo.InvariantCulture),
            new { receipt.Id, receipt.PoRevisionId, receipt.StockOperation, receipt.ScopeTag, lines });
        return new(receipt.Id, receipt.PoId, receipt.PoRevisionId, receipt.StockOperation ?? throw Missing(),
            "RECEIPT", version, receipt.ScopeVersion, receipt.ScopeTag, reference, lines);
    }
}
