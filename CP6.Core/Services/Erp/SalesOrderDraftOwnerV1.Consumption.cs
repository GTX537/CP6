using System.Data.Common;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

public sealed partial class SalesOrderDraftOwnerV1
{
    private const string ConsumptionContract = "ORD-QTN-CONSUMPTION/1";
    internal sealed record QuoteConsumption(Guid OrderId, long EditingVersion, Guid AllocationId, Guid ReceiptId,
        string AllocationDigest, string SourceDigest, string FactSnapshotDigest, string DraftDigest, string OrderReceiptDigest);

    // 仅供销售确认编排在自身写事务中使用。此处只绑定原件，不变更有效版，不授予商业确认权限。
    internal async Task<QuoteConsumption> EnlistQuoteConsumption(DbTransaction caller, OrderWriteOwnerV1.DraftAccess access,
        QuoteOrderReceiptV1 expected, string expectedTag, CancellationToken ct)
    {
        OrderSourceFacts.RequireTransaction(db, caller);
        if (!access.OwnsWrite(db) || expected == null || expected.OrderId == Guid.Empty) throw BindingDenied();
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var id = expected.OrderId;
        var key = StorageKey(new(ConsumptionContract, id.ToString("D")));
        await Lock("command:" + key.ToString("D"), ct);
        await access.LocateOrder(id, ct);
        if ((await LoadRoot(id, ct)).Discarded) throw Missing();
        var origin = await LocateQuote(id, ct) ?? throw BindingDenied();
        var order = await ProtectOrder(access, id, origin, expectedTag, true, ct);
        var original = order.Allocation.Original;
        if (Digest(original) != Digest(expected)) throw BindingDenied();
        var proof = new QuoteConsumption(id, order.Head.HeadVersion, original.AllocationId, original.ReceiptId,
            original.AllocationDigest, original.SourceDigest, original.FactSnapshotDigest, Digest(order.Draft), Digest(original));
        var bytes = Journal.Encode(proof);
        var objects = new[] { id, proof.AllocationId, proof.ReceiptId };
        var prior = await journal.ReadCommitted(Owner, key, ct);
        if (prior == null)
            await journal.Store(Owner, ConsumptionContract, key, access.Actor, bytes, Digest(proof), objects,
                new { operation = "BIND_EXISTING_ALLOCATION", id, proof.EditingVersion, proof.AllocationId }, ct);
        async Task Verify(CancellationToken last)
        {
            OrderSourceFacts.RequireTransaction(db, caller);
            var row = await journal.Read(Owner, key, last);
            var head = await LoadRoot(id, last);
            if (row is not { Contract: ConsumptionContract, State: "COMMITTED" } || row.Actor != access.Actor ||
                !row.Objects.SequenceEqual(objects) || !Journal.Matches(row, bytes) ||
                !row.Result.SequenceEqual(Journal.Encode(Digest(proof))) ||
                !await HoldsSlot(origin.Intent, last) || head.HeadVersion != proof.EditingVersion ||
                head.Discarded || head.EditingVersion != head.HeadVersion || head.EffectiveVersion != null ||
                Digest(await SnapshotAt(id, head.HeadVersion, last)) != proof.DraftDigest ||
                Digest(await LoadQuote(id, null, last, order.Vault)) != Digest(order.Sale)) throw BindingDenied();
            var fact = order.Sale.Source.AcceptanceFact;
            var decisions = new QuoteAcceptanceStoreV1(db, origin.Environment, order.Vault);
            if (await decisions.Active(origin.Quote, last) != new QuoteAcceptanceStoreV1.Pointer(fact.Decision.DecisionId, fact.Current.Revision) ||
                await decisions.Disputed(origin.Quote, fact.Decision.VersionNo, last) ||
                !await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS (SELECT FROM cp6_quote_v1.allocations a
                      WHERE a.tenant_id={Tenant} AND a.order_id={id} AND a.allocation_id={proof.AllocationId}
                        AND a.quote_id={origin.Quote} AND a.receipt_id={proof.ReceiptId} AND a.digest={proof.AllocationDigest}
                        AND NOT EXISTS(SELECT FROM cp6_quote_v1.allocation_releases l
                          WHERE l.tenant_id=a.tenant_id AND l.allocation_id=a.allocation_id)) AS "Value"
                    """).SingleAsync(last)) throw BindingDenied();
        }
        await Verify(ct);
        access.AtCommit(Verify);
        return proof;
    }
}
