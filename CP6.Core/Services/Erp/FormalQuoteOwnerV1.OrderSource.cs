using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Sale = CP6.Core.Services.Erp.SalesOrderDraftOwnerV1.QuoteDraftReceipt;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    internal async Task<QuoteIntentCommandV1> RequestOrderSource(Guid root, long version, QuoteOrderSourceInputV1 input,
        QuoteOfferHeadersV1 headers, CancellationToken ct)
    {
        var (key, control, tag) = IntentCommandHeaders(headers, true);
        if (control == null) throw Invalid("PRECONDITION_REQUIRED", 428);
        if (input == null || input.OrderIntentId == Guid.Empty || input.PlanId == Guid.Empty)
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
        var attempt = new QuoteIntentAttemptV1(root, version, null, key, control, tag, null, null, Order: input);
        Task<QuoteIntentCommandV1> Run() => OfferRun((s, last) => OrderCommand(s, attempt, headers, last),
            ct, intent: IntentAccess.Write);
        try { return await Run(); }
        catch (OfferRolledBack error) when (error.Refusal.Message == "QUOTE_ORDER_ALREADY_ADOPTED")
        {
            // 另一命令先在报价根内完成。退出本次源门后从本人历史重新定位，不能持根回取来源。
            return await Run();
        }
    }

    private async Task<QuoteOrderSourcePreviewInputV1> PlanInput(Guid actor, Guid root, long version,
        QuoteOrderSourceInputV1 input, CancellationToken ct)
    {
        var plan = await IntentStore().FindPreview(actor, root, version, input.OrderIntentId, input.PlanId, ct)
            ?? throw Missing();
        var selected = plan.Expected.Sources.SingleOrDefault(x => x.Scope == "MAPPING_RENEWAL");
        Guid? renewal = null;
        if (selected != null)
        {
            if (!Guid.TryParseExact(selected.Watermark, "D", out var id) || id == Guid.Empty) throw OriginalUnavailable();
            renewal = id;
        }
        return new(input.OrderIntentId, plan.Sales!.Subject.SalesOrganization, plan.PlanId, renewal);
    }

    private async Task<QuoteIntentCommandV1> PriorOrder(OfferSession s, QuoteIntentAttemptV1 attempt, CancellationToken ct)
    {
        var actor = await s.Offers.OrderActor(attempt.QuoteId, attempt.Order!.OrderIntentId, ct);
        var saved = await s.Offers.OrderForIntent(actor, attempt.QuoteId, attempt.Order.OrderIntentId, ct);
        if (actor != s.Access.ActorId)
        {
            // 仅在本人计划、当前报价和整单销售披露均已通过时说明已有订单，不返他人原号。
            await DiscloseOrder(s, saved.Result, ct, actor);
            throw Invalid("QUOTE_ORDER_CREATED_BY_OTHER", 409);
        }
        await DiscloseIntent(s, saved.Result, ct);
        if (attempt.IntentIfMatch != saved.Attempt.IntentIfMatch && attempt.IntentIfMatch != saved.Result.Intent.ETag)
            throw Invalid("QUOTE_STALE", 412);
        if ((saved.Attempt with { CommandKey = attempt.CommandKey, IntentIfMatch = attempt.IntentIfMatch }) != attempt)
            throw Invalid("QUOTE_ORDER_SOURCE_CONFLICT", 409);
        // 异号只指回原单及其真实命令号。不会登记第二个成功命令。
        return saved.Result;
    }

    internal static QuoteOrderReceiptV1 OrderReceipt(Sale sale, BpUseReceipt use, QuoteAllocationV1 allocation)
    {
        var source = sale.Source;
        var subject = source.Subject;
        var fact = source.AcceptanceFact;
        var v = source.Quote.Content;
        var selected = source.MappingReferences.SingleOrDefault(x => x.Purpose == "ACCOUNT_MAPPING_RENEWAL");
        var mapping = source.Mapping is { } m ? new QuoteSalesMappingV1(m.AccountId, m.MappingRevision,
            m.SemanticHash, selected == null ? null : Guid.ParseExact(selected.Id, "D")) : null;
        // 原始采用账保留完整前驱及更正原件。仅披露本单对应的事实，不展开其他订单的受影响清单。
        var view = new QuoteSalesSourceV1(subject.QuoteId, subject.VersionNo, source.Quote.Digest, subject.IntentId,
            subject.SalesOrganization, source.Handoff.Origin.IntakeId, v.Sources.Customer, mapping, v.Sources.CurrencyCode,
            source.CurrencyPolicy, source.TaxPolicy, source.EngineeringBasisDigest,
            new(fact.Decision.DecisionId, fact.Decision.DecisionDigest, fact.Current,
                fact.Corrections.Select(c => c.Request.Read.Fact).ToArray(), fact.EffectiveEvidence),
            source.Lines.Select(l => new QuoteSalesLineV1(l.OrderLineId, l.Allocation, l.Unit)).ToArray());
        return new(sale.OrderId, sale.Number, sale.CommandId, sale.ReceiptId, source.Preview.PlanId,
            sale.AllocationId, source.Preview.Plan.Vector.AllocationSetRevision + 1, allocation.Digest, sale.UseId,
            use.ReceiptHash, sale.SourceDigest, sale.FactSnapshotDigest, view);
    }

    private async Task<QuoteIntentCommandV1> OrderCommand(OfferSession s, QuoteIntentAttemptV1 attempt,
        QuoteOfferHeadersV1 headers, CancellationToken ct)
    {
        var check = await CheckOrder(s, attempt, true, ct);
        if (check.Replay != null) return check.Replay;
        if (check.Gate is not { Adopting: true, Prior: not null, Proof: not null } gate ||
            gate.Prior.PlanId != attempt.Order!.PlanId || salesCreation is not SalesOrderDraftOwnerV1 sales ||
            !gate.Matches(db, Native)) throw Invalid("ORDER_PARTICIPANT_UNPROVEN", 503);
        var actor = gate.Subject.Actor;
        var impacts = Impacts(s);
        var before = await impacts.Read(gate.Acceptance, ct);
        if (before.Revision != gate.Expected.ObservationRevision || Digest(before) != gate.Expected.ObservationDigest)
            throw Invalid("QUOTE_ADOPTIONS_UNPROVEN", 409);
        var partner = new BpUseParticipant(db, protection, time);
        var (book, sale, use) = await gate.Store.AdoptSale(gate, sales, partner, ct);
        var item = new QuoteFactImpactV1.Use(sale.OrderId, sale.ReceiptId, sale.AllocationId, sale.SourceDigest);
        var inventory = before with { Revision = checked(before.Revision + 1), Orders = [.. before.Orders, item] };
        CheckAdoptions(inventory, book);
        await impacts.Append(inventory, actor, ct);
        var intent = book.Intents.Single(i => i.Intent.IntentId == gate.Subject.IntentId);
        var allocation = book.Set.Allocations.Single(a => a.AllocationId == sale.AllocationId);
        var result = new QuoteIntentCommandV1(attempt.CommandKey, attempt.Action, IntentView(gate.Seal, intent),
            Order: OrderReceipt(sale, use, allocation));
        await s.Offers.RecordIntent(actor, attempt, headers, result, ct);
        s.Access.AtCommit(async last =>
        {
            var original = await s.Offers.OriginalIntent(actor, attempt.CommandKey, last, own: true)
                ?? throw OriginalUnavailable();
            if (original.Attempt != attempt || Digest(original.Result) != Digest(result) ||
                await s.Offers.Control(attempt.QuoteId, gate.Subject.VersionNo, false, last) != gate.Control ||
                Digest(await impacts.Read(gate.Acceptance, last, ownWrite: true)) != Digest(inventory))
                throw OriginalUnavailable();
        });
        return result;
    }

    private async Task<QuoteIntentCommandV1> DiscloseOrder(OfferSession s, QuoteIntentCommandV1 result, CancellationToken ct,
        Guid? creator = null)
    {
        var order = result.Order!;
        var i = result.Intent;
        await RequireIntentRead(s.Access, ct);
        var seal = await IntentVersion(s, i.QuoteId, i.VersionNo, null, ct);
        await SalesDepartment(s.Access, order.Source.SalesOrganization, false, ct);
        var first = await Acceptances(s).Decision(i.QuoteId, i.VersionNo, ct, history: true) ?? throw OriginalUnavailable();
        await DiscloseAcceptance(s, first, ct, audit: true);
        var evidence = order.Source.AcceptanceFact.EffectiveEvidence;
        if (evidence != first.Request.Evidence)
        {
            var lookup = new QuoteEvidenceLookupV1(db.CurrentTenantId, scope.EnvironmentId, s.Access.ActorId,
                i.QuoteId, i.VersionNo, evidence.Reference.Id);
            async Task Read(CancellationToken last)
            {
                if (customerEvidence == null ||
                    (await customerEvidence.ReadAsync(db, Native, lookup, false, last))?.Evidence != evidence) throw Missing();
            }
            await Read(ct);
            s.Access.AtCommit(Read);
        }
        var book = await IntentStore().ReadHistory(i.QuoteId, ct);
        var plan = book.Previews.SingleOrDefault(p => p.PlanId == order.PlanId) ?? throw OriginalUnavailable();
        if (plan.Sales?.Subject is not { } subject || subject.Actor != (creator ?? s.Access.ActorId) ||
            subject.SalesOrganization != order.Source.SalesOrganization || salesCreation is not SalesOrderDraftOwnerV1 sales) throw Missing();
        var revision = book.Intents.SingleOrDefault(x => x.Intent.IntentId == i.OrderIntentId) ?? throw OriginalUnavailable();
        var allocation = QuoteAllocationStoreV1.OriginalAllocation(book, order.AllocationId);
        var inventory = await Impacts(s).Read(first, ct);
        CheckAdoptions(inventory, book);
        var sale = await sales.ReadQuoteHistory(db, Native, s.Offers, subject, order.OrderId, s.Access.ActorId, ct);
        var use = await new BpUseParticipant(db, protection, time).ReadQuoteSale(sale, ct);
        var fact = sale.Source.AcceptanceFact;
        if (Digest(IntentView(seal, revision)) != Digest(i) || !book.Claims.Contains(sale.Claim) ||
            Digest(sale.Source.Intent) != Digest(revision.Intent) || Digest(sale.Source.Preview) != Digest(plan) ||
            Digest(sale.Source.Quote) != Digest(seal.Version) || fact.Decision != first || fact.EffectiveEvidence != evidence ||
            fact.Current.Digest != plan.Expected.FactDigest || fact.Current.Revision != plan.Expected.FactRevision ||
            Digest(OrderReceipt(sale, use, allocation)) != Digest(order)) throw OriginalUnavailable();
        return result;
    }
}
