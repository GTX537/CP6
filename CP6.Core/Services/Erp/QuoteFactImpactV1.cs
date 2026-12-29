using CP6.Core.EFDbContext;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

// 报价侧的采用清单与停止影响随外层事务提交。首版在接受时显式登记，查空不能证明无订单。
// 真正的订单、配额、释放归销售转单。这里不接受客户端提供的订单清单。
internal sealed class QuoteFactImpactV1(CP6Context db, Guid environment, QuoteIssueStoreV1 vault)
{
    private const string Sources = "Main.Erp.QuoteSources.v1";
    private const string Impact = "Main.Erp.OrderSourceStopped.v1";
    private const string Contract = "QTN-SOURCES/1";
    private Guid Tenant => db.CurrentTenantId;
    internal sealed record Use(Guid OrderId, Guid ReceiptId, Guid AllocationId, string SourceDigest);
    internal sealed record Inventory(Guid Tenant, Guid Environment, Guid QuoteId, long VersionNo, Guid DecisionId,
        string FactDigest, long Revision, Use[] Orders);
    private sealed record Stopped(Guid Tenant, Guid Environment, Guid QuoteId, long VersionNo, Guid DecisionId,
        string FactDigest, Guid StopId, string StopDigest, Use Source);
    private static OrderPriceCorrectionException Incomplete() => Invalid("QUOTE_ADOPTIONS_UNPROVEN", 409);
    private static Guid Slot(Guid decision, long revision) =>
        new(System.Security.Cryptography.SHA256.HashData(Journal.Encode(new { Sources, decision, revision })).AsSpan(0, 16));

    private Inventory Initial(QuoteAcceptanceReceiptV1 first) =>
        new(Tenant, environment, first.QuoteId, first.VersionNo, first.DecisionId, first.Fact.Digest, 1, []);

    internal Task Begin(QuoteAcceptanceReceiptV1 first, CancellationToken ct) =>
        Append(Initial(first), first.RecordedBy, ct);

    internal async Task VerifyInitial(QuoteAcceptanceReceiptV1 first, CancellationToken ct)
    {
        if (Digest(await Read(first, ct, ownWrite: true)) != Digest(Initial(first))) throw Incomplete();
    }

    // 只提供报价决定的同步门。调用方还须在同一事务保护其他新交易条件。
    internal async Task<Inventory?> HoldCurrent(FormalQuoteStoreV1 store, QuoteAcceptanceReceiptV1 first, CancellationToken ct)
    {
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        await store.Hold("root", first.QuoteId, ct);
        var current = await vault.Control(first.QuoteId, first.VersionNo, false, ct);
        if (current is not { Status: "ACCEPTED" } || current.ETag != first.ControlTag ||
            (await store.LatestSeal(first.QuoteId, ct))?.Receipt.State.Version?.Digest != current.Digest) return null;
        var decisions = new QuoteAcceptanceStoreV1(db, environment, vault);
        if (await decisions.Decision(first.QuoteId, first.VersionNo, ct) != first ||
            await decisions.Original(first.RecordedBy, first.CommandKey, ct) != first) throw Incomplete();
        return await Read(first, ct);
    }

    internal async Task Append(Inventory item, Guid actor, CancellationToken ct)
    {
        var slot = Slot(item.DecisionId, item.Revision);
        var proof = vault.Seal($"quote-sources/{slot:D}", item);
        await new Journal(db).Store(Sources, Contract, slot, actor, proof, Digest(item),
            [item.QuoteId, environment, item.DecisionId], new { item.Revision, item.FactDigest, item.VersionNo }, ct);
    }

    internal async Task<Inventory> Read(QuoteAcceptanceReceiptV1 first, CancellationToken ct, bool ownWrite = false)
    {
        var count = await db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={Tenant} AND owner={Sources} AND object_ids[1]={first.QuoteId}
              AND object_ids[2]={environment} AND object_ids[3]={first.DecisionId}
            """).SingleAsync(ct);
        var journal = new Journal(db);
        Inventory? prior = null;
        for (long n = 1; n <= count; n++)
        {
            var slot = Slot(first.DecisionId, n);
            var row = ownWrite ? await journal.Read(Sources, slot, ct) : await journal.ReadCommitted(Sources, slot, ct);
            if (row?.Input == null || row.Contract != Contract || row.State != "COMMITTED" ||
                row.Digest != Journal.Digest(row.Input) || !row.Objects.SequenceEqual(new[] { first.QuoteId, environment, first.DecisionId }))
                throw Incomplete();
            var item = vault.Open<Inventory>($"quote-sources/{slot:D}", row.Input);
            if (item.Orders == null || item.Orders.LongLength != n - 1 ||
                item != (Initial(first) with { Revision = n, Orders = item.Orders }) ||
                !Journal.Encode(Digest(item)).AsSpan().SequenceEqual(row.Result) ||
                prior != null && !prior.Orders.SequenceEqual(item.Orders.Take(prior.Orders.Length)) ||
                item.Orders.Any(o => o.OrderId == Guid.Empty || o.ReceiptId == Guid.Empty || o.AllocationId == Guid.Empty ||
                    !Hash(o.SourceDigest)) || item.Orders.Select(o => o.OrderId).Distinct().Count() != item.Orders.Length ||
                item.Orders.Select(o => o.ReceiptId).Distinct().Count() != item.Orders.Length ||
                item.Orders.Select(o => o.AllocationId).Distinct().Count() != item.Orders.Length)
                throw Incomplete();
            prior = item;
        }
        return prior ?? throw Incomplete();
    }

    internal async Task Record(Inventory set, QuoteActionReceiptV1 stop, CancellationToken ct, bool verify = false)
    {
        var journal = new Journal(db);
        foreach (var order in set.Orders)
        {
            var id = QuoteIssueStoreV1.Address(stop.DecisionId, order.OrderId);
            var item = new Stopped(Tenant, environment, set.QuoteId, set.VersionNo, set.DecisionId,
                set.FactDigest, stop.DecisionId, stop.DecisionDigest, order);
            var purpose = $"quote-stopped/{id:D}";
            if (!verify)
            {
                await journal.Store(Impact, "OrderSourceStopped/1", id, stop.RecordedBy, vault.Seal(purpose, item),
                    Digest(item), [set.QuoteId, environment, set.DecisionId, order.OrderId, stop.DecisionId],
                    new { action = "OrderSourceStopped", order.OrderId, stop.DecisionId, set.FactDigest }, ct);
            }
            else
            {
                var row = await journal.Read(Impact, id, ct);
                if (row?.Input == null || row.Contract != "OrderSourceStopped/1" || row.Actor != stop.RecordedBy ||
                    row.Digest != Journal.Digest(row.Input) || vault.Open<Stopped>(purpose, row.Input) != item ||
                    !row.Objects.SequenceEqual(new[] { set.QuoteId, environment, set.DecisionId, order.OrderId, stop.DecisionId }) ||
                    !Journal.Encode(Digest(item)).AsSpan().SequenceEqual(row.Result))
                    // 已经核实采用清单。提交前漏写影响须整笔回滚，不能误报为清单不明。
                    throw Invalid("TECHNICAL_RETRY", 503);
            }
        }
    }
}
