using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DTOs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.EstimateSheetPriceStoreV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.Erp.SheetPriceProfileCatalogV1;
using static CP6.Core.Services.Erp.SheetPricePublishedHeadsV1;

namespace CP6.Core.Services.Erp;

public sealed partial class SheetPricePublicationV1
{
    private readonly EstimateSheetPriceStoreV2 estimateStore = new(db);
    private readonly IDataProtector estimateEvidence = protection.CreateProtector("Main.Erp.SheetPrice.EstimateRead.v2");

    internal Task LockEstimateCommand(Guid key, CancellationToken ct) => store.Lock("estimate-command", [key.ToString("D")], ct);

    internal Task LockEstimateDraft(Guid id, CancellationToken ct) => store.Lock("estimate-draft", [id.ToString("D")], ct);

    internal Task LockEstimateClaim(string legal, EstimateDraftMainLinkV2 link, CancellationToken ct) =>
        store.Lock("estimate-main-claim",
            [CommercialCanonicalV1.Digest("EST-MAIN-CLAIM-2", new { legal, link.Owner, link.RootKey, link.OptionKey })], ct);

    internal Task RequireEstimateBase(OperationsAccessV1 access, string legal, string baseCd, bool manage, CancellationToken ct) =>
        partners.ObservePriceBaseAsync(access, legal, baseCd, ct, manage);

    internal Task RequireEstimateCustomer(OperationsAccessV1 access, string legal, string baseCd,
        BusinessPartnerIdentityRefV1 customer, CancellationToken ct) =>
        partners.RequirePriceOriginalCustomerAsync(access, legal, baseCd, customer, ct);

    internal async Task RequireEstimateDraftSources(OperationsAccessV1 access, EstimatePriceDraftCoverageV2 draft,
        CancellationToken ct)
    {
        await partners.ObservePriceBaseAsync(access, draft.LegalEntityKey, draft.BaseCd, ct);
        if (draft.Customer is not { } customer) throw Missing();
        await partners.RequirePriceOriginalCustomerAsync(access, draft.LegalEntityKey, draft.BaseCd, customer, ct);
        foreach (var source in draft.Materials.Select(x => x.Source).Distinct())
            await RequireEstimateProduct(access, source, ct, historical: true);
    }

    internal Task<T> ReadForEstimate<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct,
        bool fullDraft = false) =>
        ReadVisible(async (access, token) =>
        {
            await RequireReadScope(access, token);
            return await body(access, token);
        }, ct, fullDraft);

    internal Task<T> WriteForEstimate<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct,
        bool fullDraft = false) =>
        Write(async (access, token) =>
        {
            await RequireReadScope(access, token);
            return await body(access, token);
        }, ct, fullDraft);

    private static bool HideOwnerFailure(OrderPriceCorrectionException error, bool fullDraft) =>
        Hidden(error) && !(fullDraft && error.Status == 412 &&
            error.Message is "EST_DRAFT_STALE" or "EST_CONTEXT_STALE" or "EST_SOURCE_STALE" or
                "EST_CONTROL_STALE" or "RUN_NOT_CURRENT" or "CONTEXT_STALE" or "PRODUCT_REFERENCE_STALE");

    private sealed record EstimateCandidate(SheetPriceVersionV1 Price,
        EstimateSheetPriceStoreV2.PolicyRow Policy, SheetPriceControlV1 Control, EstimatePriceRateV2 Rate);

    private async Task<EstimateCandidate[]> ResolveEstimates(OperationsAccessV1 access, EstimatePriceLookupV2[] lookups, CancellationToken ct)
    {
        if (!access.OwnsContext(db) || db.Database.CurrentTransaction is null)
            throw Failure("OWNER_PARTICIPANT_UNPROVEN", 503);
        SheetPriceSourceFenceV1.Enable(db);
        await estimateStore.RequireCatalog(ct);
        var candidateLists = new SheetPricePublicationStoreV1.Identity[lookups.Length][];
        for (var index = 0; index < lookups.Length; index++)
        {
            var lookup = lookups[index];
            var criteria = lookup.Criteria;
            await partners.ObservePriceBaseAsync(access, lookup.LegalEntityKey, lookup.BaseCd, ct);
            var prices = await store.List(new(lookup.LegalEntityKey, lookup.BaseCd, SheetPriceImportDiv.Estimate,
                criteria.BasisDate, criteria.CustomerBpId, null, null), ct);
            candidateLists[index] = prices.Where(row =>
            {
                var key = row.Key;
                return CompositionOf(key.Composition) == criteria.PaperComposition &&
                    (criteria.SourceOwner is null || criteria.SourceOwner == PriceOwner && criteria.SourceKey == row.Id.ToString("D")) &&
                    (key.ProductMode == "COMPOSITION_ONLY" ||
                     key.ProductMode == "SPECIFIC_PRODUCT" && criteria.ProductReference is { } product &&
                     key.ProductReference is { } exact && Source(exact, "PRODUCT") == product);
            }).ToArray();
        }

        var identities = candidateLists.SelectMany(x => x).DistinctBy(x => x.Id).ToArray();
        await store.Lock("identity", identities.Select(x => x.KeyDigest).ToArray(), ct);
        var heads = await Read(store, identities, ct);
        var matches = new (string State, SheetPricePublicationStoreV1.VersionRow? Version, SheetPricePublishedHeadsV1 Head)[lookups.Length][];
        for (var index = 0; index < lookups.Length; index++)
        {
            var basisDate = lookups[index].Criteria.BasisDate;
            var visible = new List<(string, SheetPricePublicationStoreV1.VersionRow?, SheetPricePublishedHeadsV1)>();
            foreach (var price in candidateLists[index])
            {
                var head = heads[price.KeyDigest];
                var (state, version) = head.Effective(basisDate);
                if (state == "NOT_FOUND") continue;
                // 欠缺读权、价格不存在和跨范围统一使用既有普通读门。
                if (version is null)
                    await originals.RequireVersions(access, head.Versions.Where(x => x.Day <= basisDate).ToArray(), ct);
                else
                    await originals.RequireVersion(access, version.Version, ct);
                visible.Add((state, version, head));
            }
            if (visible.Count == 0) throw Missing();
            matches[index] = visible.ToArray();
        }

        var result = new EstimateCandidate[lookups.Length];
        for (var index = 0; index < lookups.Length; index++)
        {
            var visible = matches[index];
            if (visible.Any(x => x.State == "CONFLICT") || visible.Count(x => x.State == "ACTIVE") > 1)
                throw Failure("CONFLICT");
            var available = visible.SingleOrDefault(x => x.State == "ACTIVE");
            if (available.Version is not { } raw)
                throw Failure("PRICE_IDENTITY_RETIRED");
            if (available.Head.LatestControl is not { } control)
                throw Failure("OWNER_PARTICIPANT_UNPROVEN", 503);

            var lookup = lookups[index];
            var criteria = lookup.Criteria;
            var price = raw.Version;
            var source = CheckDependencies(lookup, price);
            await RequireEstimateProduct(access, source, ct);
            if (criteria.ProductReference is { } product)
            {
                var originalProduct = await RequireEstimateProduct(access, product, ct);
                if (originalProduct.ProductCode != criteria.ProductKey) throw Failure("RATE_SELECTOR_STALE");
            }

            try { await preflight.RecheckForEstimate(access, price, criteria.BasisDate, ct); }
            catch (OrderPriceCorrectionException error) when (error.Status is 409 or 412 or 422)
            { throw Failure("PRICE_ESTIMATE_SOURCE_STALE"); }

            var policies = await estimateStore.CurrentPolicies(raw.PriceId, raw.Number, Guid.Parse(source.Id), ct);
            var applicable = policies.Where(row => Applies(row.Original(), lookup, price, source)).ToArray();
            if (applicable.Length > 1) throw Failure("CONFLICT");
            if (applicable.Length == 0) throw Failure("PAPER_PRICE_COVERAGE_UNPROVEN", 422);

            var units = new UomProfileStoreV1(db);
            await units.Fence(false, ct);
            var outputAccess = await access.SourceAsync(OperationsOwnerV1.UomProfile, ct);
            var output = await UomProfileOwnerV1.CurrentExact(outputAccess, units,
                price.Profile.QuantityPolicy.OutputQuantityUnitRef, ct);
            var currencies = new CurrencyPolicyStoreV1(db);
            await currencies.Fence(false, ct);
            var currencyAccess = await access.SourceAsync(OperationsOwnerV1.CurrencyPolicy, ct);
            var currency = await CurrencyPolicyOwnerV1.CurrentExact(currencyAccess, currencies,
                price.Profile.Currency.PolicySourceRef, ct);
            if (output.Profile.QuantityScale is not { } outputScale || currency.Policy.PriceDigits is not { } currencyScale ||
                !ScaleFits(outputScale) || !ScaleFits(currencyScale) || !ScaleFits(price.Profile.MeasureUnit.QuantityScale))
                throw Failure("EST_PRICE_PRECISION_UNSUPPORTED", 422);

            foreach (var quantity in criteria.Quantities)
            {
                var quantityUnits = PriceUnits(quantity, 18);
                if (quantityUnits % System.Numerics.BigInteger.Pow(10, 18 - outputScale) != 0 ||
                    price.Profile.QuantityPolicy.Mode == "BOUNDED" && !price.Profile.QuantityPolicy.Intervals.Any(interval =>
                        quantityUnits >= PriceUnits(interval.MinInclusive, 18) &&
                        (interval.MaxExclusive is null || quantityUnits < PriceUnits(interval.MaxExclusive, 18))))
                    throw Failure("RATE_OUT_OF_QUANTITY_SCOPE", 422);
            }
            _ = EstUnits(price.UnitPrice, isRate: true);
            result[index] = new(price, applicable[0], control.Control, new(price.UnitPrice, criteria.Currency!, criteria.MeasureUnit!,
                SelectorDigest(criteria), price.Applicability.ValidFrom, price.Applicability.ValidTo, price.Applicability.ZeroReason));
        }
        return result;
    }

    private static EstimatePriceSourceRefV2 Source(EngineeringSourceRefV1 source, string purpose) =>
        new(source.Owner, source.Id.ToString("D"), source.Version, source.Digest, purpose);

    internal static EstimatePriceSourceRefV2 Source(SheetPriceVersionRefV1 reference) =>
        new(PriceOwner, reference.PriceId.ToString("D"), reference.VersionNo, reference.ContentDigest, "RATE");

    private static EstimatePriceSourceRefV2 CurrencySource(SheetPriceVersionV1 price)
    {
        var reference = price.Profile.Currency.CurrencySourceRef;
        return new(reference.Owner, reference.Id.ToString("D"), reference.Version, reference.Digest, "CURRENCY");
    }

    private static EstimatePriceSourceRefV2 UnitSource(UomProfileRefV1 reference) =>
        new(reference.Owner, reference.Id.ToString("D"), reference.Version, reference.Digest, "UOM");

    private static EstimatePriceSourceRefV2 Dependency(EstimatePriceLookupV2 lookup, EstimatePriceBindingRefV2? binding) =>
        lookup.Dependencies.Single(x => x.Binding == binding).Source;

    private static EstimatePriceSourceRefV2 CheckDependencies(EstimatePriceLookupV2 lookup, SheetPriceVersionV1 price)
    {
        var criteria = lookup.Criteria;
        var roles = lookup.DependencyRoles;
        var profile = price.Profile;
        if (criteria.Currency != profile.Currency.Code || criteria.MeasureUnit != profile.MeasureUnit.UnitKey ||
            criteria.OutputUnit != profile.QuantityPolicy.OutputQuantityUnitKey || profile.OutputUnitPolicy.Mode == "EXACT" &&
            (criteria.OutputUnit != profile.OutputUnitPolicy.UnitKey ||
                profile.OutputUnitPolicy.UnitSourceRef != profile.QuantityPolicy.OutputQuantityUnitRef) ||
            criteria.BasisDate < profile.ApplicableFrom || profile.ApplicableTo is { } end && criteria.BasisDate > end ||
            Dependency(lookup, roles.Currency) != CurrencySource(price) ||
            Dependency(lookup, roles.MeasureUnit) != UnitSource(profile.MeasureUnit.UnitSourceRef) ||
            Dependency(lookup, roles.OutputUnit) != UnitSource(profile.QuantityPolicy.OutputQuantityUnitRef))
            throw Failure("RATE_SELECTOR_STALE");
        return Dependency(lookup, roles.Material);
    }

    private async Task<CommercialProductIdentityV1> RequireEstimateProduct(OperationsAccessV1 access, EstimatePriceSourceRefV2 source,
        CancellationToken ct, bool historical = false)
    {
        if (source.Owner != EngineeringProductValuesV1.BusinessOwner || source.Purpose is not ("MATERIAL" or "PRODUCT") ||
            !Guid.TryParseExact(source.Id, "D", out var id) || source.Id != id.ToString("D") || !Revision(source.Version))
            throw Failure("PAPER_PRICE_COVERAGE_UNPROVEN", 422);
        var products = await access.SourceAsync(OperationsOwnerV1.Product, ct);
        var row = await CommercialProductIdentityReader.ReadOwnedAsync(db, products, id,
            historical ? long.Parse(source.Version, CultureInfo.InvariantCulture) : null, ct);
        if (Source(row.Reference, source.Purpose) != source ||
            (!historical && row.EffectiveState is not ("APPROVED" or "TRANSFERRED")))
            throw Failure("PRICE_ESTIMATE_SOURCE_STALE");
        return row;
    }

    private static bool Applies(EstimatePaperCoveragePolicyV2 policy, EstimatePriceLookupV2 lookup,
        SheetPriceVersionV1 price, EstimatePriceSourceRefV2 material) => policy.State == "ACTIVE" &&
        policy.CoverageBasis == CoverageBasis && policy.Scope == price.FullKey.Scope && policy.Price == price.Reference &&
        policy.Material == material && policy.Composition == lookup.Criteria.PaperComposition &&
        policy.Currency == CurrencySource(price) && policy.MeasureUnit == UnitSource(price.Profile.MeasureUnit.UnitSourceRef) &&
        policy.OutputUnit == UnitSource(price.Profile.QuantityPolicy.OutputQuantityUnitRef) &&
        policy.ValidFrom <= lookup.Criteria.BasisDate && (policy.ValidTo is null || lookup.Criteria.BasisDate <= policy.ValidTo);

    private sealed record EstimateReadProof(Guid Tenant, Guid Actor, EstimatePriceLookupV2 Lookup, EstimatePriceRateV2 Rate,
        EstimatePriceSourceRefV2 Price, EstimatePriceSourceRefV2 Policy, string PriceControl, DateTimeOffset ObservedAt, Guid Id,
        long DraftRevision)
    {
        internal string Digest => CommercialCanonicalV1.Digest("EST-PAPER-PRICE-READ-2", this);
        internal EstimatePriceEvidenceRefV2 Evidence => new(PriceOwner, Id.ToString("D"), Digest);
    }

    private EstimatePaperPriceReadV2 ProjectEstimate(EstimateCandidate candidate, EstimateReadProof proof, string ticket) =>
        new(proof.Price, proof.Rate, candidate.Price,
            new("EST-PAPER-PRICE-COVERAGE/1", proof.Price, proof.Policy, proof.Lookup.Criteria, proof.Lookup.DependencyRoles,
                CoverageBasis, proof.Evidence, proof.ObservedAt),
            [new("PRICE_COVERAGE_POLICY", proof.Policy, proof.Policy.Version, proof.Evidence),
             new("PRIMARY", proof.Price, proof.PriceControl, proof.Evidence)], ticket);

    internal async Task<EstimatePaperPriceReadV2> LookupEstimate(OperationsAccessV1 access, EstimatePriceLookupV2 lookup,
        long draftRevision, CancellationToken ct)
    {
        var candidate = (await ResolveEstimates(access, [lookup], ct))[0];
        var proof = new EstimateReadProof(db.CurrentTenantId, access.ActorId, lookup, candidate.Rate, Source(candidate.Price.Reference),
            candidate.Policy.Reference, candidate.Control.ControlRevision,
            DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds()), Guid.NewGuid(), draftRevision);
        return ProjectEstimate(candidate, proof, estimateEvidence.Protect(JsonSerializer.Serialize(proof, CommercialCanonicalV1.Json)));
    }

    internal async Task<EstimateSheetPriceAdoptionV2[]> GuardEstimates(OperationsAccessV1 access, EstimateSheetPriceLineV2[] lines,
        long draftRevision, string operation, string intentDigest, CancellationToken ct)
    {
        if (!access.HoldsWriteFence || !access.OwnsContext(db) || db.Database.CurrentTransaction is null ||
            operation is not ("BIND" or "CALCULATE" or "SEAL" or "ADOPT") || !Digest(intentDigest))
            throw Failure("OWNER_PARTICIPANT_UNPROVEN", 503);

        var proofs = new EstimateReadProof[lines.Length];
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            EstimateReadProof? proof;
            try { proof = JsonSerializer.Deserialize<EstimateReadProof>(estimateEvidence.Unprotect(line.LookupTicket), CommercialCanonicalV1.Json); }
            catch (Exception error) when (error is System.Security.Cryptography.CryptographicException or JsonException or FormatException)
            { throw Failure("OWNER_PARTICIPANT_UNPROVEN", 422); }
            if (proof is null || proof.Tenant != db.CurrentTenantId || proof.Actor != access.ActorId) throw Missing();
            await RequireNoticeOriginal(access, Guid.Parse(proof.Price.Id), proof.Policy, ct);
            if (proof.Lookup.Criteria.ProductReference is { } product)
                await RequireEstimateProduct(access, product, ct, historical: true);
            proofs[index] = proof;
        }

        if (proofs.Any(proof => proof.DraftRevision != draftRevision))
            throw Failure("EST_PRICE_DRAFT_STALE");

        var candidates = await ResolveEstimates(access, lines.Select(x => x.Lookup).ToArray(), ct);
        var protectedBindings = new EstimateSheetPriceAdoptionV2[lines.Length];
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            var candidate = candidates[index];
            var proof = proofs[index];
            if (!CommercialCanonicalV1.Data(proof.Lookup).AsSpan().SequenceEqual(CommercialCanonicalV1.Data(line.Lookup)) ||
                line.ExpectedMaterialCoverage != proof.Lookup.Criteria.MaterialCoverage || proof.Price != Source(candidate.Price.Reference) ||
                proof.Policy != candidate.Policy.Reference || proof.Rate != candidate.Rate || proof.PriceControl != candidate.Control.ControlRevision)
                throw Failure("RATE_SELECTOR_STALE");

            var projection = ProjectEstimate(candidate, proof, line.LookupTicket);
            var binding = new EstimatePriceBindingRefV2(line.BindingId, CommercialCanonicalV1.Digest("EST-PRICE-BINDING-2",
                new { line.BindingId, proof.Digest, projection.Rate, projection.SourceMembers }));
            var guards = projection.SourceMembers.Select(member =>
            {
                var digest = CommercialCanonicalV1.Digest("EST-PRICE-GUARD-2", new { binding, member.Source, operation,
                    intentDigest, member.OwnerControlVersion, line.ExpectedMaterialCoverage, originalRead = proof.Digest });
                return new EstimatePriceGuardReceiptV2(binding, member.Source, operation, intentDigest, member.OwnerControlVersion,
                    "USABLE", new(PriceOwner, Guid.NewGuid().ToString("D"), digest), true);
            }).ToArray();
            protectedBindings[index] = new(line.BindingId, line.Lookup.Criteria.Material!.MaterialId, projection, guards);
        }
        return protectedBindings;
    }

    internal async Task RequireEstimateHistory(OperationsAccessV1 access, EstimateSheetPriceAdoptionV2 entry,
        EstimatePriceLookupV2 lookup, CancellationToken ct)
    {
        await RequireNoticeOriginal(access, entry.Price.Original.Reference.PriceId,
            entry.Price.PaperCoverageEvidence.CoveragePolicy, ct);
        if (lookup.Criteria.ProductReference is { } product)
            await RequireEstimateProduct(access, product, ct, historical: true);
    }

    internal async Task RequireNoticeOriginal(OperationsAccessV1 access, Guid priceId, EstimatePriceSourceRefV2 source, CancellationToken ct)
    {
        if (!Revision(source.Version)) throw Missing();
        if (source.Owner == PolicyOwner)
        {
            if (!Guid.TryParseExact(source.Id, "D", out _)) throw Missing();
            var policy = await estimateStore.ReadPolicy(source, ct);
            if (policy is null || policy.Reference != source || policy.PriceId != priceId) throw Missing();
            var original = policy.Original();
            var version = await store.ReadVersion(priceId, policy.VersionNo, ct) ?? throw Missing();
            if (version.Version.Reference != original.Price) throw Missing();
            await originals.RequireVersion(access, version.Version, ct);
            await RequireEstimateProduct(access, original.Material, ct, historical: true);
            return;
        }
        if (source.Owner != PriceOwner || source.Id != priceId.ToString("D")) throw Missing();
        var row = await store.ReadVersion(priceId, long.Parse(source.Version, CultureInfo.InvariantCulture), ct) ?? throw Missing();
        if (Source(row.Version.Reference) != source) throw Missing();
        await originals.RequireVersion(access, row.Version, ct);
    }

    public Task<EstimatePriceSourceRefV2> RecordEstimateCoverage(EstimatePaperCoveragePolicyV2 policy, CancellationToken ct = default) =>
        WriteForEstimate(async (access, token) =>
        {
            if (policy is null || policy.Id == Guid.Empty || !Revision(policy.Revision) ||
                policy.State is not ("ACTIVE" or "RETIRED") || policy.CoverageBasis != CoverageBasis || !Reason(policy.Reason) ||
                !Reference(policy.Material) || policy.Material.Purpose != "MATERIAL" || !Composition(policy.Composition) ||
                policy.ValidFrom == default || policy.ValidTo < policy.ValidFrom ||
                policy.Price is null || !Revision(policy.Price.VersionNo))
                throw Failure("EST_PRICE_COVERAGE_POLICY_INVALID", 400);
            var identity = await store.FindIdentity(policy.Price.PriceId, token) ?? throw Missing();
            await estimateStore.RequireCatalog(token);
            await store.Lock("coverage-policy", [policy.Id.ToString("D")], token);
            await store.Lock("identity", [identity.KeyDigest], token);
            var row = await store.ReadVersion(policy.Price.PriceId, long.Parse(policy.Price.VersionNo, CultureInfo.InvariantCulture), token)
                ?? throw Missing();
            var price = row.Version;
            await originals.RequireVersion(access, price, token);
            var revision = long.Parse(policy.Revision, CultureInfo.InvariantCulture);
            if (await estimateStore.ReadPolicy(policy.Id, revision, token) is { } occupied)
            {
                await RequireNoticeOriginal(access, occupied.PriceId, occupied.Reference, token);
                if (occupied.Original() != policy) throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
                return occupied.Reference;
            }
            var write = await access.ActionAsync(SheetPricePreflightV1.Resource, "control", token);
            write.RequirePriceWrite();
            if (price.Reference != policy.Price || price.FullKey.Scope != policy.Scope || policy.Scope.ImportDiv != SheetPriceImportDiv.Estimate ||
                policy.Composition != CompositionOf(price.FullKey) || policy.Currency != CurrencySource(price) ||
                policy.MeasureUnit != UnitSource(price.Profile.MeasureUnit.UnitSourceRef) ||
                policy.OutputUnit != UnitSource(price.Profile.QuantityPolicy.OutputQuantityUnitRef) ||
                policy.ValidFrom < price.Applicability.ValidFrom ||
                (price.Applicability.ValidTo is { } end && (policy.ValidTo is null || policy.ValidTo > end)))
                throw Failure("EST_PRICE_COVERAGE_POLICY_INVALID", 422);
            await RequireEstimateProduct(access, policy.Material, token, historical: policy.State == "RETIRED");
            var existing = await estimateStore.CurrentPolicies(policy.Price.PriceId, row.Number, Guid.Parse(policy.Material.Id), token);
            var prior = existing.SingleOrDefault(x => x.Id == policy.Id);
            if (revision != checked((prior?.Revision ?? 0) + 1) ||
                (prior is null && policy.State == "RETIRED"))
                throw Failure("EST_PRICE_COVERAGE_POLICY_STALE");
            var result = await estimateStore.AddPolicy(policy, token);
            if (prior is not null) await estimateStore.AddPolicyNotice(policy, prior.Reference, clock.GetUtcNow(), token);
            return result;
        }, ct);
}
