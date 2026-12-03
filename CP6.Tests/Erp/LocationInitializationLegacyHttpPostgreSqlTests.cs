using System.Net;
using System.Text;
using System.Text.Json;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task LocationInitialization_unregistered_closed_draft_request_keeps_the_original_HTTP_contract()
    {
        await using var h = await Seed();
        await GrantMaster(h);
        var existing = new Location { Id = Guid.Parse("abcd1234-8888-4123-8000-111111111111"), WarehouseCd = "OLD", LocationCd = "ORIGINAL" };
        h.Db.Locations.Add(existing);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        const string route = "api/wms/warehouses/0f04d14c-655a-4dd6-b1e9-bc3bdbc86d02/location-drafts-v1";
        const string body = """{"operationId":"11111111-1111-4111-8111-111111111111","authorityVersion":"1","expectedPolicyVersion":"1","expectedHierarchyRevision":"1","locationCode":"ZONE","parentLocationId":null,"locationLevel":1,"sourceKind":"SPACE"}""";
        using var request = OperationsRequest(cookies, HttpMethod.Post, route);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await host.Send(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        var problem = System.Text.Json.Nodes.JsonNode.Parse(raw)!.AsObject();
        Assert.Contains("sourceKind", raw);
        problem.Remove("traceId");
        const string oldBody = """{"sourceKind":"SPACE"}""";
        using var invalid = OperationsRequest(cookies, HttpMethod.Patch, $"api/wms/warehouse/owner-v1/locations/{existing.Id}/name");
        invalid.Headers.Add("Idempotency-Key", "abcde012-2222-4123-8000-111111111111");
        invalid.Content = new StringContent(oldBody, Encoding.UTF8, "application/json");
        using var rejected = await host.Send(invalid);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var oldResponse = await rejected.Content.ReadAsStringAsync();
        Assert.Equal("""{"code":400,"message":"UNEXPECTED_FIELD"}""",oldResponse);
        Assert.Equal(1,await h.Db.Locations.IgnoreQueryFilters().CountAsync(x => x.TenantId == h.Tenant));
        var path = Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!;
        await File.WriteAllTextAsync(Path.Combine(path, "legacy-contract.json"),
            JsonSerializer.Serialize(new { body, raw, status = (int)response.StatusCode, stable = problem,oldBody,oldResponse }));
    }
}
