using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptProviderV1
{
    // 批次只在全部订单披露完成后填入原件。IN、库存和质量回读共用这份证据，不能逐叶重入财务锁。
    private sealed record MoveReceipt : ReceiptAdmission
    {
        internal MoveReceipt(ReceiptAdmission held) : base(held) { }
        internal PostedGrant? Posted { get; set; }
    }

    internal async Task<ReceiptAdmission[]> HoldMoveReceiptsAsync(OperationsAccessV1 reader, ScopeAuthorizationFenceV1 fence,
        ScopeAuthorizationLeaseV1 lease, Guid[] receipts, CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || !fence.Owns(db)) throw BpUseScopeGate.Unproven();
        await fence.ValidateAsync(lease, ct);
        await RequireAction(reader.ActorId, "query", ct);
        var cut = await store.Capture(ct);
        var originals = new List<GoodsReceiptFrozenV1>();
        foreach (var id in receipts.Distinct().Order()) originals.Add(await LocateReceipt(lease, id, cut, ct));
        var orders = await po.HoldMoveOrdersAsync(originals.Select(r => r.PoId), reader.ActorId, store, ct);
        foreach (var arrival in originals.Select(r => r.ArrivalId).Distinct().Order()) await store.HoldArrival(arrival, ct);
        foreach (var receipt in originals) await store.HoldReceipt(receipt.Id, ct);

        var result = new List<ReceiptAdmission>();
        foreach (var original in originals)
        {
            var held = new MoveReceipt(new ReceiptAdmission(this, fence, lease, reader, original.Id, original.ArrivalId,
                orders[original.PoId]));
            await store.Hold(AdmissionAddress(held), () => Task.CompletedTask, ct);
            result.Add(held);
        }
        return result.ToArray();
    }

    internal async Task<Func<string, CancellationToken, Task>> DiscloseMoveReceiptsAsync(
        OperationsAccessV1 reader, ReceiptAdmission[] receipts, CancellationToken ct)
    {
        var batch = receipts.OfType<MoveReceipt>().ToArray();
        if (batch.Length == 0 || batch.Length != receipts.Length || batch.Any(r => !ReferenceEquals(reader, r.Reader)))
            throw Hidden();
        var ids = batch.Select(r => r.Receipt).ToArray();
        var checks = new List<Func<CancellationToken, Task>>();
        await Disclose(null, ct);
        return async (snapshot, t) =>
        {
            await Disclose(snapshot, t);
            foreach (var check in checks) await check(t);
        };

        async Task Disclose(string? snapshot, CancellationToken t)
        {
            await batch[0].Fence.ValidateAsync(batch[0].Lease, t);
            await po.DiscloseMoveOrdersAsync(batch.Select(r => r.Order), reader.ActorId,
                snapshot == null ? checks.Add : _ => { }, t);
            var cut = snapshot ?? await store.Capture(t);
            // 已提交查询会排除自写，不能因此漏掉同事务刚作废的叶。
            if (await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_pur_gr_v1.facts WHERE tenant_id={db.CurrentTenantId}
                  AND root_id=ANY({ids}) AND writer_xid=pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(t)) throw Hidden();
            foreach (var held in batch)
            {
                var (receipt, grant, facts) = await DisclosePostedFacts(held, reader.ActorId, _ => { }, t, cut);
                var current = ValidatePostedGrant(receipt, grant, facts);
                if (snapshot == null) held.Posted = current;
                else if (held.Posted == null || Hash(current) != Hash(held.Posted)) throw Hidden();
            }
        }
    }

    internal async Task<ReturnStockQualityV1> MoveQualityAsync(ReceiptAdmission admission, OperationsAccessV1 reader,
        Guid part, byte[] sourceBasis, CancellationToken ct)
    {
        await RequireReceiptAdmission(admission, reader.ActorId, ct);
        if (admission is not MoveReceipt { Posted: { } entry }) throw Hidden();
        var grant = entry.Grant;
        var posted = grant.StockLines.SingleOrDefault(l => Guid.TryParse(l.LineKey, out var id) && id == part);
        var inputs = grant.Posting.Data.GetProperty("lines").Deserialize<ReturnStockReceiptLineV1[]>(WireOptions);
        var line = inputs?.SingleOrDefault(l => Guid.TryParse(l.ClientLineKey, out var id) && id == part);
        if (posted == null || line?.QualityBasis is not { } basis || !Reference(basis.PolicyRef) ||
            !sourceBasis.AsSpan().SequenceEqual(RmaFormalStoreV1.Encode(posted.Allowance)) ||
            basis.PolicyRef != posted.QualityDecision || basis.Kind != (posted.QualityState switch
            {
                "PENDING" => "REQUIRES_INSPECTION",
                "RELEASED" => "EXPLICIT_SKIP",
                _ => throw Hidden()
            })) throw Hidden();
        return basis;
    }
}
