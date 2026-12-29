using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.Contracts.Wire;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.GoodsReceiptAcceptanceStoreV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptAcceptanceV1
{
    // 接受 IQC 的原始 GR 信封。任务、业务序列及原运输号由签发方定位，不能让投递者指定。
    public Task<GrIngressV1> IngestEnvelopeAsync(JsonElement envelope, CancellationToken ct) =>
        ReceiveQuality(async (reader, t) =>
        {
            if (envelope.ValueKind != JsonValueKind.Object || !envelope.TryGetProperty("decision", out var decision) ||
                decision.ValueKind != JsonValueKind.Object || !decision.TryGetProperty("messageId", out var transport) ||
                transport.ValueKind != JsonValueKind.String || !decision.TryGetProperty("decisionRef", out var reference) ||
                reference.ValueKind != JsonValueKind.Object || !reference.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.String) throw Error("GR_QUALITY_INPUT_INVALID", 400);
            var original = await iqc.CommercialDecision(reader, WireGuid(id.GetString()), t);
            return (new GrQualityInputV1(original.Task.Id, original.Delivery.Key, WireGuid(transport.GetString()), envelope), original);
        }, ct);

    public Task<GrIngressV1> IngestAsync(GrQualityInputV1 input, CancellationToken ct) =>
        ReceiveQuality(async (reader, t) => (input, await iqc.CommercialOriginal(reader, input.TaskId, input.OriginalId, t)), ct);

    private async Task<GrIngressV1> ReceiveQuality(Func<OperationsAccessV1, CancellationToken,
        Task<(GrQualityInputV1, GrInspectionOriginalV1)>> resolve, CancellationToken ct)
    {
        var result = await Execute(t => Visit("ingest.quality", async (reader, cut, token) =>
        {
            var (input, original) = await resolve(reader, token);
            var receipt = await purchase.ReadReceiptHistoryWithinOwnerAsync(reader, original.Task.Receipt, token);
            if (input.MessageId == Guid.Empty || input.Envelope.ValueKind != JsonValueKind.Object)
                throw Error("GR_QUALITY_INPUT_INVALID", 400);
            var raw = Encoding.UTF8.GetBytes(input.Envelope.GetRawText());
            if (raw.Length > MaxPurchaseBytes) throw Error("GR_QUALITY_INPUT_INVALID", 400);
            var authentic = MatchesEnvelope(input, original.Delivery.Body);
            var body = authentic ? original.Delivery.Body : raw;
            // 实收源暂不可见也保留已验真的信封。等待原因由重读当前原件区分，不覆盖不可变收件。
            var traces = receipt.StockOperation == null ? null : await purchase.ReadCommercialScopes(reader, receipt, cut, token);
            var state = receipt.StockOperation == null || !GoodsReceiptReductionV1.Matches(receipt, original.Source, original.Task,
                traces?.GetValueOrDefault(original.Task.Part)) ? "PENDING_SCOPE" :
                await CompleteChain(original, cut, false, token) ? "RECEIVED" : "GAP";
            var digest = Hash(new { input.TaskId, input.OriginalId, body });
            return await Store.Receive(reader.ActorId, Quality, new(receipt.Id, original.Task.Part, input.TaskId,
                input.MessageId, input.OriginalId, original.Slot, original.Decision.Sequence, state, body, digest),
                cut, authentic, token);
        }, t), ct);
        // 补链者会在本次续办中重读，不能用自身补包不断唤醒自己。
        if (resumeIdentity == null && result.State is not ("CONFLICT" or "ALIAS"))
            ResumeSignals?.Notify(db.CurrentTenantId, result.ReceiptId);
        return result;
    }

    internal static bool MatchesEnvelope(GrQualityInputV1 input, byte[] original)
    {
        try
        {
            var raw = Encoding.UTF8.GetBytes(input.Envelope.GetRawText());
            using var checkedInput = StrictJson.Parse(raw);
            var expected = JsonSerializer.Deserialize<JsonElement>(original, WireOptions);
            if (JsonSemanticEquality.AreEqual(input.Envelope, expected)) return true;
            // 唯一允许更换的载荷字段是与本次运输键相同的消息号。
            var root = JsonNode.Parse(raw);
            if (root?["decision"] is not JsonObject decision || decision["messageId"] is not JsonValue value ||
                !value.TryGetValue<string>(out var id) || id != input.MessageId.ToString("D")) return false;
            decision["messageId"] = input.OriginalId.ToString("D");
            return JsonSemanticEquality.AreEqual(JsonSerializer.SerializeToElement(root), expected);
        }
        catch (JsonException) { throw Error("GR_QUALITY_INPUT_INVALID", 400); }
    }

    public Task<GrIngressV1> ObserveStockAsync(GrStockInputV1 input, CancellationToken ct) =>
        Execute(t => Visit("ingest.physical", async (reader, cut, token) =>
        {
            var (task, history) = await iqc.StockHistoryAsync(db, reader, input.TaskId, token);
            var notice = await new StockIqcStoreV1(db, task.Environment).Received(input.MessageId, token);
            if (notice?.Task.Id != task.Id || history.Find(notice.Decision.Reference.Id) == null) throw Missing();
            var stock = await StockResult(reader, task, notice.Decision, token) ?? throw Missing();
            var body = GoodsReceiptStoreV1.Serialize(stock);
            return await Store.Receive(reader.ActorId, Stock, new(task.Receipt, task.Part, task.Id, input.MessageId,
                input.MessageId, Hash(new { task.Part, notice.Decision.Reference }), notice.Decision.Sequence,
                "RECEIVED", body, Hash(stock)), cut, true, token);
        }, t), ct);

    private async Task<StockIqcReceiptV1?> StockResult(OperationsAccessV1 reader, IqcFrozenTaskV1 task,
        IqcDecisionV1 decision, CancellationToken ct)
    {
        var stock = await reader.SourceAsync(OperationsOwnerV1.Stock, ct);
        var store = new StockIqcStoreV1(db, task.Environment);
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var pools = await store.Pools(task.StockRoot, cut, ct);
        if (pools.Length == 0) return null;
        await StockQuantityControlV1.RequireReadablePools(stock, pools, ct);
        var notice = await store.Received(decision.StockKey, ct);
        if (notice == null) return null;
        if (notice.Task.Id != task.Id || notice.Decision.Reference != decision.Reference) throw Missing();
        return (await store.Result(notice, cut, ct))?.Receipt;
    }

    public Task<GrIngressV1> IngressAsync(Guid message, CancellationToken ct) =>
        Execute(t => Visit(null, async (reader, cut, token) =>
        {
            var rows = await Store.Inbox(Quality, cut).Where(r => r.Message == message).ToArrayAsync(token);
            var stock = rows.Length == 0;
            if (stock) rows = await Store.Inbox(Stock, cut).Where(r => r.Message == message).ToArrayAsync(token);
            var row = rows.FirstOrDefault(r => r.State != "CONFLICT") ?? rows.FirstOrDefault() ?? throw Missing();
            var context = await Inspect(reader, row.Receipt, cut, token);
            if (stock)
            {
                var (task, history) = await iqc.StockHistoryAsync(db, reader, row.TaskId, token);
                var notice = await new StockIqcStoreV1(db, task.Environment).Received(message, token);
                if (notice?.Task.Id != task.Id || history.Find(notice.Decision.Reference.Id) == null ||
                    await StockResult(reader, task, notice.Decision, token) == null) throw Missing();
                return row.Ack;
            }
            var original = await iqc.CommercialOriginal(reader, row.TaskId, row.Original, token);
            return row.Ack with { State = rows.Any(r => r.State == "CONFLICT") ? "CONFLICT" :
                original.State != "DECIDED" ? "SUPERSEDED" : context.State };
        }, t), ct);

    private async Task<bool> CompleteChain(GrInspectionOriginalV1 head, string cut, bool includeHead, CancellationToken ct)
    {
        var rows = await Store.Inbox(Quality, cut).Where(r => r.Receipt == head.Task.Receipt && r.Part == head.Task.Part &&
            r.State != "ALIAS" && r.State != "CONFLICT").ToArrayAsync(ct);
        var decision = head.Decision;
        var reference = includeHead ? decision.Reference : decision.Previous;
        for (long n = decision.Sequence - (includeHead ? 0 : 1); n > 0; n--)
        {
            var message = IqcQualityNoticeV1.MessageId(decision.Stream, decision.Epoch, n, "GR");
            var item = rows.SingleOrDefault(r => r.Original == message);
            if (item == null || reference == null) return false;
            var delivery = GoodsReceiptStoreV1.Read<JsonElement>(item.Body).GetProperty("decision");
            var wire = delivery.GetProperty("decisionRef").Deserialize<FulfilmentRefV1>(WireOptions);
            if (item.Sequence != n || wire != IqcQualityNoticeV1.Wire(reference) ||
                item.Digest != Hash(new { item.TaskId, OriginalId = item.Original, body = item.Body })) throw Conflict();
            var prior = delivery.GetProperty("replacesDecisionRef").Deserialize<FulfilmentRefV1>(WireOptions);
            reference = prior == null ? null : new(prior.Owner, Guid.Parse(prior.Id), prior.Version, prior.Digest);
        }
        return reference == null;
    }

    private async Task<string> IngressState(Guid id, GrInspectionOriginalV1[] originals, string cut, CancellationToken ct)
    {
        foreach (var head in originals)
        {
            var rows = await Store.Inbox(Quality, cut).Where(r => r.Receipt == id && r.Slot == head.Slot).ToArrayAsync(ct);
            if (rows.Any(r => r.State == "CONFLICT")) return "CONFLICT";
            if (!rows.Any(r => r.Original == head.Delivery.Key && r.State != "ALIAS" &&
                r.Body.AsSpan().SequenceEqual(head.Delivery.Body))) return "PENDING";
            if (!await CompleteChain(head, cut, true, ct)) return "GAP";
        }
        return "RECEIVED";
    }
}
