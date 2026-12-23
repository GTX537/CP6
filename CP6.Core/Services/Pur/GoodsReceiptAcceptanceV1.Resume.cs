using CP6.Core.Services.Wms;
using System.Text.Json;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptAcceptanceV1
{
    // 唤醒消息与扫描均调用同一入口。补链只接收真实原包，不逐次应用已被替代的中间版本。
    public async Task<GrAcceptanceViewV1> ResumeAsync(Guid id, CancellationToken ct)
    {
        var view = await ReadAsync(id, ct);
        if (view.Commercial == "GAP")
        {
            var sources = await SourcesAsync(id, ct);
            foreach (var source in sources)
            {
                for (long n = 1; n < source.Sequence; ++n)
                {
                    var key = IqcQualityNoticeV1.MessageId(source.Stream, source.Epoch, n, "GR");
                    var original = await iqc.PriorCommercialDelivery(id, source.PartId, key, ct);
                    await IngestEnvelopeAsync(JsonSerializer.Deserialize<JsonElement>(original.Body), ct);
                }
            }
            view = await ReadAsync(id, ct);
        }
        if (view.Commercial is not ("READY" or "EMPTY_SCOPE")) return view;
        var claim = await ClaimAsync(id, ct);
        await ResumeClaimAsync(claim, view, ct);
        return await ReadAsync(id, ct);
    }

    internal Task<GrClaimV1> ClaimAsync(Guid id, CancellationToken ct) =>
        Execute(t => Visit("acceptance.apply", async (reader, _, token) =>
        {
            await Disclose(reader, id, token);
            await Receipts.HoldReceipt(id, token);
            return await Store.Claim(id, reader.ActorId, token);
        }, t), ct);

    internal Task<GrAcceptanceResultV1> ResumeClaimAsync(GrClaimV1 claim, GrAcceptanceViewV1 view, CancellationToken ct)
    {
        var key = GoodsReceiptWireV1.StableId(new { claim.ReceiptId, view.ScopeTag, view.Heads });
        return Apply(claim.ReceiptId, key, view.Tag, new(view.Heads), claim, ct);
    }
}
