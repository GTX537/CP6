using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;

namespace CP6.Core.Services.Erp;

// 尚未接入的源只能由所属 Owner 的原件参加者提供。该接口不向 HTTP 或应用配置开放。
internal interface IEstimateDraftOriginalsV2
{
    Task<EstimateMainRequestOriginalV2> MainRequest(OperationsAccessV1 access, string legalEntity, string baseCd,
        Guid id, string? version, bool current, CancellationToken ct);
    Task<EstimateSourceCandidateV2> EngineeringSource(OperationsAccessV1 access, EstimateFullDraftV2 draft,
        string kind, Guid id, string? version, bool current, CancellationToken ct);
    Task<EstimateFullDraftV2> SealedVersion(OperationsAccessV1 access, EstimateFullDraftV2 head,
        EstimateSealedVersionRefV2 version, CancellationToken ct);
}

internal sealed record EstimateMainRequestOriginalV2(string RootKey, EstimatePriceSourceRefV2 Reference,
    CommercialSourceHandoffV1 SourceHandoff, EstimatePriceSourceRefV2? Predecessor, BusinessPartnerIdentityRefV1? Customer,
    EstimateDraftMainMappingV2? Mapping = null);

internal sealed record EstimateDraftEngineeringOriginalV2(EngineeringSourceRefV1 BusinessProduct,
    EngineeringMappingRefV1 Mapping, EngineeringProductRefV1 EngineeringProduct, Guid? OccurrenceId,
    string? ProcessCode, string? ManifestDigest);

public sealed partial class EstimateSheetPriceOwnerV2
{
    private readonly IEstimateDraftOriginalsV2? draftOriginals;

    internal EstimateSheetPriceOwnerV2(CP6Context db, SheetPricePublicationV1 prices,
        Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection, TimeProvider clock,
        IEstimateDraftOriginalsV2 originals) : this(db, prices, protection, clock)
    {
        draftOriginals = originals;
    }

    private async Task<EstimateSourceCandidateV2> ReadSource(OperationsAccessV1 access, EstimateFullDraftV2 draft,
        EstimateSourceQueryV2 query, bool current, EstimateDraftBindingV2? original, CancellationToken ct)
    {
        if (query.Kind == "PAPER_PRICE")
        {
            if (!current && original is { Source: { } historical })
            {
                if (!Guid.TryParse(historical.Id, out var priceId)) throw Missing();
                await prices.RequireNoticeOriginal(access, priceId, historical, ct);
                if (original.PaperCoverageEvidence is { } coverage)
                    await prices.RequireNoticeOriginal(access, priceId, coverage.CoveragePolicy, ct);
                return new(Guid.Empty, query.Kind, historical, original.Value, original.PaperCoverageEvidence);
            }
            var lookup = ValidateLookup(query.PaperPrice);
            var coverageDraft = ToCoverage(draft);
            RequireDraftScope(coverageDraft, lookup);
            var material = coverageDraft.Materials.SingleOrDefault(x => x.MaterialId == lookup.Criteria.Material!.MaterialId);
            if (material is null || !MatchesDraftLine(coverageDraft, material, lookup))
                throw Invalid("EST_PRICE_COVERAGE_INCOMPLETE");
            var body = draft.Body;
            var roles = query.Roles;
            if (roles is null || roles.Material != lookup.DependencyRoles.Material ||
                roles.Currency != lookup.DependencyRoles.Currency || roles.MeasureUnit != lookup.DependencyRoles.MeasureUnit ||
                roles.OutputUnit != lookup.DependencyRoles.OutputUnit || roles.Usage is not null || roles.Engineering is not null ||
                roles.Currency != body.Currency || roles.OutputUnit != body.OutputUnit ||
                lookup.Criteria.BasisDate != body.BasisDate || lookup.Criteria.ProductType != body.ProductType)
                throw Invalid("EST_RATE_SELECTOR_STALE");
            var bindings = draft.Bindings.ToDictionary(x => x.Reference.BindingId);
            foreach (var item in lookup.Dependencies)
            {
                if (!bindings.TryGetValue(item.Binding.BindingId, out var binding) || binding.Reference != item.Binding ||
                    binding.Source != item.Source || binding.Knowledge != "MATCH")
                    throw Invalid("EST_BINDING_MISMATCH");
            }
            if (body.Product is null ? lookup.Criteria.ProductReference is not null :
                Resolve(bindings, body.Product, "PRODUCT").Source != lookup.Criteria.ProductReference)
                throw Invalid("EST_RATE_SELECTOR_STALE");
            var price = await prices.LookupEstimate(access, lookup, draft.DraftRevision, ct);
            var watermark = CommercialCanonicalV1.Digest("EST-PAPER-OWNER-HEADS-2", price.SourceMembers
                .OrderBy(x => x.Role, StringComparer.Ordinal)
                .Select(x => new { x.Role, x.Source, x.OwnerControlVersion }).ToArray());
            return Candidate(query.Kind, price.Source, price.Rate, price.PaperCoverageEvidence) with { OwnerWatermark = watermark };
        }
        if (query.Id is not Guid id || id == Guid.Empty || query.Version is not null &&
            (!long.TryParse(query.Version, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
             version < 1 || version.ToString(CultureInfo.InvariantCulture) != query.Version))
            throw Invalid("EST_SOURCE_SELECTOR_INVALID");
        var exact = query.Version is null ? (long?)null : long.Parse(query.Version, CultureInfo.InvariantCulture);
        switch (query.Kind)
        {
            case "CUSTOMER":
            {
                var source = await access.SourceAsync(OperationsOwnerV1.BusinessPartner, ct);
                var row = await BusinessPartnerIdentityOwnerV1.ReadOwnedAsync(db, source, id, exact, ct);
                await prices.RequireEstimateCustomer(access, draft.LegalEntityKey, draft.BaseCd, row.Reference, ct);
                if (!row.SourcePresent || row.OriginalJson is null) throw Missing();
                if (current && !row.IsCurrent) throw Failure("EST_SOURCE_STALE", 412);
                return Candidate(query.Kind, new(row.Reference.Owner, id.ToString("D"), row.Reference.Version,
                    row.Reference.Digest, query.Kind), row.Source);
            }
            case "PRODUCT":
            case "MATERIAL":
            {
                var source = await access.SourceAsync(OperationsOwnerV1.Product, ct);
                var row = await CommercialProductIdentityReader.ReadOwnedAsync(db, source, id, exact, ct);
                if (!row.SourcePresent) throw Missing();
                if (current && !row.IsCurrent) throw Failure("EST_SOURCE_STALE", 412);
                return Candidate(query.Kind, new(row.Reference.Owner, id.ToString("D"), row.Version, row.Digest, query.Kind), row.Source);
            }
            case "CURRENCY":
            {
                var source = await access.SourceAsync(OperationsOwnerV1.CurrencyPolicy, ct);
                var row = await CurrencyPolicyOwnerV1.ReadOwnedAsync(db, source, id, exact, ct);
                if (current && (!row.IsCurrent || row.Policy.Enabled != true)) throw Failure("EST_SOURCE_STALE", 412);
                return Candidate(query.Kind, new(row.Reference.Owner, id.ToString("D"), row.Reference.Version,
                    row.Reference.Digest, query.Kind), row.Policy);
            }
            case "UOM":
            {
                var source = await access.SourceAsync(OperationsOwnerV1.UomProfile, ct);
                var row = await UomProfileOwnerV1.ReadOwnedAsync(db, source, id, exact, ct);
                if (current && (!row.IsCurrent || row.Profile.Enabled != true)) throw Failure("EST_SOURCE_STALE", 412);
                return Candidate(query.Kind, new(row.Reference.Owner, id.ToString("D"), row.Reference.Version,
                    row.Reference.Digest, query.Kind), row.Profile);
            }
            case "RATE":
            {
                if (manufacturingRates is null) throw Missing();
                var roles = query.Roles ?? original?.Roles;
                var bindings = draft.Bindings.ToDictionary(x => x.Reference.BindingId);
                ValidateRoles(bindings, roles, true);
                if (current)
                    foreach (var role in roles!.Members())
                        await RequireCurrentBinding(access, draft, bindings[role.BindingId], ct);
                var unit = Resolve(bindings, roles!.MeasureUnit, "UOM").Value;
                var unitCode = unit.GetProperty("code").GetString()!;
                var rate = await manufacturingRates.ReadForEstimate(access, draft.LegalEntityKey, id, exact,
                    draft.Body.BasisDate, unitCode, query.FinanceContext, current, ct);
                if (current)
                {
                    var currency = Resolve(bindings, roles.Currency, "CURRENCY").Value;
                    if (ratesMatch(currency, "code", rate.Currency) == false ||
                        roles.Material is not null ||
                        roles.Usage is not null || roles.Engineering is not null)
                        throw Invalid("EST_RATE_SELECTOR_STALE");
                    if (rate.Amount == "0" && rate.ZeroRateApproval is null)
                        throw Failure("EST_SOURCE_STALE", 412);
                }
                var candidate = rate.ZeroRateApproval is null
                    ? Candidate(query.Kind, rate.Reference, new { rate.Amount, rate.Currency, rate.Unit, rate.OperationId })
                    : Candidate(query.Kind, rate.Reference, new { rate.Amount, rate.Currency, rate.Unit, rate.OperationId, rate.ZeroRateApproval });
                return candidate with { OwnerWatermark = rate.OwnerWatermark };
            }
            case "MAIN":
            {
                var request = await ReadMain(access, draft, id, query.Version, current, ct);
                return Candidate(query.Kind, request.Reference, request);
            }
            case "ENGINEERING":
            case "ROUTE_STEP":
                return await ReadTechnicalSource(access, draft, query, id, current, original, ct);
            case "USAGE":
                if (draftOriginals is null) throw Missing();
                return await draftOriginals.EngineeringSource(access, draft, query.Kind, id, query.Version, current, ct);
            default:
                throw Invalid("EST_SOURCE_KIND_INVALID");
        }

        static bool ratesMatch(JsonElement value, string member, string expected) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(member, out var item) && item.GetString() == expected;
    }

    private async Task<EstimateSourceCandidateV2> ReadTechnicalSource(OperationsAccessV1 access, EstimateFullDraftV2 draft,
        EstimateSourceQueryV2 query, Guid id, bool current, EstimateDraftBindingV2? original, CancellationToken ct)
    {
        var saved = original?.Value.Deserialize<EstimateDraftEngineeringOriginalV2>(CommercialCanonicalV1.Json);
        var mapping = saved?.Mapping ?? query.Mapping;
        var digest = original?.Source?.Digest ?? query.EvidenceDigest;
        var occurrence = saved?.OccurrenceId ?? query.OccurrenceId;
        if (mapping is null || !SheetPriceProfileCatalogV1.Digest(digest) || query.Version is null)
            throw Invalid("EST_TECHNICAL_SELECTOR_INVALID");
        var product = saved?.BusinessProduct;
        if (product is null)
        {
            var idBinding = Resolve(draft.Bindings.ToDictionary(x => x.Reference.BindingId), draft.Body.Product, "PRODUCT").Source;
            if (idBinding is null || !Guid.TryParse(idBinding.Id, out var productId)) throw Missing();
            product = new(idBinding.Owner, productId, idBinding.Version, idBinding.Digest);
        }
        var qualified = await EngineeringProductMappingService.ReadUsageAsync(db, access, mapping, current, ct);
        if (qualified.ConfirmedLegalScope is not { TechnicalScope: { } technical } legal ||
            legal.LegalEntity.Key != draft.LegalEntityKey || legal.IdentitySite.ProductRef != product)
            throw Missing();
        var engineering = legal.IdentitySite.EngineeringRef;
        if (query.Kind == "ROUTE_STEP" && engineeringRoutes is not null && occurrence is Guid step && step != Guid.Empty)
        {
            var reference = new EngineeringSourceRefV1(EngineeringRoutingValuesV1.Owner, id, query.Version, digest!);
            var route = await engineeringRoutes.Source(access, reference, technical.RevisionRef.Id, engineering, current, ct);
            if (route.Body.ProductRef != engineering || route.Body.SiteRef != legal.IdentitySite.SiteRef ||
                route.Body.Operations.SingleOrDefault(x => x.OccurrenceId == step) is not { } operation) throw Missing();
            return Candidate(query.Kind, new(reference.Owner, id.ToString("D"), route.Reference.Version, route.Reference.Digest, query.Kind),
                new EstimateDraftEngineeringOriginalV2(product, mapping, engineering, step, operation.ProcessCode, null));
        }
        if (query.Kind == "ENGINEERING" && engineeringBaselines is not null && occurrence is null)
        {
            var reference = new EngineeringSourceRefV1("Main.Plm.EngineeringBaseline.v1", id, query.Version, digest!);
            var baseline = await engineeringBaselines.Source(access, reference, current, ct);
            if (baseline.Original.EvidenceMode != "REAL" || baseline.Original.Check.Input.ProductRef != engineering ||
                baseline.Original.Command.Revision != technical.RevisionRef ||
                baseline.Original.Command.Configuration != technical.ConfigurationRef) throw Missing();
            return Candidate(query.Kind, new(reference.Owner, id.ToString("D"), baseline.Reference.Version, baseline.Reference.Digest, query.Kind),
                new EstimateDraftEngineeringOriginalV2(product, mapping, engineering, null, null, baseline.Original.Manifest.Digest));
        }
        throw Missing();
    }

    private async Task<EstimateMainRequestOriginalV2> ReadMain(OperationsAccessV1 access, EstimateFullDraftV2 draft,
        Guid id, string? version, bool current, CancellationToken ct)
    {
        if (draftOriginals is null) throw Missing();
        var result = await draftOriginals.MainRequest(access, draft.LegalEntityKey, draft.BaseCd, id, version, current, ct);
        if (!SheetPriceProfileCatalogV1.Code(result.RootKey, 128) || !Reference(result.Reference) ||
            result.Reference.Id != id.ToString("D") || result.Reference.Purpose != "MAIN" ||
            result.SourceHandoff.HandoffId == Guid.Empty ||
            result.SourceHandoff.AccountId == Guid.Empty || result.SourceHandoff.OpportunityId == Guid.Empty ||
            result.SourceHandoff.IntentId == Guid.Empty || !SheetPriceProfileCatalogV1.Digest(result.SourceHandoff.IntentDigest))
            throw Missing();
        if (version is not null && version != result.Reference.Version && !current) throw Missing();
        if (version is not null && version != result.Reference.Version) throw Failure("EST_SOURCE_STALE", 412);
        _ = CommercialWireV1.Revision(result.SourceHandoff.RequestVersion);
        _ = CommercialWireV1.Revision(result.SourceHandoff.RequirementVersion);
        _ = CommercialWireV1.Revision(result.SourceHandoff.ForecastVersion);
        if (result.Customer is { } customer)
        {
            var mapping = result.Mapping;
            if (mapping is not { State: "LINKED" } || mapping.AccountId != result.SourceHandoff.AccountId ||
                mapping.LegalEntityKey != draft.LegalEntityKey || mapping.BpId != customer.Id ||
                !SheetPriceProfileCatalogV1.Digest(mapping.SemanticHash)) throw Missing();
            _ = CommercialWireV1.Revision(mapping.MappingRevision);
            await prices.RequireEstimateCustomer(access, draft.LegalEntityKey, draft.BaseCd, result.Customer, ct);
        }
        else if (result.Mapping is not null) throw Missing();
        return result;
    }

    private static EstimateSourceCandidateV2 Candidate<T>(string kind, EstimatePriceSourceRefV2 reference, T value,
        EstimatePaperCoverageEvidenceV2? coverage = null) =>
        new(Guid.NewGuid(), kind, reference, JsonSerializer.SerializeToElement(value, CommercialCanonicalV1.Json), coverage);

    private async Task RequireCurrentBinding(OperationsAccessV1 access, EstimateFullDraftV2 draft,
        EstimateDraftBindingV2 binding, CancellationToken ct)
    {
        if (binding.Knowledge != "MATCH" || binding.Source is not { } source || !Guid.TryParse(source.Id, out var id))
            throw Invalid("EST_ASSUMPTION_DEPENDENCY_UNPROVEN");
        var query = new EstimateSourceQueryV2(binding.Kind, id, source.Version, null, null, binding.Roles);
        if ((await ReadSource(access, draft, query, true, binding, ct)).Reference != source)
            throw Failure("EST_SOURCE_STALE", 412);
    }

    private async Task RequireDraftDisclosure(OperationsAccessV1 access, EstimateFullDraftV2 draft, CancellationToken ct)
    {
        await prices.RequireEstimateBase(access, draft.LegalEntityKey, draft.BaseCd, manage: false, ct);
        if (draft.MainSource is { } main)
        {
            if (!Guid.TryParse(main.Reference.Id, out var id)) throw Missing();
            var exact = await ReadMain(access, draft, id, main.Reference.Version, false, ct);
            if (exact.Reference != main.Reference || exact.SourceHandoff != main.SourceHandoff ||
                exact.Customer != main.Customer || exact.Mapping != main.Mapping)
                throw Missing();
        }
        foreach (var item in draft.Bindings.Where(x => x.Source is not null))
        {
            var reference = item.Source!;
            if (!Guid.TryParse(reference.Id, out var id)) throw Missing();
            var historyQuery = new EstimateSourceQueryV2(item.Kind, id, reference.Version, null, null, item.Roles);
            if ((await ReadSource(access, draft, historyQuery, false, item, ct)).Reference != reference) throw Missing();
        }
    }
}
