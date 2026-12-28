using CP6.Core.Services.Wms.Transfer;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1010_managed_versions_are_separate_from_native_posting()
    {
        await using var h = await Seed();
        var f = await TransferRequestSetup(h);
        var old = await Requests(h, f.Options).CreateAsync(f.Create);
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_transfer_request_v1.managed_versions') IS NOT NULL AS "Value"
            """).SingleAsync());
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_transfer_request_v1.managed_versions
                WHERE tenant_id={h.Tenant} AND id={old.Request.Id}) AS "Value"
            """).SingleAsync());
    }
}
