using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Entity.DomainModels.Space;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_HTTP_catalogue_is_available_before_any_space_source()
    {
        await using var h = await Seed();
        var setup = await LocationDraftSetup(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var url = $"api/wms/warehouse/{setup.Warehouse.ToString("D").ToUpperInvariant()}/space-targets-v1";

        using var response = await host.Send(OperationsRequest(cookies, HttpMethod.Get, url));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Empty(body.RootElement.GetProperty("data").EnumerateArray());
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceTargetDefinition_HTTP_pins_full_roster_and_hides_originals_from_partial_scope()
    {
        await using var h = await Seed();
        var setup = await LocationDraftSetup(h);
        var site = (await LocationDrafts(h).ContextAsync(setup.Warehouse)).SiteRef.Id;
        var target = Guid.NewGuid();
        var source = Guid.NewGuid();
        var added = Guid.NewGuid();
        var publishId = Guid.NewGuid();
        var precheckId = Guid.NewGuid();
        var floor = new Space_Floor { SiteId = site, FloorCode = "SIMULATED", FloorName = "隔离验收楼层" };
        h.Db.Space_Floors.Add(floor);
        await h.Db.SaveChangesAsync();
        h.Db.Space_Locations.Add(new Space_Location { Id = source, FloorId = floor.Id, LocationCode = "SIMULATED-SOURCE" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();

        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var url = $"api/wms/warehouse/{setup.Warehouse}/space-targets-v1";
        var targetUrl = $"{url}/{target}";
        var operationUrl = $"{url}/operations/{publishId}";
        var originalMapping = new
        {
            sourceLocationId = source,
            binId = source,
            mode = "CREATE",
            plannedCreation = new { code = "PLANNED", level = 1, parentLocationId = (Guid?)null, departmentId = (Guid?)null }
        };

        async Task<JsonNode> Call(HttpMethod method, string path, object? payload = null)
        {
            var body = payload == null ? null : JsonSerializer.SerializeToNode(payload);
            using var response = await host.Send(OperationsRequest(cookies, method, path, body));
            var content = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {content}");
            return JsonNode.Parse(content)!["data"]!;
        }

        var published = await Call(HttpMethod.Post, targetUrl, new
        {
            operationId = publishId,
            expectedDefinition = (object?)null,
            memberIds = new[] { source },
            mappings = new[] { originalMapping }
        });
        var definition = published["definition"]!;
        var frozen = await Call(HttpMethod.Post, targetUrl + "/prechecks", new
        {
            operationId = precheckId, definition, action = "ADOPT", memberIds = new[] { source }
        });
        Assert.Equal("READY", (string?)frozen["state"]);
        Assert.NotNull(frozen["cutDigest"]);
        Assert.False((bool)frozen["admissionGrant"]!);
        Assert.Single(frozen["members"]!.AsArray());
        Assert.Equal("Main.Wms.LocationInitialization.DraftWarehouse.v1",
            (string?)frozen["members"]![0]!["initializationCapability"]);
        Assert.False(await h.Db.WmsBins.AnyAsync());
        Assert.False(await h.Db.Locations.IgnoreQueryFilters().AnyAsync(x => x.TenantId == h.Tenant));

        var version2 = await Call(HttpMethod.Post, targetUrl, new
        {
            operationId = Guid.NewGuid(),
            expectedDefinition = definition,
            memberIds = new[] { added, source },
            mappings = new[] { originalMapping }
        });
        Assert.Equal("STALE", (string?)(await Call(HttpMethod.Get, $"{targetUrl}/prechecks/{precheckId}"))["state"]);
        var unknownId = Guid.NewGuid();
        var unknown = await Call(HttpMethod.Post, targetUrl + "/prechecks", new
        {
            operationId = unknownId, definition = version2["definition"], action = "ADOPT", memberIds = new[] { source }
        });
        Assert.Equal("UNKNOWN", (string?)unknown["state"]);
        Assert.Empty(unknown["members"]!.AsArray());

        var missingPaths = new[]
        {
            $"{url}/{Guid.NewGuid()}", targetUrl + "?version=999",
            $"{targetUrl}/prechecks/{Guid.NewGuid()}", $"{url}/operations/{Guid.NewGuid()}"
        };
        async Task<byte[]> NotFound(string path)
        {
            using var response = await host.Send(OperationsRequest(cookies, HttpMethod.Get, path));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var missingBodies = new List<byte[]>();
        foreach (var path in missingPaths)
            missingBodies.Add(await NotFound(path));

        var conflictingPrecheck = JsonSerializer.SerializeToNode(new
        {
            operationId = precheckId, definition, action = "ADOPT", memberIds = new[] { source, added }
        });
        using var conflict = await host.Send(OperationsRequest(cookies, HttpMethod.Post, targetUrl + "/prechecks", conflictingPrecheck));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        await h.Db.WmsRoleScopes.Where(scope => scope.RoleId == 72)
            .ExecuteUpdateAsync(set => set.SetProperty(scope => scope.AreaCd, "ONLY-ONE"));
        cookies = await Login(host, h);
        using var hidden = await host.Send(OperationsRequest(cookies, HttpMethod.Get, operationUrl));
        using var missing = await host.Send(OperationsRequest(cookies, HttpMethod.Get, $"{url}/operations/{Guid.NewGuid()}"));
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(hidden.StatusCode, missing.StatusCode);
        var absent = await missing.Content.ReadAsByteArrayAsync();
        Assert.Equal(absent, await hidden.Content.ReadAsByteArrayAsync());
        using var hiddenVersion = await host.Send(OperationsRequest(cookies, HttpMethod.Get, targetUrl + "?version=1"));
        using var nonexistentVersion = await host.Send(OperationsRequest(cookies, HttpMethod.Get, targetUrl + "?version=999"));
        Assert.Equal(HttpStatusCode.NotFound, hiddenVersion.StatusCode);
        Assert.Equal(hiddenVersion.StatusCode, nonexistentVersion.StatusCode);
        Assert.Equal(absent, await hiddenVersion.Content.ReadAsByteArrayAsync());
        Assert.Equal(absent, await nonexistentVersion.Content.ReadAsByteArrayAsync());
        foreach (var body in missingBodies)
            Assert.Equal(absent, body);
        foreach (var path in missingPaths.Concat(new[] { targetUrl, $"{targetUrl}/prechecks/{precheckId}", $"{targetUrl}/prechecks/{unknownId}" }))
            Assert.Equal(absent, await NotFound(path));
        using var hiddenConflict = await host.Send(OperationsRequest(cookies, HttpMethod.Post, targetUrl + "/prechecks", conflictingPrecheck));
        Assert.Equal(HttpStatusCode.NotFound, hiddenConflict.StatusCode);
        Assert.Equal(absent, await hiddenConflict.Content.ReadAsByteArrayAsync());

        await RevokeTransferAction(h, "wms-location", "query");
        cookies = await Login(host, h);
        using var revoked = await host.Send(OperationsRequest(cookies, HttpMethod.Get, operationUrl));
        Assert.Equal(HttpStatusCode.NotFound, revoked.StatusCode);
        Assert.Equal(absent, await revoked.Content.ReadAsByteArrayAsync());

        await using var other = await Seed();
        await LocationDraftSetup(other);
        var otherCookies = await Login(host, other);
        using var crossTenant = await host.Send(OperationsRequest(otherCookies, HttpMethod.Get, operationUrl));
        Assert.Equal(HttpStatusCode.NotFound, crossTenant.StatusCode);
        Assert.Equal(absent, await crossTenant.Content.ReadAsByteArrayAsync());
    }
}
