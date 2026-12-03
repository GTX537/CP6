using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class RfqRevisionOwner
{
    private async Task SupplierCurrent(Access a, RfqSite site, RfqMapping bp, CancellationToken ct)
    {
        var current = await BusinessPartnerWorkspaceV1.ReadUsePartnerAsync(db, protection, bp.Id, site.Legal, "Supplier",
            long.Parse(bp.Version, CultureInfo.InvariantCulture), ct);
        Require(current.Hash == bp.Digest, "RFQ_SUPPLIER_INELIGIBLE");
        foreach (var group in current.FinanceGroups)
        {
            var access = await Participant(a, OperationsOwnerV1.BusinessPartner, "query", ct);
            var proof = await partnerFinance.EnlistAsync(access, db.Database.CurrentTransaction!.GetDbTransaction(),
                group.BpId, site.Finance ?? throw Missing(), group.Revision.ToString(CultureInfo.InvariantCulture), group.Links, ct);
            Require(proof.Decision == "VALID" && proof.HeldUntilTransactionEnd, "RFQ_SUPPLIER_INELIGIBLE");
        }
    }

    private async Task<RfqSite> SupplierUse(Access a, RfqDoc parent, string supplierKey, Guid command, CancellationToken ct)
    {
        var site = a.Site(parent.Site);
        var pinned = Parse<RfqContent<System.Text.Json.JsonElement>>(parent.Content).Sources
            .Where(s => s.Kind == "SUPPLIER" && s.Key == supplierKey).Distinct().ToArray();
        Require(pinned.Length == 1, "RFQ_SUPPLIER_INELIGIBLE");
        var source = await Source(a, site, "SUPPLIER", supplierKey, pinned[0].Version, ct);
        var bp = Parse<RfqMapping>(source.Body);
        var identity = parent.Id.ToString("D") + "/" + supplierKey;
        var effect = new BpUseSourceRef(BpUseParticipant.PurchaseOwner, identity, parent.Revision.ToString(CultureInfo.InvariantCulture),
            parent.Hash, "PURCHASE_NEW_SOURCE");
        var useKey = new Guid(System.Security.Cryptography.SHA256.HashData(Canonical(new { command, supplierKey })).AsSpan(0, 16));
        var request = new VerifiedBpUseRequest(Tenant, site.Legal, bp.Id, null, effect.Purpose, effect,
            long.Parse(bp.Version, CultureInfo.InvariantCulture), null, useKey, a.Actor.UserId.ToString("D"), identity);
        if (site.Finance is Guid context)
            request = request with { Finance = new(await Participant(a, OperationsOwnerV1.BusinessPartner, "query", ct), partnerFinance, context) };
        var used = await new BpUseParticipant(db, protection, clock).EnlistAsync(db.Database.CurrentTransaction!.GetDbTransaction(), request, ct);
        Require(used.Receipt.Bp.ContentHash == bp.Digest && used.Receipt.Bp.BpCd == supplierKey, "RFQ_SUPPLIER_INELIGIBLE");
        return site;
    }

    private async Task<(RfqDecisionProof Proof, RfqSourceOriginal[] Sources)> ApprovalProof(Access a, RfqDoc doc, string purpose, CancellationToken ct)
    {
        var site = a.Site(doc.Site);
        var sources = new List<RfqSourceOriginal>();
        // 只有受信采集入口能提供针对准确内容的矩阵结论。空审批和客户端自报状态都没有效力。
        var row = await Pin(a, site, "APPROVAL", purpose + "/" + doc.Id.ToString("D"), null, sources, ct);
        var proof = Parse<RfqDecisionProof>(row.Body);
        Require(proof.Subject == doc.Id && proof.Purpose == purpose && proof.ContentHash == doc.Hash &&
            proof.ValidUntil > clock.GetUtcNow() && proof.Decision is "APPROVED" or "NOT_REQUIRED_WITH_POLICY" or "REJECTED",
            "RFQ_APPROVAL_CONTENT_CHANGED", 409);
        await Pin(a, site, proof.PolicyRef, sources, ct);
        await Pin(a, site, proof.EvidenceRef, sources, ct);
        a.Pin(proof.ValidUntil);
        return (proof, sources.ToArray());
    }

    private async Task<Result> Issue(Access a, RfqDoc doc, Guid key, byte[] raw, CancellationToken ct)
    {
        var issue = Parse<RfqIssue>(raw); Cas(doc, issue.ExpectedVersion);
        Require((await States(doc.Id, ct)).Length == 0, "RFQ_STATE_CONFLICT", 409);
        var draft = Data<RfqDraft>(doc);
        Require(!string.IsNullOrWhiteSpace(draft.Title) && draft.ReplyDeadline > clock.GetUtcNow() && draft.Lines.Length > 0 &&
            draft.Suppliers.Length > 0 && draft.Lines.All(l => l.ItemKey != null && l.RequestUom != null && l.DestinationKey != null &&
            l.RequestedQty != null && l.TechnicalBasis?.Result is "APPLICABLE" or "NOT_APPLICABLE_WITH_BASIS" &&
            (draft.Purpose == "MARKET" || l.SourceLinks.Length > 0)), "RFQ_SOURCE_INVALID");
        Require(Math.Abs((issue.EffectiveAt - clock.GetUtcNow()).TotalSeconds) <= 60, "RFQ_SCOPE_CONFLICT", 409);
        var (proof, sources) = await ApprovalProof(a, doc, "RFQ_ISSUE", ct);
        if (proof.Decision == "REJECTED")
        {
            doc = await SaveState(doc, "REJECTED", sources, new { proof }, ct);
            return new(doc, "ISSUE_REJECTED", 422, a.Site(doc.Site), RejectionCode: "RFQ_APPROVAL_REJECTED");
        }
        if (issue.ApprovalIntentId != null) Require(Id(issue.ApprovalIntentId) == Id(proof.EvidenceRef.Id), "RFQ_APPROVAL_SUBJECT_MISMATCH", 409);
        foreach (var supplier in draft.Suppliers.OrderBy(x => x.SupplierKey, StringComparer.Ordinal))
            await SupplierUse(a, doc, supplier.SupplierKey, key, ct);
        foreach (var item in draft.Lines.Select(l => l.ItemKey!).Distinct(StringComparer.Ordinal))
            await ItemCurrent(a, doc, item, ct);
        foreach (var line in draft.Lines) await VerifyTechnical(a, a.Site(doc.Site), line.TechnicalBasis, ct);
        // 发送由投递 Owner 确认，本事务只固定发行与各收件人的披露凭据。
        var pinned = sources.ToList();
        await BindIssue(a, doc, issue, pinned, ct);
        foreach (var invitation in draft.Suppliers)
            foreach (var attachment in draft.AttachmentRefs)
            {
                var subject = Hash(Canonical(new { attachment, invitation.SupplierKey, invitation.RecipientKey }));
                var permission = await Pin(a, a.Site(doc.Site), "RECIPIENT_DISCLOSURE", subject, null, pinned, ct);
                Require(permission.Provider == "DISCLOSURE", "RFQ_DISCLOSURE_REQUIRED");
                var grant = Parse<RfqDisclosureProof>(permission.Body);
                Require(grant.Allowed && grant.Purpose == "RFQ_ISSUE" && grant.Attachment == attachment &&
                    grant.SupplierKey == invitation.SupplierKey && grant.RecipientKey == invitation.RecipientKey &&
                    grant.ValidUntil > clock.GetUtcNow(), "RFQ_DISCLOSURE_REQUIRED");
                a.Pin(grant.ValidUntil);
            }
        doc = await SaveState(doc, "ISSUED", pinned.ToArray(), new { proof, issuedAt = clock.GetUtcNow(), draft.Suppliers }, ct);
        return new(doc, "RFQ_REVISION_ISSUED", 200, a.Site(doc.Site));
    }

    private async Task VerifyTechnical(Access a, RfqSite site, RfqTechnical? basis, CancellationToken ct)
    {
        var reference = basis?.EvidenceRef ?? throw Error("RFQ_TECHNICAL_BLOCKED");
        var current = await Source(a, site, reference.Owner, reference.Id, null, ct);
        Require(current.Version == reference.Version && current.Provider == "TECHNICAL", "RFQ_TECHNICAL_BLOCKED");
        var proof = Parse<RfqTechnicalProof>(current.Body);
        Require(proof.Purpose == basis!.Purpose && proof.ItemKey == basis.ItemKey && proof.SiteKey == site.Site &&
            proof.RevisionRef == basis.RevisionRef && proof.Result == basis.Result && proof.Result is "APPLICABLE" or "NOT_APPLICABLE_WITH_BASIS" &&
            proof.ValidFrom <= clock.GetUtcNow() && proof.ValidUntil > clock.GetUtcNow(), "RFQ_TECHNICAL_BLOCKED");
        a.Pin(proof.ValidUntil);
    }

    private async Task ItemCurrent(Access a, RfqDoc revision, string key, CancellationToken ct)
    {
        var original = Parse<RfqContent<System.Text.Json.JsonElement>>(revision.Content).Sources.Single(s => s.Kind == "ITEM" && s.Key == key);
        var mapping = Parse<RfqMapping>((await Source(a, a.Site(revision.Site), original.Kind, original.Key, original.Version, ct)).Body);
        var access = await Participant(a, OperationsOwnerV1.Product, "query", ct);
        var item = await CommercialProductIdentityReader.ReadOwnedAsync(db, access, mapping.Id, long.Parse(mapping.Version, CultureInfo.InvariantCulture), ct);
        Require(item.IsCurrent && item.EffectiveState == "APPROVED", "RFQ_ITEM_INELIGIBLE");
    }

    private async Task<RfqBasisLine> CommercialRow(Access a, RfqDoc revision, RfqDoc quote, RfqQuoteLine line,
        string quantity, RfqRef[]? selectedGrants, DateTimeOffset at, List<RfqSourceOriginal> sources, CancellationToken ct)
    {
        var draft = Data<RfqDraft>(revision);
        var quoted = Data<RfqQuoteInput>(quote);
        if (quote.Root != revision.Root || Id(quoted.RfqRevisionId) != revision.Id) throw Missing();
        await QuoteCurrent(a, quote, Id(line.QuoteLineId!), at, ct);
        var rfqLine = draft.Lines.Single(l => l.LineId == line.RfqLineId);
        Require(line.Bid == "QUOTED" && line.Terms is { CurrencyCode: not null, TermsEvidenceRef: not null }
            && rfqLine.ItemKey != null && rfqLine.RequestUom != null && rfqLine.DestinationKey != null);
        var terms = line.Terms!;
        await ItemCurrent(a, revision, rfqLine.ItemKey!, ct);
        var technical = rfqLine.TechnicalBasis;
        await VerifyTechnical(a, a.Site(revision.Site), technical, ct);
        Require(technical?.EvidenceRef != null && technical.Result is "APPLICABLE" or "NOT_APPLICABLE_WITH_BASIS" &&
            (line.OfferedTechnicalBasis == null || line.OfferedTechnicalBasis == technical) && string.IsNullOrEmpty(line.DeviationText),
            "RFQ_TECHNICAL_BLOCKED");
        var qty = decimal.Parse(DecimalText(quantity, 19, 6), CultureInfo.InvariantCulture);
        Require(qty > 0, "RFQ_SOURCE_INVALID");
        var site = a.Site(revision.Site);
        var quoteSources = Parse<RfqContent<System.Text.Json.JsonElement>>(quote.Content).Sources;
        var supplierVersion = quoteSources.Single(s => s.Kind == "SUPPLIER" && s.Key == quoted.SupplierKey);
        var bp = await Pin(a, site, supplierVersion.Kind, supplierVersion.Key, supplierVersion.Version, sources, ct);
        await SupplierCurrent(a, site, Parse<RfqMapping>(bp.Body), ct);
        var adapter = await Pin(a, site, terms.TermsEvidenceRef!, sources, ct);
        Require(adapter.Provider == "TERMS", "RFQ_TERMS_INCOMPLETE");
        var mapping = Parse<RfqAdapterTerms>(adapter.Body);
        Require(line.OfferedQty != null || mapping.CoversRequestedQty, "RFQ_QUOTE_QUANTITY_UNPROVEN");
        Require(line.OfferedQty == null || qty <= decimal.Parse(DecimalText(line.OfferedQty, 19, 6), CultureInfo.InvariantCulture),
            "RFQ_SHARE_CONFLICT");
        Require(mapping.RequestUom == rfqLine.RequestUom && mapping.QuoteUom == terms.QuoteUom &&
            mapping.ThresholdUom == terms.ThresholdUom, "RFQ_UOM_UNPROVEN");
        foreach (var reference in Evidence(mapping).Distinct()) await Pin(a, site, reference, sources, ct);
        var quotedCurrency = quoteSources.Single(s => s.Kind == "CURRENCY" && s.Key == terms.CurrencyCode);
        var currency = Parse<RfqMapping>((await Pin(a, site, "CURRENCY", terms.CurrencyCode!, quotedCurrency.Version, sources, ct)).Body);
        var reader = await Participant(a, OperationsOwnerV1.CurrencyPolicy, "query", ct);
        var policy = await CurrencyPolicyOwnerV1.ReadOwnedAsync(db, reader, currency.Id, long.Parse(currency.Version, CultureInfo.InvariantCulture), ct);
        Require(policy.IsCurrent && policy.Policy.Enabled == true && policy.Policy.MinorDigits.HasValue, "RFQ_AMOUNT_POLICY_REQUIRED");
        var shares = new List<RfqShare>();
        string? requirement = null;
        if (rfqLine.SourceLinks.Length == 0)
            await IssueCurrent(site, revision.Id, Id(rfqLine.LineId!), "MARKET/" + revision.Root.ToString("D") + "/" + rfqLine.LineId, "1", ct);
        foreach (var link in rfqLine.SourceLinks)
        {
            var source = RfqSourceObservation.Read((await Pin(a, site, link.ObservationRef, sources, ct)).Body);
            await IssueCurrent(site, revision.Id, Id(rfqLine.LineId!), source.ScopeAtomKey, source.Epoch, ct);
            if (selectedGrants == null || !selectedGrants.Contains(source.GrantRef)) continue;
            var actual = await pr.RfqLeaf(db.Database.CurrentTransaction!.GetDbTransaction(), source.PrId, source.GrantId,
                source.PrRevision, true, null, ct);
            a.Pin(actual.Expires);
            Require(actual.Site == site.Site && actual.Legal == site.Legal && actual.Item == rfqLine.ItemKey &&
                actual.Share.UomCode == rfqLine.RequestUom && source.Responsibility == link.Responsibility, "RFQ_SOURCE_INVALID");
            Require(source.RequirementKind is "NONE" or "REQUESTED" or "HARD" && (requirement == null || requirement == source.RequirementKind),
                "RFQ_SOURCE_INVALID");
            requirement = source.RequirementKind;
            shares.Add(actual.Share with
            {
                GrantRef = source.GrantRef,
                NativeGrant = source.GrantId,
                PrRevision = source.PrRevision,
                ScopeAtomKey = Key(source.ScopeAtomKey),
                Epoch = Key(source.Epoch)
            });
        }
        if (selectedGrants != null) Require(selectedGrants.Length > 0 && shares.Count == selectedGrants.Length &&
            shares.Select(s => s.GrantRef).ToHashSet().SetEquals(selectedGrants), "RFQ_SHARE_CONFLICT");
        var delivery = terms.Delivery;
        string resolution;
        if (delivery.PromisedDate is { } promised && delivery.LeadDays == null)
        {
            Require(requirement != "HARD" || rfqLine.RequiredDate.HasValue && promised <= rfqLine.RequiredDate, "RFQ_DELIVERY_BLOCKED");
            resolution = "FIXED_DATE";
        }
        else
        {
            Require(delivery.StartBasis == "PO_CONFIRMED" && delivery.LeadDays is >= 0 && delivery.PromisedDate == null &&
                requirement != "HARD" && delivery.LeadDayKind is "WORKING_DAY" or "CALENDAR_DAY" &&
                (delivery.LeadDayKind != "WORKING_DAY" || delivery.CalendarRef != null), "RFQ_DELIVERY_BLOCKED");
            resolution = "PENDING_PO_CONFIRMED";
        }
        var compatibility = new RfqGroupKey(quoted.SupplierKey, site.Site, terms.CurrencyCode!, rfqLine.DestinationKey!,
            mapping.PaymentTermsRef, mapping.PricingScopeRef, mapping.AdapterContractRef);
        var rounding = new RfqRounding(policy.Policy.MinorDigits!.Value, policy.Policy.Rounding, new(currency.Owner, currency.Id.ToString("D"), currency.Version));
        return new(revision.Id, Id(line.RfqLineId), Guid.NewGuid(), quote.Id, Id(line.QuoteLineId!), rfqLine.ItemKey!, quantity,
            rfqLine.RequestUom!, compatibility, terms, shares.ToArray(), rfqLine.RequiredDate, mapping.ToQuoteUom, mapping.ToThresholdUom, rounding,
            technical, requirement, resolution, line.OfferedQty, rfqLine.RequestedQty);
    }

    internal static RfqMoneyComponent[] ComparisonComponents(RfqPricedLine priced, string currency, RfqRounding rounding,
        RfqAmountPolicy? policy, RfqRef policyRef)
    {
        var terms = priced.Source.Terms;
        Require(terms.Tax.Mode is "INCLUDED" or "EXEMPT_WITH_BASIS", "RFQ_AMOUNT_POLICY_REQUIRED");
        var known = new Dictionary<string, RfqCharge>(StringComparer.Ordinal);
        var components = new List<RfqMoneyComponent>();
        void Add(string key, string? amount, string from, string inclusion, RfqRef origin)
        {
            var target = amount;
            RfqRef? rateRef = null;
            if (amount != null && from != currency)
            {
                var matches = policy?.Rates.Where(r => r.FromCurrency == from && r.ToCurrency == currency && r.AmountUsage == "CONVERT").ToArray();
                Require(matches is { Length: 1 }, "RFQ_FX_CONVERSION_REQUIRED");
                var rate = matches![0];
                target = RfqCommercialBasis.ConvertAmount(amount, rate.Rate, rounding);
                rateRef = rate.EvidenceRef;
            }
            components.Add(new(key, amount, from, target, currency, inclusion, rateRef, [origin, policyRef, rounding.Evidence]));
        }
        Add("GOODS", priced.GoodsAmount, terms.CurrencyCode!, "CANONICAL", terms.TermsEvidenceRef!);
        foreach (var charge in terms.Charges)
        {
            Require(charge.SourceRef != null && charge.OccurrenceKey != null && charge.Knownness != "UNKNOWN");
            Require(known.TryAdd(charge.OccurrenceKey!, charge), "RFQ_FEE_OCCURRENCE_CONFLICT");
            if (charge.Knownness == "INCLUDED" || charge.Knownness == "NOT_APPLICABLE_WITH_BASIS")
            {
                Require(charge.Amount == null && (charge.Knownness == "INCLUDED") == !string.IsNullOrEmpty(charge.IncludedInComponentKey));
                Add("FEE/" + charge.OccurrenceKey, null, charge.CurrencyCode ?? terms.CurrencyCode!, "DERIVED", charge.SourceRef!);
                continue;
            }
            Require(charge.Knownness == "KNOWN" && charge.Amount != null && charge.CurrencyCode != null);
            Add("FEE/" + charge.OccurrenceKey, DecimalText(charge.Amount!, 19, 4), charge.CurrencyCode!, "CANONICAL", charge.SourceRef!);
        }
        return components.ToArray();
    }

    private async Task<(RfqDoc Revision, RfqComparisonBody Body, List<RfqSourceOriginal> Sources, HashSet<Guid> Links)>
        CompareQuotes(Access a, RfqCompare input, CancellationToken ct)
    {
        var revision = await Readable(a, Id(input.RfqRevisionId), "RFQ_REVISION", ct);
        Require(input.Mode == revision.Purpose && input.Lines.Length is > 0 and <= 200 &&
            input.Lines.DistinctBy(l => l.RfqLineId).Count() == input.Lines.Length, "RFQ_INVALID_INPUT", 400);
        await RequireState(revision, "ISSUED", ct);
        var site = a.Site(revision.Site);
        var sources = new List<RfqSourceOriginal>();
        var amountSource = await Pin(a, site, input.AmountPolicyRef, sources, ct);
        RfqAmountPolicy? policy = null;
        if (amountSource.Provider == "AMOUNT_POLICY")
        {
            policy = Parse<RfqAmountPolicy>(amountSource.Body);
            Require(site.Mode == "SIMULATED" && policy.ComparisonCurrency == input.ComparisonCurrency && policy.Stage == "PER_COMPONENT" &&
                policy.ValidFrom <= input.EvaluationAt && policy.ValidTo > input.EvaluationAt, "RFQ_AMOUNT_POLICY_REQUIRED");
            foreach (var rate in policy.Rates)
                Require((await Pin(a, site, rate.EvidenceRef, sources, ct)).Provider == "EVIDENCE", "RFQ_FX_CONVERSION_REQUIRED");
        }
        var mapping = Parse<RfqMapping>((await Pin(a, site, "CURRENCY", input.ComparisonCurrency, null, sources, ct)).Body);
        var currency = await CurrencyPolicyOwnerV1.ReadOwnedAsync(db, await Participant(a, OperationsOwnerV1.CurrencyPolicy, "query", ct),
            mapping.Id, long.Parse(mapping.Version, CultureInfo.InvariantCulture), ct);
        Require(currency.IsCurrent && currency.Policy.Enabled == true && currency.Policy.MinorDigits.HasValue, "RFQ_AMOUNT_POLICY_REQUIRED");
        var targetRounding = new RfqRounding(currency.Policy.MinorDigits!.Value, currency.Policy.Rounding,
            new("CURRENCY", input.ComparisonCurrency, sources.Last(s => s.Kind == "CURRENCY" && s.Key == input.ComparisonCurrency).Version));
        var candidates = new List<RfqCompared>();
        var evaluated = new List<RfqPricedLine>();
        var links = new HashSet<Guid> { revision.Id };
        foreach (var member in input.Lines)
        {
            Require(member.QuoteVersionIds.Length > 0 && member.QuoteVersionIds.Distinct().Count() == member.QuoteVersionIds.Length,
                "RFQ_INVALID_INPUT", 400);
            var lineId = Id(member.RfqLineId);
            foreach (var quoteKey in member.QuoteVersionIds)
            {
                var quote = await Readable(a, Id(quoteKey), "QUOTE_VERSION", ct);
                links.Add(quote.Id);
                var data = Data<RfqQuoteInput>(quote);
                var line = data.Lines.SingleOrDefault(l => l.RfqLineId == member.RfqLineId) ?? throw Error("RFQ_SOURCE_INVALID");
                Require(quote.Root == revision.Root && Id(data.RfqRevisionId) == revision.Id, "RFQ_SOURCE_INVALID");
                string? goods = null, total = null;
                string[] reasons = [];
                RfqMoneyComponent[] components = [];
                try
                {
                    var row = await CommercialRow(a, revision, quote, line, member.EvaluationQty, null, input.EvaluationAt, sources, ct);
                    Require(member.EvaluationUom == row.UomCode, "RFQ_UOM_UNPROVEN");
                    var priced = RfqCommercialBasis.Evaluate(row, input.EvaluationAt);
                    goods = priced.GoodsAmount;
                    components = ComparisonComponents(priced, input.ComparisonCurrency, targetRounding, policy, input.AmountPolicyRef);
                    total = RfqCommercialBasis.Total(components.Select(c => c.ComparisonAmount).OfType<string>());
                    evaluated.Add(priced);
                }
                catch (OrderPriceCorrectionException e) when (e.Status == 422) { reasons = [e.Message]; }
                candidates.Add(new(lineId, quote.Id, Id(line.QuoteLineId!), data.SupplierKey, total != null, goods, total, reasons, null, components));
            }
        }
        foreach (var group in candidates.Where(c => c.Comparable).GroupBy(c => c.RfqLineId).ToArray())
        {
            var ordered = group.Select(c => decimal.Parse(c.ComparableAmount!, CultureInfo.InvariantCulture)).Distinct().Order().ToArray();
            foreach (var candidate in group)
                candidates[candidates.IndexOf(candidate)] = candidate with { Rank = Array.IndexOf(ordered, decimal.Parse(candidate.ComparableAmount!, CultureInfo.InvariantCulture)) + 1 };
        }
        string? complete = null;
        if (candidates.All(c => c.Comparable) && candidates.Count == input.Lines.Length)
        {
            var fees = evaluated.SelectMany(row => row.Source.Terms.Charges.Where(c => c.Knownness == "KNOWN")
                .Select(charge => (row.Source.Group, Charge: charge with { ChargeId = null }))).GroupBy(x => x.Charge.OccurrenceKey);
            var amounts = candidates.Select(c => c.Components.Single(x => x.ComponentKey == "GOODS").ComparisonAmount!).ToList();
            var conflict = false;
            foreach (var occurrence in fees)
            {
                var item = occurrence.First();
                if (occurrence.Skip(1).Any(x => x != item || item.Charge.Scope != "GROUP")) { conflict = true; break; }
                amounts.Add(candidates.SelectMany(c => c.Components).First(c => c.ComponentKey == "FEE/" + occurrence.Key).ComparisonAmount!);
            }
            if (!conflict) complete = RfqCommercialBasis.Total(amounts);
        }
        return (revision, new(input, candidates.ToArray(), complete), sources, links);
    }

    internal Task<object> PreviewComparison(RfqCompare input, CancellationToken ct) => Run<object>(false, async (a, t) =>
    {
        if (!a.Can("compare") || !a.Fields.Fields["Commercial"].CanRead) throw Missing();
        var comparison = await CompareQuotes(a, input, t);
        return new
        {
            comparison.Body.Input,
            comparison.Body.Candidates,
            comparison.Body.CompleteTotal,
            inputHash = Hash(Canonical(input)),
            evidenceMode = a.Site(comparison.Revision.Site).Mode
        };
    }, ct);

    private async Task<Result> Compare(Access a, byte[] raw, CancellationToken ct)
    {
        var saved = await CompareQuotes(a, Parse<RfqCompare>(raw), ct);
        var doc = await Save(a, saved.Revision.Root, "COMPARISON", Guid.NewGuid(), null, saved.Body, saved.Sources, raw, saved.Links, ct);
        return new(doc, "COMPARISON_SAVED", 201, a.Site(doc.Site));
    }

    private async Task<Result> Decide(Access a, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqDecisionInput>(raw); Reason(input.Reason);
        var comparison = await Readable(a, Id(input.ComparisonId), "COMPARISON", ct);
        var compared = Data<RfqComparisonBody>(comparison);
        var revision = await Readable(a, Id(compared.Input.RfqRevisionId), "RFQ_REVISION", ct);
        Require(input.Purpose == "PROCUREMENT_SELECTION" && revision.Purpose == "PROCUREMENT" && input.Allocations.Length is > 0 and <= 200,
            "RFQ_SOURCE_INVALID");
        var sources = new List<RfqSourceOriginal>(); var rows = new List<RfqBasisLine>();
        foreach (var pick in input.Allocations)
        {
            var candidate = compared.Candidates.SingleOrDefault(c => c.RfqLineId == Id(pick.RfqLineId) && c.QuoteVersionId == Id(pick.QuoteVersionId) &&
                c.QuoteLineId == Id(pick.QuoteLineId) && c.SupplierKey == pick.SupplierKey) ?? throw Error("RFQ_SOURCE_INVALID");
            Require(candidate.Comparable && pick.AllocationId == null, "RFQ_TERMS_INCOMPLETE");
            var quote = await Readable(a, candidate.QuoteVersionId, "QUOTE_VERSION", ct);
            var line = Data<RfqQuoteInput>(quote).Lines.Single(l => l.QuoteLineId == pick.QuoteLineId);
            var row = await CommercialRow(a, revision, quote, line, pick.Qty, pick.SourceShareGrantRefs, clock.GetUtcNow(), sources, ct);
            Require(row.UomCode == pick.UomCode, "RFQ_UOM_UNPROVEN");
            rows.Add(row);
        }
        RfqCommercialBasis.Freeze(rows.ToArray(), clock.GetUtcNow());
        var prior = input.PredecessorDecisionId == null ? null : await Readable(a, Id(input.PredecessorDecisionId), "SELECTION", ct);
        if (input.Replacement is { } replacement) await Pin(a, a.Site(revision.Site), replacement.PolicyRef, sources, ct);
        Require(prior == null || prior.Root == revision.Root, "RFQ_BINDING_CONFLICT", 409);
        var doc = await Save(a, revision.Root, "SELECTION", prior?.Family ?? Guid.NewGuid(), prior, new RfqSelectionBody(revision.Id, input, rows.ToArray()),
            sources, raw, [comparison.Id, .. rows.Select(r => r.QuoteVersionId)], ct);
        return new(doc, "DECISION_DRAFT_CREATED", 201, a.Site(doc.Site));
    }
}
