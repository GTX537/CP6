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
    internal sealed record Event(Guid Tenant, Guid Environment, Guid QuoteId, long VersionNo, Guid DecisionId,
        Guid EventId, string PreviousDigest, QuoteAcceptanceFactV1 Fact, QuoteOrderImpactV1[] Orders,
        Guid RecordedBy, Guid CommandKey);
    private const string Events = "Main.Erp.QuoteFactImpact.v1";
    private const string OrderImpact = "Main.Erp.QuoteOrderImpact.v1";
    private const string Inbox = "Main.Erp.QuoteImpactInbox.v1";
    private const string EventContract = "AcceptanceFactImpact/1";
    private static Guid EventKey(Guid decision, long revision) =>
        new(System.Security.Cryptography.SHA256.HashData(Journal.Encode(new { Events, decision, revision })).AsSpan(0, 16));
    private sealed record OrderEffect(Guid EventId, Guid DecisionId, QuoteAcceptanceFactV1 Fact, QuoteOrderImpactV1 Order,
        string Knowledge);
    private sealed record Delivery(Event Original, string Disposition);
    private static string Knowledge(Event e) => e.Fact.Status == "PROVEN" ? "OWNER_REVALIDATION_REQUIRED" : "BLOCKED";
    internal static QuoteOrderImpactV1[] Orders(Inventory set) => set.Orders
        .Select(o => new QuoteOrderImpactV1(o.OrderId, o.ReceiptId, o.AllocationId, o.SourceDigest)).ToArray();

    internal async Task PublishCorrection(QuoteFactCorrectionReceiptV1 r, CancellationToken ct, bool verify = false)
    {
        var item = new Event(Tenant, environment, r.QuoteId, r.VersionNo, r.Fact.DecisionId, r.EventId,
            r.Request.Read.Fact.Digest, r.Fact, r.Request.Orders, r.RecordedBy, r.CommandKey);
        var journal = new Journal(db);
        var id = EventKey(item.DecisionId, r.Fact.Revision);
        var objects = new[] { item.QuoteId, environment, item.DecisionId, item.EventId };
        if (!verify)
            await journal.Store(Events, EventContract, id, r.RecordedBy, vault.Seal($"fact-impact/{id:D}", item),
                Digest(item), objects, new { action = "AcceptanceFactImpact", item.EventId, item.DecisionId, item.Fact.Revision }, ct);
        else if (Digest(await ReadEvent(id, ct, own: true)) != Digest(item)) throw Invalid("TECHNICAL_RETRY", 503);

        foreach (var order in item.Orders)
        {
            var address = QuoteIssueStoreV1.Address(id, order.OrderId);
            var purpose = $"fact-order/{address:D}";
            var effect = new OrderEffect(item.EventId, item.DecisionId, item.Fact, order, Knowledge(item));
            var refs = new[] { item.QuoteId, environment, item.DecisionId, order.OrderId, item.EventId };
            if (!verify)
                await journal.Store(OrderImpact, EventContract, address, r.RecordedBy, vault.Seal(purpose, effect),
                    Digest(effect), refs, new { action = "OrderSourceImpact", order.OrderId, item.DecisionId, item.Fact.Revision }, ct);
            else
            {
                var row = await journal.Read(OrderImpact, address, ct);
                if (row?.Input == null || row.Contract != EventContract || row.Actor != r.RecordedBy ||
                    row.Digest != Journal.Digest(row.Input) || vault.Open<OrderEffect>(purpose, row.Input) != effect ||
                    !row.Objects.SequenceEqual(refs) || !Journal.Encode(Digest(effect)).AsSpan().SequenceEqual(row.Result))
                    throw Invalid("TECHNICAL_RETRY", 503);
            }
        }
    }

    private async Task<Event?> ReadEvent(Guid id, CancellationToken ct, bool own = false)
    {
        var journal = new Journal(db);
        var row = own ? await journal.Read(Events, id, ct) : await journal.ReadCommitted(Events, id, ct);
        if (row == null) return null;
        if (row.Input == null || row.State != "COMMITTED" || row.Contract != EventContract ||
            row.Digest != Journal.Digest(row.Input)) throw Incomplete();
        var item = vault.Open<Event>($"fact-impact/{id:D}", row.Input);
        if (item.Tenant != Tenant || item.Environment != environment || item.Fact.DecisionId != item.DecisionId ||
            item.RecordedBy != row.Actor || EventKey(item.DecisionId, item.Fact.Revision) != id ||
            !row.Objects.SequenceEqual(new[] { item.QuoteId, environment, item.DecisionId, item.EventId }) ||
            !Journal.Encode(Digest(item)).AsSpan().SequenceEqual(row.Result)) throw Incomplete();
        return item;
    }

    // 查回每份专业更正与事件原件。不能仅凭最新 PROVEN 或某个控制修订跳过历史缺口。
    internal async Task<Event[]> Chain(QuoteAcceptanceReceiptV1 first, CancellationToken ct)
    {
        var store = new QuoteAcceptanceStoreV1(db, environment, vault);
        var head = await store.HeadFact(first, ct);
        var previous = first.Fact;
        var result = new List<Event>();
        for (long revision = 2; revision <= head.Revision; revision++)
        {
            var item = await ReadEvent(EventKey(first.DecisionId, revision), ct) ?? throw Incomplete();
            var record = await store.OriginalCorrection(item.RecordedBy, item.CommandKey, ct) ?? throw Incomplete();
            if (item.QuoteId != first.QuoteId || item.VersionNo != first.VersionNo || item.DecisionId != first.DecisionId ||
                item.PreviousDigest != previous.Digest || item.Fact.Revision != revision || record.Request.Read.Fact != previous ||
                record.EventId != item.EventId || record.Fact != item.Fact || !record.Request.Orders.SequenceEqual(item.Orders))
                throw Incomplete();
            var bytes = await db.Database.SqlQuery<byte[]>($"""
                SELECT original AS "Value" FROM cp6_quote_v1.acceptance_facts WHERE tenant_id={Tenant}
                  AND quote_id={first.QuoteId} AND version_no={first.VersionNo} AND decision_id={first.DecisionId}
                  AND fact_revision={revision} AND status={item.Fact.Status}
                """).SingleOrDefaultAsync(ct) ?? throw Incomplete();
            if (vault.Open<QuoteAcceptanceFactV1>($"accept-fact/{first.DecisionId:D}/{revision}", bytes) != item.Fact)
                throw Incomplete();
            result.Add(item);
            previous = item.Fact;
        }
        if (previous != head) throw Incomplete();
        return result.ToArray();
    }

    // I19 只登记影响和复核责任。迟到、缺前驱和冲突各自留痕，不持报价写锁，不修改订单或分配。
    internal async Task<string> Receive(Event item, Guid actor, CancellationToken ct)
    {
        if (item.Tenant != Tenant || item.Environment != environment || item.EventId == Guid.Empty ||
            item.DecisionId == Guid.Empty || item.Fact.Revision < 2 || actor == Guid.Empty) throw Incomplete();
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var serial = $"quote-impact/{Tenant:D}/{environment:D}/{item.DecisionId:D}";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({serial},0))", ct);
        var journal = new Journal(db);
        var key = EventKey(item.DecisionId, item.Fact.Revision);
        async Task<Delivery?> Prior(Guid slot)
        {
            var row = await journal.ReadCommitted(Inbox, slot, ct);
            if (row == null) return null;
            if (row.Contract != EventContract || row.Input == null || row.Digest != Journal.Digest(row.Input)) throw Incomplete();
            var receipt = vault.Open<Delivery>($"impact-inbox/{slot:D}", row.Input);
            if (!Journal.Encode(Digest(receipt)).AsSpan().SequenceEqual(row.Result)) throw Incomplete();
            return receipt;
        }
        async Task<string> RecordDelivery(string status, bool applied)
        {
            // 缺口和冲突不占用有效业务地址，补链后可再次投递同一原件。
            var slot = applied ? key : new Guid(System.Security.Cryptography.SHA256.HashData(
                Journal.Encode(new { key, status, item })).AsSpan(0, 16));
            var receipt = new Delivery(item, status);
            if (await Prior(slot) is { } old)
            {
                if (Digest(receipt) != Digest(old)) throw Incomplete();
                return old.Disposition;
            }
            await journal.Store(Inbox, EventContract, slot, actor, vault.Seal($"impact-inbox/{slot:D}", receipt), Digest(receipt),
                [item.QuoteId, environment, item.DecisionId, item.EventId], new { action = "ReceiveImpact", item.Fact.Revision, status }, ct);
            return status;
        }
        var source = await ReadEvent(key, ct);
        if (source == null || Digest(source) != Digest(item)) return await RecordDelivery("CONFLICT", false);
        var sent = await Prior(key);
        if (sent != null) return Digest(sent.Original) == Digest(item) ? sent.Disposition : await RecordDelivery("CONFLICT", false);
        if (item.Fact.Revision > 2)
        {
            var prior = await Prior(EventKey(item.DecisionId, item.Fact.Revision - 1));
            if (prior == null) return await RecordDelivery("WAITING_PREDECESSOR", false);
            if (prior.Original.Fact.Digest != item.PreviousDigest) return await RecordDelivery("CONFLICT", false);
        }
        return await RecordDelivery(Knowledge(item), true);
    }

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
    internal async Task<Inventory?> HoldCurrent(FormalQuoteStoreV1 store, QuoteAcceptanceReceiptV1 first, CancellationToken ct,
        QuoteAcceptanceFactV1? fact = null, QuoteCustomerEvidenceV1? evidence = null)
    {
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        await store.Hold("root", first.QuoteId, ct);
        var current = await vault.Control(first.QuoteId, first.VersionNo, false, ct);
        if (current is not { Status: "ACCEPTED" } ||
            (await store.LatestSeal(first.QuoteId, ct))?.Receipt.State.Version?.Digest != current.Digest) return null;
        var decisions = new QuoteAcceptanceStoreV1(db, environment, vault);
        if (await decisions.Decision(first.QuoteId, first.VersionNo, ct) != first ||
            await decisions.Original(first.RecordedBy, first.CommandKey, ct) != first) throw Incomplete();
        if (await decisions.Disputed(first.QuoteId, first.VersionNo, ct)) return null;
        var chain = await Chain(first, ct);
        var effective = chain.LastOrDefault()?.Fact ?? first.Fact;
        if (effective.Status != "PROVEN" || effective != (fact ?? first.Fact) ||
            await decisions.Active(first.QuoteId, ct) != new QuoteAcceptanceStoreV1.Pointer(first.DecisionId, effective.Revision))
            return null;
        if (chain.Length != 0)
        {
            var last = chain[^1];
            var original = await decisions.OriginalCorrection(last.RecordedBy, last.CommandKey, ct) ?? throw Incomplete();
            if (current.ETag != original.ControlTag || evidence == null || evidence != original.Request.Read.Assessment.Evidence ||
                evidence.Reference != effective.Evidence) return null;
        }
        else if (current.ETag != first.ControlTag || evidence != null && evidence != first.Request.Evidence) return null;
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
