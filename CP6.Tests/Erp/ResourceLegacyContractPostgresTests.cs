using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0801_postgres_unregistered_legacy_http_rejects_unknown_field_and_accepts_original_shape()
    {
        await using var h = await Seed();
        var authority = await GrantMachine(h);
        await SeedMachine(h);
        var source = new ResourceSourceOwnerV1(h.Db, authority);
        var before = Assert.Single(await source.ListAsync("MACHINE"));
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var browser = await Login(host, h);
        const string path = "api/mes/resource-sources/owner-v1/MACHINE/commands";
        var patch = new ResourceSourceCommandV1(Guid.NewGuid(), before.Reference, [new("name", "模拟旧入口")]);
        var invalid = JsonSerializer.SerializeToNode(patch, JsonSerializerOptions.Web)!.AsObject();
        invalid["unexpectedResourceField"] = true;

        using var denied = await host.Send(OperationsRequest(browser, HttpMethod.Post, path, invalid));
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        var problem = JsonNode.Parse(await denied.Content.ReadAsStringAsync())!.AsObject();
        problem.Remove("traceId");
        Assert.Equal(before.Reference, (await source.ReadAsync("MACHINE", before.Reference.Id)).Reference);

        using var accepted = await host.Send(OperationsRequest(browser, HttpMethod.Post, path, patch));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var after = await source.ReadAsync("MACHINE", before.Reference.Id);
        Assert.Equal("模拟旧入口", after.Source.GetProperty("master").GetProperty("name").GetString());
        if (Environment.GetEnvironmentVariable("CP6_WP0801_PROBE_OUTPUT") is { } evidence)
            await File.WriteAllTextAsync(evidence, problem.ToJsonString());
    }
}
