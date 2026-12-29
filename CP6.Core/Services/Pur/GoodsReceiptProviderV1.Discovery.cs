using System.Globalization;
using System.Data;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptProviderV1
{
    public async Task<GoodsReceiptDiscoveryPageV1> DiscoverPostedLeavesAsync(GoodsReceiptDiscoveryQueryV1 query, CancellationToken ct)
        => await DiscoveryPage(() => RunDiscoveryReadAsync(async token =>
        {
            var actor = await authority.CurrentSubjectAsync(token);
            await RequireAction(actor, "query", token);
            var page = await Discover(actor, query, token);
            if (await authority.CurrentSubjectAsync(token) != actor) throw Hidden();
            return page;
        }, ct));

    internal async Task<T> RunDiscoveryReadAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct)
    {
        if (!authority.Owns(db) || !db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty ||
            db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges())
            throw Error("GR_OWNER_TRANSACTION_REQUIRED", 503);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
            var result = await read(ct);
            await transaction.RollbackAsync(ct);
            return result;
        }
        catch (Exception error) when (error.GetBaseException() is PostgresException { SqlState: "55P03" or "40001" or "40P01" })
        {
            ct.ThrowIfCancellationRequested();
            throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, error);
        }
    }

    internal Task<GoodsReceiptDiscoveryPageV1> DiscoverPostedLeavesWithinOwnerAsync(OperationsAccessV1 reader,
        GoodsReceiptDiscoveryQueryV1 query, CancellationToken ct) => DiscoveryPage(async () =>
    {
        await RequireDiscoveryReader(reader, ct);
        return await Discover(reader.ActorId, query, ct);
    });

    internal async Task<string[]> DiscoverySitesWithinOwnerAsync(OperationsAccessV1 reader, CancellationToken ct)
    {
        try
        {
            await RequireDiscoveryReader(reader, ct);
            return await po.ReceiptDiscoverySitesAsync(reader.ActorId, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { return []; }
    }

    internal async Task<GoodsReceiptDiscoveryLeafV1> ReadPostedCandidateWithinOwnerAsync(OperationsAccessV1 reader,
        string site, Guid receipt, Guid part, CancellationToken ct)
    {
        await RequireDiscoveryReader(reader, ct);
        var (_, disclosed) = await DisclosePostedLeaves(reader.ActorId, site, ct);
        return disclosed.SingleOrDefault(x => x.ReceiptId == receipt && x.Part.Id == part)
            ?? throw Hidden();
    }

    private async Task RequireDiscoveryReader(OperationsAccessV1 reader, CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw Error("GR_OWNER_TRANSACTION_REQUIRED", 503);
        await RequireAction(reader.ActorId, "query", ct);
    }

    private static async Task<GoodsReceiptDiscoveryPageV1> DiscoveryPage(Func<Task<GoodsReceiptDiscoveryPageV1>> read)
    {
        try
        {
            return await read();
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404)
        {
            return new([], null);
        }
    }

    private async Task<GoodsReceiptDiscoveryPageV1> Discover(Guid actor, GoodsReceiptDiscoveryQueryV1 query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query.Site) || query.Site.Length > 120 ||
            query.Supplier?.Length > 120 || query.Item?.Length > 120 || query.Cursor?.Length > 88 ||
            query.Limit is not (20 or 50 or 100))
            throw Error("GR_DISCOVERY_QUERY_INVALID", 400);
        var (environment, disclosed) = await DisclosePostedLeaves(actor, query.Site, ct);
        // 筛选、原键和游标只使用已披露的结果，不改变原件权限检查范围。
        var visible = disclosed.Where(r => (query.Supplier == null || r.Supplier == query.Supplier) &&
                (query.Item == null || r.Part.Item == query.Item))
            .OrderByDescending(r => r.OccurredAt).ThenBy(r => r.ReceiptId).ThenBy(r => r.Part.Id).ToArray();
        if (visible.Length == 0) return new([], null);
        var pageDigest = Hash(new { tenant = db.CurrentTenantId, environment, actor,
            query.Site, query.Supplier, query.Item, query.Limit, visible });
        var offset = DiscoveryOffset(query.Cursor, pageDigest, visible.Length);
        var page = visible.Skip(offset).Take(query.Limit).ToArray();
        var next = offset + page.Length;
        return new(page, next == visible.Length ? null : pageDigest + "." + next.ToString(CultureInfo.InvariantCulture));
    }

    private async Task<(Guid Environment, List<GoodsReceiptDiscoveryLeafV1> Leaves)> DisclosePostedLeaves(
        Guid actor, string site, CancellationToken ct)
    {
        var orderScope = await po.ReceiptDiscoveryScopeAsync(actor, site, ct);
        if (!await orderScope.AnyAsync(ct)) return (Guid.Empty, []);
        var environment = await store.Environment(ct);
        if (environment == Guid.Empty || professional == null) return (environment, []);
        var cut = await store.Capture(ct);
        var roots = await store.PostedDiscoveryRoots(environment, cut).Where(r => orderScope.Contains(r.Po))
            .OrderBy(r => r.Po).ThenBy(r => r.Id).ToArrayAsync(ct);
        var pending = new List<(PurchaseReceiptDiscoveryDisclosureV1 Disclosure, List<GoodsReceiptDiscoveryLeafV1> Leaves)>();
        foreach (var group in roots.GroupBy(r => r.Po))
        {
            PurchaseReceiptDiscoveryDisclosureV1 disclosure;
            try { disclosure = await po.PrepareReceiptDiscoveryDisclosureAsync(group.Key, actor, ct); }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { continue; }
            var leaves = new List<GoodsReceiptDiscoveryLeafV1>();
            foreach (var root in group)
            {
                try { leaves.AddRange(await ReadDiscoveryLeaves(root, actor, environment, site, cut, ct)); }
                catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { }
            }
            if (leaves.Count != 0) pending.Add((disclosure, leaves));
        }

        // 同一页先读完所有 FX 原件，再进入财税账套门。任何争用直接结束整个事务。
        var fxDisclosed = new List<(PurchaseReceiptDiscoveryDisclosureV1 Disclosure, List<GoodsReceiptDiscoveryLeafV1> Leaves)>();
        foreach (var candidate in pending)
            if (await CompleteDiscoveryChecks(candidate.Disclosure.Fx, ct)) fxDisclosed.Add(candidate);

        var disclosed = new List<GoodsReceiptDiscoveryLeafV1>();
        foreach (var candidate in fxDisclosed)
            if (await CompleteDiscoveryChecks(candidate.Disclosure.Tax, ct) &&
                await CompleteDiscoveryChecks(candidate.Disclosure.BeforeReturn, ct))
                disclosed.AddRange(candidate.Leaves);
        return (environment, disclosed);
    }

    private static async Task<bool> CompleteDiscoveryChecks(List<Func<CancellationToken, Task>> checks, CancellationToken ct)
    {
        try
        {
            foreach (var check in checks) await check(ct);
            return true;
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { return false; }
    }

    private async Task<GoodsReceiptDiscoveryLeafV1[]> ReadDiscoveryLeaves(DiscoveryRoot root, Guid actor,
        Guid environment, string site, string cut, CancellationToken ct)
    {
        var row = await store.Receipt(root.Id, cut, ct) ?? throw Hidden();
        var receipt = Read<GoodsReceiptFrozenV1>(row.Body);
        var arrivalRow = await store.Arrival(receipt.ArrivalId, cut, ct) ?? throw Hidden();
        var arrival = Read<GoodsReceiptArrivalV1>(arrivalRow.Body);
        if (receipt.Id != root.Id || receipt.IntentHash != row.Digest || receipt.ArrivalId != arrival.Id ||
            receipt.PoId != root.Po || receipt.PoId != arrival.PoId || arrivalRow.Digest != Hash(arrival) ||
            receipt.Environment != environment || receipt.Site != site || arrival.Site != site ||
            professional == null || !await professional.CanReadArrivalAsync(db, actor, arrival.Evidence, ct))
            throw Hidden();
        var facts = await store.Facts(root.Id, cut, ct);
        var grantFact = facts.SingleOrDefault(f => f.Kind == "GRANT") ?? throw Hidden();
        var grant = Read<StoredGrant>(grantFact.Body);
        if (!await professional.CanReadReceiptEvidenceAsync(db, actor, grant.ProfessionalEvidence, ct)) throw Hidden();
        var posted = ValidatePostedGrant(receipt, grant, facts);
        var view = View(receipt, facts);
        return PostedLeaves(posted, view);
    }

    internal async Task<GoodsReceiptDiscoveryLeafV1> ReadPostedLeafForAdmissionAsync(ReceiptAdmission admission,
        CP6.Core.Services.Integration.OperationsAccessV1 reader, Guid part, CancellationToken ct)
    {
        var posted = await ReadPostedGrantForAdmission(admission, reader, ct,
            p => p.Receipt.Parts.Any(l => l.Id == part)) ?? throw Hidden();
        var facts = await store.Facts(admission.Receipt, await store.Capture(ct), ct);
        if (admission is StockLeafAdmission stock)
        {
            if (stock.Part != part) throw Hidden();
            facts = facts.Where(f => f.Kind != "VOID").ToArray();
        }
        return PostedLeaves(posted, View(posted.Receipt, facts)).Single(l => l.Part.Id == part);
    }

    private static GoodsReceiptDiscoveryLeafV1[] PostedLeaves(PostedGrant posted, GoodsReceiptViewV1 view)
    {
        var receipt = posted.Receipt;
        var scopes = view.Scope.ToDictionary(s => s.PartId);
        var amounts = view.Amounts.ToDictionary(a => a.PartId);
        var tag = view.ScopeTag;
        return receipt.Parts.Select(part =>
        {
            var source = Source(receipt.Id, part.Id);
            if (!MatchesPurchaseSource(source, part.Source)) throw Hidden();
            return new GoodsReceiptDiscoveryLeafV1(receipt.Id, receipt.PoId, receipt.Site, receipt.Supplier, receipt.OccurredAt,
                part with { Source = source }, scopes[part.Id], amounts[part.Id], tag, posted.Stock.OperationId);
        }).ToArray();
    }

    private static int DiscoveryOffset(string? cursor, string digest, int count)
    {
        if (cursor == null) return 0;
        if (cursor.Length <= digest.Length || !cursor.StartsWith(digest + ".", StringComparison.Ordinal) ||
            !int.TryParse(cursor.AsSpan(digest.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
            index <= 0 || index >= count)
            throw Error("GR_DISCOVERY_CUT_EXPIRED", 410);
        return index;
    }
}
