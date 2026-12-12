using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;

namespace CP6.Core.Services.Erp;

public sealed partial class SheetPricePublicationV1
{
    internal async Task<EstimateCalculationGuardV2[]> GuardCalculationPrices(OperationsAccessV1 access,
        (EstimateDraftBindingV2 Binding, EstimatePriceLookupV2 Lookup, EstimateMaterialCoverageV2 Coverage)[] request,
        string inputDigest, CancellationToken ct)
    {
        if (request.Length == 0) return [];
        if (!access.HoldsWriteFence || !access.OwnsContext(db) || db.Database.CurrentTransaction is null)
            throw Failure("OWNER_PARTICIPANT_UNPROVEN", 503);
        await store.RequireWriteCatalog(ct);
        var candidates = await ResolveEstimates(access, request.Select(x => x.Lookup).ToArray(), ct);
        return request.Zip(candidates).SelectMany(entry =>
        {
            var ((binding, lookup, coverage), current) = entry;
            var signed = binding.PaperCoverageEvidence!;
            var source = Source(current.Price.Reference);
            var policy = current.Policy.Reference;
            var versions = new[]
            {
                new { Role = "PRICE_COVERAGE_POLICY", Source = policy, OwnerControlVersion = policy.Version },
                new { Role = "PRIMARY", Source = source, OwnerControlVersion = current.Control.ControlRevision }
            };
            var watermark = CommercialCanonicalV1.Digest("EST-PAPER-OWNER-HEADS-2", versions);
            var amount = binding.Value.Deserialize<EstimatePriceRateV2>(CommercialCanonicalV1.Json);
            if (binding.Source != source || signed.PriceSource != source || signed.CoveragePolicy != policy ||
                signed.Criteria.MaterialCoverage != coverage || lookup.Criteria.MaterialCoverage != coverage ||
                amount != current.Rate || binding.OwnerWatermark != watermark)
                throw Failure("EST_SOURCE_STALE", 412);
            return versions.Select(version => new EstimateCalculationGuardV2(binding.Reference, version.Source, version.Role,
                version.OwnerControlVersion, coverage, CommercialCanonicalV1.Digest("EST-PRICE-CALC-GUARD-2",
                    new { binding.Reference, version, coverage, inputDigest, originalRead = signed.Proof.Digest })));
        }).ToArray();
    }
}
