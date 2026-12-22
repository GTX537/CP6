using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms;

public sealed partial class InboundReceiptProtocolV1
{
    // CLOSE_CALL 的事实标识与调用方原键不同。只从绑定原请求的已提交调用取封闭键。
    internal static (Guid? Key, string? Digest) PurchaseCloseKey(InboundRequestRowV1 row, InboundReceiptFactV1[] facts)
    {
        var call = Fact(facts, CloseCall)?.Read<OriginalCall>();
        if (call == null) return (null,null);
        if (row.SourceKind != "PURCHASE" || call.RequestRef != RequestRef(row) || call.Phase != "CLOSE" ||
            call.OriginalKey == Guid.Empty || call.CommandKey != call.OriginalKey || call.OriginalBody.Length == 0)
            throw Error("IN_CLOSE_CONFLICT", 409);
        return (call.OriginalKey, MainOwnerOperationJournalV1.Digest(call.OriginalBody));
    }

    public async Task<InboundOriginalResultV1> PreparePurchaseAsync(Guid receiptId, Guid permit, string? ifMatch,
        CancellationToken ct)
    {
        var source = PurchaseSource();
        var requestId = await RunPurchase(true, async (reader, token) =>
        {
            var row = await store.ByPurchase(receiptId, token);
            if (row != null)
            {
                await ReadPurchaseOriginal(reader, row, permit, source, token);
                return row.Id;
            }
            var request = await source.RegisterAuthorizedInboundWithinOwnerAsync(reader, this, receiptId, permit, ifMatch, token);
            return Guid.Parse(request.Id);
        }, ct);
        // 原调用先提交。随后准备事务只能采用已提交的收货信封和许可。
        return await RunPurchase(true, async (reader, token) =>
        {
            var row = await store.ById(requestId, token) ?? throw Hidden();
            var facts = await Facts(row, token);
            var original = await ReadOriginal(reader, row, facts, source, token);
            if (row.RequestKey != permit) throw Hidden();
            if (Fact(facts, Terminal) != null || Fact(facts, CloseCall) != null) return original;
            if (original.IntentRef != null) return original with { Status = "READY" };
            await source.RequirePurchasePreparationAsync(reader, receiptId, permit, ifMatch, token);
            return await PrepareWithinOwnerAsync(reader, requestId, source, token);
        }, ct);
    }

    public Task<InboundOriginalResultV1> PostPurchaseAsync(Guid receiptId, Guid permit, CancellationToken ct) =>
        RunPurchase(true, async (reader, token) =>
        {
            var source = PurchaseSource();
            var row = await store.ByPurchase(receiptId, token) ?? throw Hidden();
            if (row.RequestKey != permit) await ReadPurchaseOriginal(reader, row, permit, source, token);
            return await CommitWithinOwnerAsync(reader, row.Id, source, token);
        }, ct);

    public Task<InboundOriginalResultV1> QueryPurchaseAsync(Guid receiptId, Guid permit, CancellationToken ct) =>
        RunPurchase(false, async (reader, token) =>
        {
            var row = await store.ByPurchase(receiptId, token) ?? throw Hidden();
            return await ReadPurchaseOriginal(reader, row, permit, PurchaseSource(), token);
        }, ct);

    private async Task<InboundOriginalResultV1> ReadPurchaseOriginal(OperationsAccessV1 reader, InboundRequestRowV1 row,
        Guid permit, GoodsReceiptProviderV1 source, CancellationToken ct)
    {
        var result = await ReadOriginal(reader, row, await Facts(row, ct), source, ct);
        if (row.RequestKey != permit) throw Hidden();
        return result;
    }

    private GoodsReceiptProviderV1 PurchaseSource() =>
        sources?.Find("PURCHASE") as GoodsReceiptProviderV1 ?? throw Hidden();

    private async Task<T> RunPurchase<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> body,
        CancellationToken ct)
    {
        Task<T> Execute() => owner.ExecuteAsync(OperationsOwnerV1.Receipt, "query", write, body, ct,
            readOnlyAuthorityFence: !write, serializablePurchaseReceipt: true);
        try
        {
            return write ? await StockProfileExecutorV1.RetryPosting(Execute, ct) : await Execute();
        }
        catch (OrderPriceCorrectionException error) when (ReadHidden(error))
        {
            throw Hidden();
        }
    }
}
