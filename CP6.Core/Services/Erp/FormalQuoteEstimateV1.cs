using System.Globalization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.ErpIntegration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.EstimateVersionRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;

namespace CP6.Core.Services.Erp;

internal sealed record QuoteEstimatePlanV1(QuoteEstimateDisclosureV1[] Disclosures,
    Func<QuoteVersionV1, string, QuoteSealedV1?, QuoteCommandV1, CancellationToken, Task<QuoteSealedV1>> Record);

public sealed partial class EstimateSheetPriceOwnerV2
{
    private const string QuotePurpose = "QUOTE_BASIS";
    internal const string QuoteOwner = "Main.QTN";

    internal async Task ReadQuoteUses(OperationsAccessV1 access, QuoteSealedV1 version, CancellationToken ct)
    {
        if (!access.OwnsContext(db) || db.Database.CurrentTransaction == null) throw Missing();
        var read = await RequireEstimateRead(access, ct);
        foreach (var use in version.Usages.OrderBy(u => u.Version.EstimateId).ThenBy(u => u.Version.VersionNo))
        {
            var (original, _, _) = await OpenVersion(access, read, use.Version.EstimateId, use.Version.VersionNo, ct);
            if (original.Version.Reference != use.Version || use.Consumer.Owner != QuoteOwner ||
                use.Consumer.Digest != version.Digest || use.Purpose != QuotePurpose ||
                FormalQuoteRulesV1.Digest(await OriginalUse(use.ReferenceId, ct)) != FormalQuoteRulesV1.Digest(use))
                throw Missing();
        }
    }

    // 消费的是已经封存的采用关系。只复算和读原件，绝不再次登记 EST 用途。
    internal async Task RecheckQuoteUse(OperationsAccessV1 access, FormalQuoteStoreV1.Original seal,
        CancellationToken ct)
    {
        var state = seal.Receipt.State;
        var version = state.Version ?? throw Missing();
        var number = state.VersionNo;
        var held = await HoldQuoteBasis(access, state, number, ct);
        var targets = held.Disclosures.Select(item => item.Version).Distinct().ToArray();
        var consumer = new EstimatePriceSourceRefV2(QuoteOwner, state.QuoteId.ToString("D"),
            number.ToString(CultureInfo.InvariantCulture), version.Digest, QuotePurpose);
        var command = seal.Command;
        var decision = new EstimatePriceEvidenceRefV2(QuoteOwner, command.OperationId.ToString("D"),
            FormalQuoteRulesV1.Digest(new { consumer, command, version.Content.Review, ReadScopeVersion = seal.Authority }));
        if (FormalQuoteRulesV1.Digest(held.Disclosures) != FormalQuoteRulesV1.Digest(version.Content.Disclosures) ||
            targets.Length != version.Usages.Length || version.Corrections.Length != (command.Corrections?.Length ?? 0))
            throw Failure("QUOTE_ESTIMATE_MISMATCH", 412);
        foreach (var target in targets)
        {
            var usage = version.Usages.SingleOrDefault(u => u.Version == target) ?? throw Missing();
            var intent = state.Body.Lines.First(l => l.Estimate?.Version == target).Estimate!;
            var original = await OriginalUse(usage.ReferenceId, ct);
            if (usage.Consumer != consumer || usage.Purpose != QuotePurpose || usage.IsReusablePermit ||
                usage.Decision != decision || usage.ControlRevision != intent.ControlRevision ||
                usage.ConsumerIntentDigest != FormalQuoteRulesV1.Digest(new { command, consumer, target }) ||
                FormalQuoteRulesV1.Digest(original) != FormalQuoteRulesV1.Digest(usage) ||
                !intent.AcceptedAssumptions.OrderBy(x => x.BindingId).SequenceEqual(usage.AcceptedAssumptions) ||
                await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_estimate_price_v2.usage_corrections
                     WHERE tenant_id={db.CurrentTenantId} AND reference_id={usage.ReferenceId}) AS "Value"
                    """).SingleAsync(ct)) throw Failure("QUOTE_ESTIMATE_MISMATCH", 412);
        }
        foreach (var correction in version.Corrections)
        {
            var raw = await db.Database.SqlQuery<byte[]>($"""
                SELECT body AS "Value" FROM cp6_estimate_price_v2.usage_corrections
                WHERE tenant_id={db.CurrentTenantId} AND consumer_owner={QuoteOwner}
                  AND reference_id={correction.OriginalReferenceId} AND correction_key={correction.CorrectionKey}
                """).SingleOrDefaultAsync(ct) ?? throw Missing();
            var original = versions.Open<EstimateCorrectionOriginalV2>(raw);
            var prior = await OriginalUse(correction.OriginalReferenceId, ct);
            if (original.Receipt != correction || original.Input.OriginalConsumer != prior.Consumer ||
                prior.Digest != correction.OriginalReceiptDigest || original.Input.Decision != decision ||
                original.Input.SuccessorConsumer != consumer || correction.SuccessorConsumer != consumer ||
                original.Digest != CommercialCanonicalV1.Digest("EST-USE-CORRECTION-1", original.Input) ||
                correction.Digest != HashWithout("EST-USE-CORRECTION-RECEIPT-1", correction, "digest"))
                throw Failure("EST_CORRECTION_MISMATCH", 412);
        }
    }

    private static bool AdoptionConsumer(EstimatePriceSourceRefV2 consumer) =>
        consumer is { Owner: ProductReferenceOwner, Purpose: ProductPurpose } or { Owner: QuoteOwner, Purpose: QuotePurpose };

    internal async Task<QuoteEstimatePlanV1> HoldQuoteBasis(OperationsAccessV1 access, QuoteStateV1 state,
        long number, CancellationToken ct)
    {
        if (!access.HoldsWriteFence || !access.OwnsContext(db) || db.Database.CurrentTransaction == null ||
            state.TenantId != db.CurrentTenantId || state.Body.Customer == null) throw Missing();
        SheetPriceSourceFenceV1.Enable(db);
        var read = await RequireEstimateRead(access, ct);
        var disclosures = new List<QuoteEstimateDisclosureV1>();
        var versionsHeld = new Dictionary<EstimateVersionRefV2, HeldVersion>();
        var versionNo = number.ToString(CultureInfo.InvariantCulture);
        var customer = state.Body.Customer;
        foreach (var line in state.Body.Lines.Where(item => item.Estimate != null)
            .OrderBy(item => item.Estimate!.Version.EstimateId).ThenBy(item => item.Estimate!.Version.VersionNo))
        {
            var estimate = line.Estimate!;
            var target = estimate.Version;
            var projected = await QuoteBasis(access, target, ct);
            var basis = projected.Basis;
            var master = line.Product ?? throw Missing();
            var product = new EstimatePriceSourceRefV2(master.Owner, ProductKey(master.Id), master.Version, master.Digest, "PRODUCT");
            var tier = basis.Tiers.SingleOrDefault(item => item.Slot == estimate.Slot);
            var original = projected.Original;
            var partner = original.Bindings.SingleOrDefault(binding => binding.Reference == original.Body.Customer)?.Source;
            if (partner == null || partner.Owner != BusinessPartnerIdentityOwnerV1.Owner ||
                partner.Id != customer.Id.ToString("D") || partner.Version != customer.Version || partner.Digest != customer.Digest ||
                basis.ControlRevision != estimate.ControlRevision || basis.SourceSetDigest != estimate.SourceSetDigest ||
                basis.ControlState != "AVAILABLE" || tier == null || tier.Quantity != line.Quantity || tier.Unit != line.Unit ||
                tier.Currency != state.Body.Currency || line.PriceSource == "ESTIMATE_PROPOSED" && tier.ProposedUnitPrice != line.UnitPrice)
                throw Failure("QUOTE_ESTIMATE_MISMATCH", 412);
            var (_, draft, _) = await OpenVersion(access, read, target.EstimateId, target.VersionNo, ct);
            if (draft.BaseCd != state.Body.BaseCd || draft.LegalEntityKey != state.Body.LegalEntityKey) throw Missing();
            var held = await GuardAdoption(access, read, target, estimate.ControlRevision, estimate.AcceptedAssumptions,
                estimate.DisclosureDigest, product, ct);
            versionsHeld.TryAdd(target, held);
            var relation = new EstimatePriceSourceRefV2(QuoteOwner, state.QuoteId.ToString("D"), versionNo,
                FormalQuoteRulesV1.Digest(new { state.TenantId, state.QuoteId, number, target }), "QTN_EST_RELATION");
            var detail = new EstimatePriceSourceRefV2(QuoteOwner, line.LineId.ToString("D"), versionNo,
                FormalQuoteRulesV1.Digest(new { relation, line, projected.Disclosure }), "QTN_EST_DETAIL");
            disclosures.Add(new(line.LineId, target, projected.Disclosure, basis.Proof, relation, detail));
        }

        // 多行共用一组上游锁。收齐全部计算来源后才按稳定次序进入估算根。
        foreach (var id in versionsHeld.Keys.Select(target => target.EstimateId).Distinct().Order())
            await prices.LockEstimateDraft(id, ct);
        foreach (var line in state.Body.Lines.Where(item => item.Estimate != null))
        {
            var estimate = line.Estimate!;
            if (await versions.Control(estimate.Version, ct) is not { State: "AVAILABLE" } current ||
                current.ControlRevision != estimate.ControlRevision) throw Failure("EST_CONTROL_STALE", 412);
        }

        async Task<QuoteSealedV1> Record(QuoteVersionV1 content, string digest, QuoteSealedV1? previous,
            QuoteCommandV1 command, CancellationToken token)
        {
            if (!access.HoldsWriteFence || content.QuoteId != state.QuoteId || content.VersionNo != number || command.Action != "SEAL" ||
                content.Review.ApplicationId == null || digest != FormalQuoteRulesV1.Digest(content) ||
                !content.Disclosures.SequenceEqual(disclosures)) throw Failure("QUOTE_DECISION_MISMATCH");
            var consumer = new EstimatePriceSourceRefV2(QuoteOwner, state.QuoteId.ToString("D"), versionNo, digest, QuotePurpose);
            var decision = new EstimatePriceEvidenceRefV2(QuoteOwner, command.OperationId.ToString("D"),
                FormalQuoteRulesV1.Digest(new { consumer, command, content.Review, access.ReadScopeVersion }));
            var usages = new List<EstimateUseReceiptV2>();
            var corrections = new List<EstimateCorrectionReceiptV2>();
            foreach (var (target, held) in versionsHeld)
            {
                var intent = state.Body.Lines.First(line => line.Estimate?.Version == target).Estimate!;
                usages.Add(await EnlistUse(access, new(target, intent.ControlRevision, QuotePurpose, consumer,
                    FormalQuoteRulesV1.Digest(new { command, consumer, target }), Guid.NewGuid(),
                    intent.AcceptedAssumptions, decision), held, token));
            }
            foreach (var requested in command.Corrections ?? [])
            {
                var old = previous?.Usages.SingleOrDefault(item => item.ReferenceId == requested.ReferenceId);
                if (old == null || old.Digest != requested.OriginalDigest || versionsHeld.ContainsKey(old.Version) ||
                    old.Consumer.Owner != QuoteOwner || old.Consumer.Digest != previous!.Digest ||
                    old.Consumer.Id != consumer.Id || old.Consumer.Purpose != QuotePurpose) throw Failure("EST_CORRECTION_MISMATCH");
                await OpenVersion(access, read, old.Version.EstimateId, old.Version.VersionNo, token);
                corrections.Add(await EnlistCorrection(access, new(requested.CorrectionKey, old.ReferenceId, old.Digest,
                    old.Consumer, consumer, decision, requested.Reason), old, token));
            }
            return new(content, digest, usages.ToArray(), corrections.ToArray());
        }
        return new(disclosures.ToArray(), Record);
    }
}
