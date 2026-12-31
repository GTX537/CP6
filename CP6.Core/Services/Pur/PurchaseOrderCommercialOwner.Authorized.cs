using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

internal sealed record PoAuthorizedGrant(Guid PrId, Guid GrantId, long PrRevision, long ExpectedVersion, string Quantity, string UomCode);
internal sealed record PoScheduleAllocation(string Quantity, Guid[] Grants);
internal sealed record PoControlUse(Guid CreationKey, Guid Buyer, string SiteKey, string SupplierKey, string ApprovedContentHash,
    bool Permitted, DateTimeOffset ValidUntil);
internal sealed record PoAuthorizedLine(Guid DraftLineId, string ItemKey, RfqMapping Product, string Quantity, string UomCode,
    string GoodsAmount, RfqAppliedTier[] AppliedTiers, RfqTerms Terms, DateOnly? RequiredDate, string RequirementKind,
    RfqRef TechnicalRef, PoAuthorizedGrant[] Grants, PoScheduleAllocation[]? Schedules = null,
    PurchaseOrderCommercialOwner.RequiredDelivery? DeliveryRequirement = null);
internal sealed record PoAuthorizedBundle(Guid CreationKey, string SupplierKey, RfqMapping Supplier, string SiteKey, string Legal,
    string Mode, string Currency, RfqMapping CurrencyRef, string OrderKind, Guid Buyer, Guid? FinanceContext, DateTimeOffset ValidUntil,
    RfqRef ControlUseRef, PoAuthorizedLine[] Lines, RfqRef[] CommercialRefs, string? LedgerCurrency = null, PoRate? Fx = null);
internal sealed record PoAuthorizedCreate(string SiteKey, RfqRef AuthorizedBundleRef, string ExpectedValidatedSnapshotHash);

public sealed partial class PurchaseOrderCommercialOwner
{
    private static string BundleHash(PoAuthorizedBundle basis) => Hash(Canonical(basis));
    private async Task<OperationsAccessV1> Participant(Access a, string resource, string action, CancellationToken ct)
    {
        var part = new OperationsAccessV1(db, authority, await authority.AuthorityAsync(resource, action, ct));
        a.FinalChecks.Add(t => authority.ValidateFinalAuthorityAsync(part, a.Actor.UserId, t));
        return part;
    }

    private async Task CheckAuthorized(Access a, Site site, PoAuthorizedBundle basis, bool current, CancellationToken ct,
        PurchaseReceiptDisclosureV1? admission = null, Dictionary<Guid, RfqShare>? forClaim = null)
    {
        if (site.SiteKey != basis.SiteKey || site.Legal != basis.Legal || site.Mode != basis.Mode || basis.FinanceContext != site.FinanceContext) throw Missing();
        Require(partners != null && protection != null, "PO_OWNER_ATOMICITY_UNAVAILABLE", 503);
        if (current)
        {
            Require(basis.ValidUntil > clock.GetUtcNow() && basis.OrderKind is "STANDARD" or "SUBCONTRACT" &&
                basis.Lines.Length is > 0 and <= 200, "PO_AUTHORIZATION_NOT_CURRENT");
            Require(!string.IsNullOrWhiteSpace(basis.LedgerCurrency) &&
                (basis.Fx != null || basis.LedgerCurrency == basis.Currency), "PO_FX_USE_REQUIRED");
            a.Pin(basis.ValidUntil);
        }
        if (basis.Fx is { } rate)
        {
            Require(rate.SelectionId != Guid.Empty && basis.CommercialRefs.Contains(rate.SourceRef) &&
                rate.SourceRef.Owner == "PO_FX_MAPPING" && rate.Mapping.BaseCurrency == basis.LedgerCurrency &&
                rate.Mapping.QuoteCurrency == basis.Currency && Number(rate.Rate, 28, 12) > 0, "PO_FX_USE_REQUIRED");
            var exact = Parse<RfqFxMapping>((await ReadEvidence(a, site, rate.SourceRef, current, ct)).Body);
            Require(exact == rate.Mapping, "PO_FX_USE_CONFLICT", 409);
        }
        long VersionOf(RfqMapping r) => long.TryParse(r.Version, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0
            ? n : throw Error("PO_SOURCE_VERSION_INVALID");
        var bp = basis.Supplier;
        var bpAccess = await Participant(a, OperationsOwnerV1.BusinessPartner, OperationsOwnerV1.BusinessPartnerProfileQuery, ct);
        if (bp.Owner != BusinessPartnerWorkspaceV1.DirectoryOwner ||
            await partners!.ReadSupplierReference(bpAccess, site.Legal, bp.Id, VersionOf(bp), bp.Digest, ct) != basis.SupplierKey) throw Missing();
        if (current)
        {
            var now = await BusinessPartnerWorkspaceV1.ReadUsePartnerAsync(db, protection!, bp.Id, site.Legal, "Supplier", VersionOf(bp), ct);
            Require(now.Hash == bp.Digest, "PO_SUPPLIER_INELIGIBLE");
            foreach (var group in now.FinanceGroups)
            {
                var finance = partnerFinance ?? throw Error("PO_FINANCE_SCOPE_REQUIRED", 503);
                var access = await Participant(a, OperationsOwnerV1.BusinessPartner, "query", ct);
                var proof = await finance.EnlistAsync(access, Transaction, group.BpId, basis.FinanceContext ?? throw Error("PO_FINANCE_SCOPE_REQUIRED"),
                    group.Revision.ToString(CultureInfo.InvariantCulture), group.Links, ct);
                Require(proof.Decision == "VALID" && proof.HeldUntilTransactionEnd, "PO_SUPPLIER_INELIGIBLE");
            }
        }
        var cur = basis.CurrencyRef;
        var currency = await CurrencyPolicyOwnerV1.ReadOwnedAsync(db, await Participant(a, OperationsOwnerV1.CurrencyPolicy, "query", ct), cur.Id, VersionOf(cur), ct);
        if (currency.Reference.Owner != cur.Owner || currency.Reference.Digest != cur.Digest || currency.Policy.Code != basis.Currency) throw Missing();
        if (current) Require(currency.IsCurrent && currency.Policy.Enabled == true, "PO_CURRENCY_UNAVAILABLE");
        Require(basis.ControlUseRef.Owner == "PO_SOURCE_CONTROL", "PO_SOURCE_AUTHORIZATION_REQUIRED");
        var control = Parse<PoControlUse>((await ReadEvidence(a, site, basis.ControlUseRef, current, ct)).Body);
        Require(control.CreationKey == basis.CreationKey && control.SiteKey == site.SiteKey && control.Buyer == basis.Buyer &&
            control.SupplierKey == basis.SupplierKey && control.ApprovedContentHash == Hash(Canonical(basis.Lines)), "PO_SOURCE_AUTHORIZATION_REQUIRED");
        if (current)
        {
            Require(control.Permitted && control.ValidUntil > clock.GetUtcNow(), "PO_SOURCE_AUTHORIZATION_REQUIRED");
            a.Pin(control.ValidUntil);
        }
        foreach (var reference in basis.CommercialRefs) await ReadEvidence(a, site, reference, false, ct);
        var productAccess = await Participant(a, OperationsOwnerV1.Product, "query", ct);
        foreach (var line in basis.Lines)
        {
            var terms = line.Terms;
            var references = new[]{terms.TermsEvidenceRef,terms.ZeroPriceEvidenceRef,terms.Tax.PolicyRef,terms.Delivery.CalendarRef,
                terms.Validity.SourceDeclarationRef,terms.Validity.ApplicablePolicyRef}.Concat(terms.Charges.Select(c => c.SourceRef));
            foreach (var reference in references.OfType<RfqRef>().Distinct())
                if (!basis.CommercialRefs.Contains(reference)) throw Missing();
            if (current)
            {
                RfqCommercialBasis.CheckKnownTerms(terms);
                Require(terms.Tax.Mode is "EXEMPT_WITH_BASIS" or "INCLUDED" or "EXCLUDED" && terms.Validity.From <= clock.GetUtcNow() &&
                    (terms.Validity.Kind == "END_AT" && terms.Validity.To > clock.GetUtcNow() || terms.Validity.Kind == "NO_END" &&
                    terms.Validity.To == null && terms.Validity.SourceDeclarationRef != null && terms.Validity.ApplicablePolicyRef != null),
                    "PO_COMMERCIAL_BASIS_REQUIRED");
                if (terms.Validity.To is { } expires) a.Pin(expires);
            }
            var product = await CommercialProductIdentityReader.ReadOwnedAsync(db, productAccess, line.Product.Id, VersionOf(line.Product), ct);
            if (product.Reference.Owner != line.Product.Owner || product.ProductCode != line.ItemKey || product.Digest != line.Product.Digest) throw Missing();
            if (current)
            {
                var latest = await CommercialProductIdentityReader.ReadOwnedAsync(db, productAccess, line.Product.Id, null, ct);
                Require(latest.Reference == product.Reference, "PO_ITEM_NOT_CURRENT");
            }
            var tech = Parse<RfqTechnicalProof>((await ReadEvidence(a, site, line.TechnicalRef, current, ct)).Body);
            await ReadEvidence(a, site, tech.AuthorityRef, false, ct);
            if (tech.RevisionRef != null) await ReadEvidence(a, site, tech.RevisionRef, false, ct);
            Require(tech.ItemKey == line.ItemKey && tech.SiteKey == site.SiteKey && tech.Purpose == "PURCHASE", "PO_TECHNICAL_UNPROVEN");
            if (current)
            {
                Require(tech.Result is "APPLICABLE" or "NOT_APPLICABLE_WITH_BASIS" && tech.ValidFrom <= clock.GetUtcNow() &&
                    tech.ValidUntil > clock.GetUtcNow(), "PO_TECHNICAL_UNPROVEN");
                a.Pin(tech.ValidUntil);
            }
            foreach (var grant in line.Grants)
            {
                var original = new PurchaseReceiptPrGrantV1(grant.PrId, grant.GrantId, grant.PrRevision);
                if (admission != null && !admission.Locks.PrGrants.Contains(original)) throw BpUseScopeGate.LockUnproven();
                var leaf = admission != null ? await pr.RfqLeafForAdmissionAsync(Transaction, original, ct)
                    : a.ReceiptDiscovery != null ? await pr.RfqLeafForDiscoveryAsync(Transaction, original, ct)
                    : await pr.RfqLeaf(Transaction, grant.PrId, grant.GrantId, grant.PrRevision, false, null, ct, newReference: current);
                if (leaf.Site != site.SiteKey || leaf.Legal != site.Legal || leaf.Environment != site.Mode || leaf.Item != line.ItemKey) throw Missing();
                if ((admission != null || a.ReceiptDiscovery != null) && (leaf.Share.UomCode != grant.UomCode ||
                    Number(leaf.Share.Quantity, 19, 6) != Number(grant.Quantity, 19, 6))) throw Missing();
                a.Pin(leaf.Expires);
                if (forClaim != null)
                    Require(forClaim.TryAdd(grant.GrantId, leaf.Share with { NativeGrant = grant.GrantId, PrRevision = grant.PrRevision }),
                        "PO_SOURCE_MAPPING_INCOMPLETE");
            }
        }
    }

    private async Task ReadAuthorizedOrder(Access a, Header order, bool current, CancellationToken ct,
        PurchaseReceiptDisclosureV1? admission = null)
    {
        var content = admission == null && a.ReceiptDiscovery == null
            ? await Content(order, ct) : await ReceiptContentForAdmission(order, ct);
        var original = content.Original;
        var reference = original.GetProperty("authorizedBundleRef").Deserialize<RfqRef>(RfqCommercialWire.Json)!;
        var site = a.At(order.SiteKey);
        var bytes = (await ReadEvidence(a, site, reference, current, ct)).Body;
        await CheckAuthorized(a, site, Parse<PoAuthorizedBundle>(bytes), current, ct, admission);
        var prepared = original.GetProperty("preparationInput").Deserialize<PreparationInput>(RfqCommercialWire.Json)!;
        foreach (var link in DraftRefs(prepared)) await ReadEvidence(a, site, link, false, ct);
    }

    private async Task<Effect> ExecuteAuthorized(Access a, Guid key, Guid target, PoAuthorizedCreate input, PreparationRow preparation, CancellationToken ct)
    {
        var site = a.At(input.SiteKey);
        Require(input.AuthorizedBundleRef.Owner == "PO_AUTHORIZED_BUNDLE", "PO_SOURCE_AUTHORIZATION_REQUIRED");
        var bytes = (await ReadEvidence(a, site, input.AuthorizedBundleRef, false, ct)).Body;
        var basis = Parse<PoAuthorizedBundle>(bytes);
        var draft = Parse<PreparationInput>(preparation.Body);
        var directPurchase = draft.Lines.Any(l=>l.SourceAuthorizationRef?.Owner=="PR_COMMERCIAL_SELECTION");
        if (basis.CreationKey != target || basis.Buyer != (directPurchase?Id(draft.BuyerKey):a.Actor.UserId)) throw Missing();
        await Lock("creation", target, ct);
        if (await FindStop(target, ct) is { } stop)
        {
            await ReadStoppedGroup(a, target, stop, ct);
            throw Error("PO_CREATION_CONTENT_CONFLICT", 409);
        }
        var hash = BundleHash(basis);
        var prior = await Headers().SingleOrDefaultAsync(h => h.CreationKey == target, ct);
        if (prior != null)
        {
            // 接手人从已登记的申请组核原运输命令，不得从通用下单入口另登记一条命令。
            if (basis.Buyer != a.Actor.UserId) throw Missing();
            var order = await ReadOrder(a, prior.Id, ct);
            Require(order.Origin == "AUTHORIZED_PURCHASE" && order.ManifestHash == hash && hash == input.ExpectedValidatedSnapshotHash,
                "PO_CREATION_CONTENT_CONFLICT", 409);
            var ev = (await Events(order.Id, ct)).Single(e => e.Kind == "PO_CREATED");
            return new(order, "ORDER", order.Id, 1, "ORIGINAL_RESULT_RETURNED", 200, [input.AuthorizedBundleRef], Parse<JsonElement>(ev.Body));
        }
        await ReadEvidence(a, site, input.AuthorizedBundleRef, true, ct);
        var sources = new Dictionary<Guid, RfqShare>();
        await CheckAuthorized(a, site, basis, true, ct, forClaim: sources);
        Require(hash == input.ExpectedValidatedSnapshotHash, "PO_CREATION_CONTENT_CONFLICT", 409);
        var directTaxes = directPurchase ? await VerifyPrTaxMappings(a,site,basis,ct) : null;
        var direct = directPurchase
            ? await pr.EnlistDirectClaims(Transaction,a.Actor.UserId,key,preparation.Id,target,bytes,sources,ct) : null;
        if(direct!=null) a.Pin(direct.Until);
        var claims = direct?.Ids ?? new Dictionary<Guid, Guid>();
        var lines = new List<PoCommercialLine>();
        var taxes = new List<PoTaxSource>();
        foreach (var line in basis.Lines)
        {
            Require(line.DraftLineId != Guid.Empty && !lines.Any(l => l.ManifestRowId == line.DraftLineId) && line.Grants.Length > 0 &&
                line.Grants.All(g => g.UomCode == line.UomCode) &&
                line.Grants.Sum(g => Number(g.Quantity, 19, 6)) == Number(line.Quantity, 19, 6) &&
                line.Terms.CurrencyCode == basis.Currency && line.Terms.TermsEvidenceRef != null &&
                basis.CommercialRefs.Contains(line.Terms.TermsEvidenceRef) && line.AppliedTiers.Length > 0, "PO_SOURCE_MAPPING_INCOMPLETE");
            var taxRef = line.Terms.Tax.PolicyRef ?? throw Error("PO_TAX_USE_REQUIRED");
            Require(basis.CommercialRefs.Contains(taxRef), "PO_TAX_USE_REQUIRED");
            if (line.Terms.Tax.Mode != "EXEMPT_WITH_BASIS" && directTaxes!=null)
                taxes.Add(directTaxes[line.DraftLineId]);
            else if (line.Terms.Tax.Mode != "EXEMPT_WITH_BASIS")
            {
                Require(taxRef.Owner == "PO_TAX_MAPPING", "PO_TAX_USE_REQUIRED");
                var mapping = Parse<RfqTaxMapping>((await ReadEvidence(a, site, taxRef, false, ct)).Body);
                taxes.Add(new(line.DraftLineId, taxRef, mapping));
            }
            var parts = new List<PoSourcePart>();
            foreach (var grant in line.Grants.OrderBy(g => g.GrantId))
            {
                var share = sources[grant.GrantId];
                Require(share.ExpectedVersion == grant.ExpectedVersion && Number(share.Quantity, 19, 6) == Number(grant.Quantity, 19, 6)
                    && share.UomCode == grant.UomCode, "PO_SOURCE_VERSION_CONFLICT", 409);
                if (direct==null) claims.Add(grant.GrantId,Guid.NewGuid());
                var claim = claims[grant.GrantId];
                parts.Add(new(Guid.NewGuid(), claim, share));
            }
            var byGrant = parts.ToDictionary(p => p.Share.NativeGrant);
            var allocations = line.Schedules ?? [new(line.Quantity, byGrant.Keys.Order().ToArray())];
            var allocated = allocations.SelectMany(s => s.Grants).Order().ToArray();
            Require(allocations.Length > 0 && allocated.SequenceEqual(byGrant.Keys.Order()) &&
                allocations.All(s => s.Grants.Length > 0 && Number(s.Quantity, 19, 6) > 0 &&
                    s.Grants.Sum(g => Number(byGrant[g].Share.Quantity, 19, 6)) == Number(s.Quantity, 19, 6)), "PO_SOURCE_MAPPING_INCOMPLETE");
            var schedules = allocations.Select(s => new PoSchedulePart(Guid.NewGuid(), s.Quantity, line.UomCode,
                s.Grants.Order().Select(g => byGrant[g]).ToArray())).ToArray();
            lines.Add(new(Guid.NewGuid(), lines.Count + 1, line.DraftLineId, line.ItemKey, line.Quantity, line.UomCode, line.GoodsAmount, line.AppliedTiers,
                line.Terms, line.RequiredDate, line.RequirementKind, Hash(Canonical(new { line.Terms, line.AppliedTiers, line.GoodsAmount })),
                Hash(Canonical(new { line.RequiredDate, line.RequirementKind, line.Terms.Delivery })), JsonSerializer.SerializeToElement(line, RfqCommercialWire.Json),
                schedules));
        }
        // 使用同一事务中已核对归属的份额，按申请核一次批准和完整来源，再按份额顺序保护。
        if(direct==null)
            a.Pin(await pr.RfqBatch(Transaction, sources.Values.ToArray(), site.Legal, site.SiteKey, s => claims[s.NativeGrant], ct));
        var original = JsonSerializer.SerializeToElement(new
        {
            input.AuthorizedBundleRef,
            basis,
            preparationId = preparation.Id,
            preparationVersion = Version(preparation.VersionId),
            preparationInput = draft
        }, RfqCommercialWire.Json);
        if(direct!=null)
        {
            var fields=original.Deserialize<Dictionary<string,JsonElement>>()!;
            fields["prSource"]=direct.Source;
            original=JsonSerializer.SerializeToElement(fields,RfqCommercialWire.Json);
        }
        return await CreateOrder(a, site, key, "AUTHORIZED_PURCHASE", target, hash, new(basis.SupplierKey, site.SiteKey, basis.Currency, original, lines.ToArray(),
                basis.Fx is { } rate ? [rate] : [], taxes.ToArray()),
            [input.AuthorizedBundleRef], ct);
    }
}
