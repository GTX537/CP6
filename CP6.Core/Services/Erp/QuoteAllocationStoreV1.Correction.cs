using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Sale = CP6.Core.Services.Erp.SalesOrderDraftOwnerV1.QuoteDraftReceipt;

namespace CP6.Core.Services.Erp;

internal sealed partial class QuoteAllocationStoreV1
{
    internal static QuoteAllocationV1 OriginalAllocation(QuoteOrderBookV1 book, Guid id)
    {
        var current = book.Set.Allocations.SingleOrDefault(a => a.AllocationId == id) ?? throw Broken();
        if (current.State == "COMMITTED" && current.Revision == 1) return current;
        var proof = book.Releases.SingleOrDefault(x => x.AllocationId == id) ?? throw Broken();
        if (current.State != "OWNER_RELEASED" || current.Revision != 2 ||
            current.Digest != Digest(new { Digest = proof.AllocationDigest, release = proof })) throw Broken();
        return current with { State = "COMMITTED", Revision = 1, Digest = proof.AllocationDigest };
    }

    internal sealed record ProtectedSale(QuoteOrderReceiptV1 Original, QuoteAllocationV1 Allocation,
        Func<QuoteOrderCorrectionEvidenceV1, OrderWriteOwnerV1.DraftAccess, CancellationToken, Task> Release);

    // 参加者取得原根后，只能使用该次受保护的整份账本。取消不执行新交易资格检查。
    internal async Task<ProtectedSale> ProtectSale(Sale sale, bool consume, CancellationToken ct)
    {
        var s = sale.Source.Subject;
        var root = s.QuoteId;
        var ledger = await Load(root, ct);
        var book = ledger.Book;
        if (!ledger.Claims.TryGetValue(sale.AllocationId, out var claim) || claim != sale.Claim ||
            !ledger.Allocations.TryGetValue(sale.AllocationId, out var held) ||
            held is not { State: "COMMITTED", Revision: 1 } || held.VersionNo != s.VersionNo ||
            !ledger.Plans.TryGetValue(claim.PlanId, out var plan) || plan.Sales?.Subject != s ||
            !ledger.Intents.TryGetValue(s.IntentId, out var intent) || intent.State != "COMMITTED" ||
            Digest(sale.Source.Intent) != Digest(intent.Intent) || Digest(sale.Source.Preview) != Digest(plan) ||
            Digest(sale.Source.Lines.Select(l => l.Allocation).ToArray()) != Digest(plan.Plan.Lines) ||
            sale.Source.Lines.Select(l => l.OrderLineId).Distinct().Count() != plan.Plan.Lines.Length ||
            sale.Source.Lines.Any(l => l.OrderLineId == Guid.Empty)) throw Broken();
        var source = ledger.Versions[s.VersionNo];
        var fact = sale.Source.AcceptanceFact;
        if (Digest(source.Seal) != Digest(sale.Source.Quote) || fact.Decision != source.Acceptance ||
            fact.Current.Digest != plan.Expected.FactDigest || fact.Current.Revision != plan.Expected.FactRevision ||
            fact.EffectiveEvidence != sale.Source.CustomerEvidence || fact.Current.Evidence != fact.EffectiveEvidence.Reference ||
            fact.Corrections.LongLength != fact.Current.Revision - 1 ||
            !source.Facts.Take(fact.Corrections.Length + 1).SequenceEqual(
                new[] { fact.Decision.Fact }.Concat(fact.Corrections.Select(x => x.Fact))) ||
            Digest(await vault.Binding(root, ct)) != Digest(sale.Source.Handoff)) throw Broken();
        var decisions = new QuoteAcceptanceStoreV1(db, environment, vault);
        foreach (var correction in fact.Corrections)
            if (Digest(await decisions.OriginalCorrection(correction.RecordedBy, correction.CommandKey, ct)) != Digest(correction))
                throw Broken();
        var effects = new QuoteFactImpactV1(db, environment, vault);
        var inventory = consume
            ? await effects.HoldCurrent(formal, source.Acceptance, ct, fact.Current, fact.EffectiveEvidence)
                ?? throw Invalid("QUOTE_ORDER_BINDING_UNPROVEN", 409)
            : await effects.Read(source.Acceptance, ct);
        FormalQuoteOwnerV1.CheckAdoptions(inventory, book);
        var original = (await vault.OrderForIntent(s.Actor, root, s.IntentId, ct)).Result.Order ?? throw Broken();
        var use = await new BpUseParticipant(db, protection, TimeProvider.System).ReadQuoteSale(sale, ct);
        if (Digest(original) != Digest(FormalQuoteOwnerV1.OrderReceipt(sale, use, held))) throw Broken();
        var transaction = db.Database.CurrentTransaction!.TransactionId;
        async Task Release(QuoteOrderCorrectionEvidenceV1 item, OrderWriteOwnerV1.DraftAccess access, CancellationToken token)
        {
            if (consume || transaction != db.Database.CurrentTransaction?.TransactionId || item.Actor != access.Actor ||
                item.Input.ExpectedAllocationRevision != held.Revision || item.Input.AllocationId != held.AllocationId ||
                item.Input.OriginalReceiptDigest != Digest(sale) || item.Release.AllocationDigest != held.Digest ||
                item.Release.OrderId != sale.OrderId || item.Release.AllocationId != held.AllocationId)
                throw Invalid("ALLOCATION_RELEASE_UNPROVEN", 409);
            var entry = new Entry(Tenant, environment, root, ledger.Sequence + 1, ledger.Previous, item.Actor,
                item.EntryId, null, null, null, item.Release);
            await Persist(ledger, entry, token, correction: item);
            access.AtCommit(async last =>
            {
                if (transaction != db.Database.CurrentTransaction?.TransactionId ||
                    Digest(await Original(root, entry.Id, true, last)) != ledger.Previous) throw Broken();
                await VerifyRows(root, ledger.Rows, last);
                await new QuoteCorrectionStoreV1(db, vault).Verify(environment, root, item.EntryId, item.Actor,
                    item.Release, held, claim, plan, item, last);
            });
        }
        return new(original, held, Release);
    }
}
