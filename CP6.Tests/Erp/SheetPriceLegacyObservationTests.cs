using System.Net;
using System.Text;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0404_legacy_price_list_keeps_original_status_and_body_for_unregistered_scope()
    {
        await using var h = await Seed();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ASPNETCORE_URLS"] = OwnedHttpPort.Url(55472) });
        var login = await Login(host, h);
        const string path = "api/sheet-unit-prices/list?baseCd=PX-UNKNOWN&baseDate=2026-11-27&importDiv=1";
        using var result = await host.Send(OperationsRequest(login, HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var bytes = await result.Content.ReadAsByteArrayAsync();
        Assert.Equal("{\"code\":0,\"message\":\"OK\",\"data\":[]}"u8.ToArray(), bytes);
        if (Environment.GetEnvironmentVariable("CP6_WP04_04_LEGACY_OBSERVATION_OUTPUT") is { } output)
            await File.WriteAllBytesAsync(output, [..Encoding.ASCII.GetBytes("200\n"), ..bytes]);
    }
}
