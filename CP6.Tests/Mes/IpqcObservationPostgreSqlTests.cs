using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0905_B1_observation_storage_and_routes()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var tables = await h.Db.Database.SqlQueryRaw<string>("""
            SELECT relname::text AS "Value" FROM pg_class
            WHERE relnamespace='cp6_ipqc_v1'::regnamespace AND relkind='r'
            """).ToArrayAsync();
        foreach (var table in new[] { "task_revisions", "initial_claims", "observations", "reviews" })
            Assert.Contains(table, tables);
        foreach (var method in new[] { "IpqcEligibility", "IpqcObserve", "IpqcCorrect", "IpqcReview", "IpqcObservationOriginal" })
            Assert.NotNull(typeof(QualityInspectionController).GetMethod(method));
    }
}
