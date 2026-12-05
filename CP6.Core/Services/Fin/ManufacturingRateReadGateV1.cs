using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Mes;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.ManufacturingRateStoreV1;

namespace CP6.Core.Services.Fin;

internal sealed class ManufacturingRateReadGateV1
{
    internal const string NotFoundCode = "RATE_VERSION_NOT_FOUND";

    private ManufacturingRateReadGateV1(OperationsAccessV1 rates, OperationsAccessV1? centerSources, IQueryable<WorkCenter> centers)
    {
        RateAccess = rates;
        CenterSources = centerSources;
        Centers = centers;
    }

    internal OperationsAccessV1 RateAccess { get; }
    internal OperationsAccessV1? CenterSources { get; }
    internal IQueryable<WorkCenter> Centers { get; }

    internal static async Task<ManufacturingRateReadGateV1> OpenAsync(CP6Context db, OperationsAccessV1 access, CancellationToken ct)
    {
        OperationsAccessV1 rates;
        try
        {
            rates = await access.SourceAsync(OperationsOwnerV1.ProcessCostRate, ct);
            rates.RequireUnmaskedRates();
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw MissingRate();
        }

        var centers = rates.PublishedRateCenters();
        try
        {
            var resource = await access.SourceAsync(OperationsOwnerV1.WorkCenter, ct);
            var readable = resource.WorkCenterResourceSources(db);
            return new(rates, resource, centers.Where(center => readable.Any(row => row.Id == center.Id)));
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            return new(rates, null, centers.Where(_ => false));
        }
    }

    internal bool MakerReadable(Guid maker) => !RateAccess.PublishedRatesOwnedOnly || maker == RateAccess.ActorId;

    internal IQueryable<RateRow> FilterMakers(IQueryable<RateRow> versions)
    {
        var mine = RateAccess.ActorId;
        return RateAccess.PublishedRatesOwnedOnly ? versions.Where(rate => rate.Maker == mine) : versions;
    }

    internal void RequireMakers(IEnumerable<Guid> makers)
    {
        if (makers.Any(maker => !MakerReadable(maker)))
            throw MissingRate();
    }

    internal async Task RequireAsync(IEnumerable<(Guid Center, Guid Maker)> versions, CancellationToken ct)
    {
        var required = versions.ToArray();
        RequireMakers(required.Select(rate => rate.Maker));
        var centers = required.Select(rate => rate.Center).Distinct().ToArray();
        if (centers.Length != 0 && await Centers.CountAsync(row => centers.Contains(row.Id), ct) != centers.Length)
            throw MissingRate();
    }

    internal static OrderPriceCorrectionException MissingRate() => new(NotFoundCode, 404);
}
