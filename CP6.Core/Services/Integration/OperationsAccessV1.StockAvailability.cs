using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Integration;

internal sealed partial class OperationsAccessV1
{
    internal async Task<StockAvailabilityV1> ReadStockAvailability(Guid poolId, IStockRestrictionSourceV1? restrictions,
        CancellationToken ct)
    {
        var stocks = InventoryStocks();
        if (!await stocks.AnyAsync(s => s.Id == poolId, ct)) throw StockBirthDisclosureV1.Hidden();
        if (restrictions is null || db.Database.CurrentTransaction is null)
            return StockAvailabilityProjectionV1.Unknown(poolId, "STOCK_RESTRICTION_COVERAGE_UNKNOWN");
        var pool = await StockCommittedCutV1.CapturePool(db, stocks, poolId, ct) ?? throw StockBirthDisclosureV1.Hidden();
        var question = new StockAvailabilityQuestionV1(poolId, "RESERVE", "PRODUCTION");
        return await StockAvailabilityProjectionV1.Read(db, this, question, pool, restrictions, ct);
    }
}
