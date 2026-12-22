using CP6.Core.Services.Wms;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    private const string ReceiptDifferenceEvent = "PO_LATE_RECEIPT";
    private const string FactConflict = "PO_FACT_CONTENT_CONFLICT";

    internal static void RequireReceiptBeforeCancellation(DateTimeOffset receivedAt, DateTimeOffset cancelledAt)
    {
        // 收货原件只保留毫秒，取消事件的微秒尾数不能证明同一毫秒内的先后。
        var receiptMs = receivedAt.ToUnixTimeMilliseconds();
        var cancellationMs = cancelledAt.ToUnixTimeMilliseconds();
        Require(receiptMs < cancellationMs, receiptMs == cancellationMs ? "PO_RECEIPT_TIME_AMBIGUOUS" : FactConflict, 409);
    }

    private static PoReceiptDifference[] Differences(Event[] events) => events
        .Where(e => e.Kind == ReceiptDifferenceEvent).Select(e => Parse<PoReceiptDifference>(e.Body)).ToArray();

    private static RfqRef Locator(FulfilmentRefV1 reference, string owner)
    {
        Require(InboundReceiptContractV1.Reference(reference) && reference.Owner == owner, "PO_FACT_UNPROVEN", 409);
        return new(owner, GoodsReceiptWireV1.CanonicalReference(reference).Id, reference.Version);
    }

    private static bool MatchesLocator(RfqRef actual, RfqRef expected) =>
        actual.Owner == expected.Owner && actual.Version == expected.Version &&
        (Guid.TryParse(actual.Id, out var id) ? id.ToString("D") : actual.Id) == expected.Id;

    private async Task<byte[]> ReceiptEvidence(Access access, Header order, FulfilmentRefV1 reference,
        string owner, bool current, CancellationToken ct)
    {
        var locator = Locator(reference, owner);
        var site = access.At(order.SiteKey);
        var original = await ReadEvidence(access, site, locator, current, ct);
        Require(Hash(original.Body) == reference.Digest, FactConflict, 409);
        return original.Body;
    }

    private static PoReceiptIdentity ReceiptIdentity(PoReceiptIdentity id)
    {
        static string Value(string value) => Guid.TryParse(Key(value), out var guid) ? guid.ToString("D") : value;
        return new(Value(id.LedgerKey), Value(id.DocumentId), Value(id.DocumentLineId), Value(id.AllocationKey));
    }

    // 入站只收已签发的 GR 原件定位。没有库存原件、完整分片或原截止关联时，不生成实收、许可或来源差异。
    public Task<Guid[]> RecordLateReceiptAsync(Guid orderId, FulfilmentRefV1 reference, CancellationToken ct) =>
        Run(true, async (access, token) =>
        {
            RequireReceiptWrite(access);
            await RequireWriteCatalog(db, token);
            var store = new GoodsReceiptStoreV1(db);
            await HoldReceiptOrder(orderId, store, token);
            var order = await ReadOrder(access, orderId, token);
            var view = await ReadFulfilment(access, order, true, token);
            var events = await Events(orderId, token, committedOnly:true);
            var locator = Locator(reference, GoodsReceiptWireV1.Producer);
            var evidence = GoodsReceiptWireV1.CanonicalReference(reference);
            var existing = view.LateReceipts.Where(d => d.Fact == evidence).ToArray();
            if (existing.Length != 0) return existing.Select(d => d.OperationId).ToArray();

            var fact = Parse<PoLateReceiptFact>(await ReceiptEvidence(access, order, evidence,
                GoodsReceiptWireV1.Producer, true, token));
            var parts = fact.ReceiptAllocations;
            Require(MatchesLocator(fact.Reference, locator) && locator.Version == "1" && fact.State == "POSTED_BEFORE_CUTOFF" &&
                fact.OrderId == orderId && fact.RevisionId == order.Revision && fact.ReleaseId == view.ReleaseId &&
                fact.EffectiveAt != default && parts is { Length: > 0 and <= 200 } &&
                parts.All(p => p?.Slice != null && InboundReceiptContractV1.Reference(p.Cutoff) &&
                    p.Cutoff.Owner == "PO_GR_CUTOFF" && p.Slice.SliceId != Guid.Empty &&
                    p.Slice.PhysicalRoot != Guid.Empty && AmountOf(p.Slice.Quantity) > 0) &&
                parts.Sum(p => AmountOf(p.Slice.Quantity)) == AmountOf(fact.TotalQuantity) &&
                parts.Select(p => p.Slice.UomCode).Distinct().Count() == 1, "PO_FACT_UNPROVEN", 409);
            var identity = ReceiptIdentity(fact.Identity);
            var movement = Parse<PoPostedMovement>(await ReceiptEvidence(access, order, fact.Movement, "WMS", true, token));
            Require(MatchesLocator(movement.Reference, Locator(fact.Movement, "WMS")) && movement.State == "POSTED" &&
                movement.Environment != Guid.Empty && movement.Environment == await store.Environment(token) &&
                movement.OrderId == orderId && ReceiptIdentity(movement.Identity) == identity &&
                movement.EffectiveAt == fact.EffectiveAt && movement.Slices.All(s => s != null) &&
                movement.Slices.OrderBy(s => s.SliceId).SequenceEqual(parts.Select(p => p.Slice).OrderBy(s => s.SliceId)),
                "PO_FACT_UNPROVEN", 409);

            // 同一业务版本换运输凭据不能重新占量。后继更正需要完整前驱链，不能按新发生处理。
            var known = view.LateReceipts.Where(d => d.Identity == identity).ToArray();
            if (known.Length != 0)
            {
                Require(known.Length == parts.Length && known.All(d => d.Fact.Version == locator.Version &&
                    InboundReceiptContractV1.SameReference(d.Movement, fact.Movement) && parts.Any(p =>
                        p.ApplicationId == d.ApplicationId && p.Slice == d.Slice &&
                        AmountOf(p.From) == AmountOf(d.From) && AmountOf(p.To) == AmountOf(d.To) &&
                        InboundReceiptContractV1.SameReference(p.Cutoff, d.Cutoff))), FactConflict, 409);
                return known.Select(d => d.OperationId).ToArray();
            }

            var registered = view.Paths.SelectMany(p => p.Parts).ToArray();
            var roots = registered.Select(p => p.Amounts.PhysicalRoot).OfType<Guid>()
                .Concat(view.LateReceipts.Select(d => d.Slice.PhysicalRoot)).ToHashSet();
            var slices = registered.Select(p => p.Id).Concat(view.LateReceipts.Select(d => d.Slice.SliceId)).ToHashSet();
            var differences = new List<PoReceiptDifference>();
            foreach (var part in parts.OrderBy(p => p.Slice.SliceId))
            {
                var slice = part.Slice;
                var from = AmountOf(part.From);
                var to = AmountOf(part.To);
                Require(roots.Add(slice.PhysicalRoot) && slices.Add(slice.SliceId) && to - from == AmountOf(slice.Quantity) &&
                    !view.LateReceipts.Concat(differences).Any(d => d.Slice.PortionId == slice.PortionId &&
                        AmountOf(d.From) < to && AmountOf(d.To) > from), FactConflict, 409);
                var work = view.Works.SingleOrDefault(w => w.ApplicationId == part.ApplicationId && w.Kind == "CANCEL" &&
                    w.Outcome == "APPLIED" && w.SourceState == "CONFIRMED" && w.RevisionId == fact.RevisionId &&
                    w.ReleaseId == fact.ReleaseId) ?? throw Error(FactConflict, 409);
                var application = events.Single(e => e.Kind == WorkEvent && Parse<PoWorkState>(e.Body).ApplicationId == part.ApplicationId);
                var prior = work.Dispositions.SingleOrDefault(d => d.EffectId == slice.PortionId) ?? throw Error(FactConflict, 409);
                RequireReceiptBeforeCancellation(fact.EffectiveAt, application.At);
                Require(prior.ApplicationId == part.ApplicationId &&
                    prior.OrderId == orderId && prior.ScheduleId == slice.ScheduleId && prior.UomCode == slice.UomCode &&
                    work.Proofs.Contains(Locator(part.Cutoff, "PO_GR_CUTOFF")) &&
                    work.Holds.Any(h => h.PortionId == slice.PortionId && AmountOf(h.From) <= from && to <= AmountOf(h.To)) &&
                    view.Items.Any(i => i.LineId == slice.LineId && i.ScheduleId == slice.ScheduleId &&
                        i.PortionId == slice.PortionId && i.UomCode == slice.UomCode && i.GrantId == prior.GrantId &&
                        i.GrantVersion == prior.GrantVersion && i.ClaimId == prior.ClaimId), FactConflict, 409);
                await ReceiptEvidence(access, order, part.Cutoff, "PO_GR_CUTOFF", false, token);
                await pr.RequireOriginalDisposition(Transaction, prior, token);
                var operation = GoodsReceiptWireV1.StableId(new { kind = ReceiptDifferenceEvent, tenant = Tenant,
                    orderId, identity, locator.Version, slice.SliceId, slice.PortionId, part.ApplicationId, prior.OperationId });
                differences.Add(new(operation, part.ApplicationId, work.WorkId, work.Version, application.Id,
                    part.Cutoff, prior, evidence, identity, fact.EffectiveAt, fact.Movement, slice, Qty(from), Qty(to),
                    "PO_CUTOFF_PROOF_CONFLICT", "PENDING"));
            }
            var ordinal = events[^1].Ordinal;
            foreach (var difference in differences)
                await Append(orderId, order.Revision, ++ordinal, ReceiptDifferenceEvent, difference, "PO_SOURCE_CONFLICT", token);
            access.FinalChecks.Add(async t =>
            {
                var now = await AccessNow(t, committedOnly:true);
                RequireReceiptWrite(now);
                if (now.Actor.UserId != access.Actor.UserId || await ReadOrder(now, orderId, t) != order) throw Missing();
                await ReceiptEvidence(now, order, evidence, GoodsReceiptWireV1.Producer, true, t);
                await ReceiptEvidence(now, order, fact.Movement, "WMS", true, t);
                foreach (var cutoff in differences.Select(d => d.Cutoff).Distinct())
                    await ReceiptEvidence(now, order, cutoff, "PO_GR_CUTOFF", false, t);
                foreach (var check in now.FinalChecks) await check(t);
                access.Pin(now.Until);
            });
            return differences.Select(d => d.OperationId).ToArray();
        }, ct);

    private static void RequireReceiptWrite(Access access)
    {
        if (!access.Can("work.read") || !access.Can("command.read") || !access.Can("cancel.apply") ||
            !access.CanWrite("Commercial") || !access.CanWrite("Source")) throw Missing();
    }
}
