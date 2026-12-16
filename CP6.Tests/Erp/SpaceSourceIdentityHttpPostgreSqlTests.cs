using System.Net;
using System.Text.Json.Nodes;
using CP6.Entity.DomainModels.Space;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_HTTP_legacy_empty_warehouse_keeps_long_code_without_expanding_scope()
    {
        await using var h = await Seed();
        await EngineeringAction(h, "space-site", "query");
        var site = new Space_Site { SiteCode = "OLD", SiteName = "模拟旧站点" };
        h.Db.Space_Sites.Add(site);
        await h.Db.SaveChangesAsync();
        var source = Assert.Single(await TargetSources(h, Guid.Empty, knownSite: site.Id));
        var code = new string('X', 31);
        await h.Db.Space_Locations.Where(x => x.Id == source)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.LocationCode, code));
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var path = $"api/space/site/{site.Id.ToString("D").ToUpperInvariant()}/source-identities-v1";
        using var response = await host.Send(OperationsRequest(cookies, HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var directory = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["data"]!;
        output.WriteLine("SIMULATED_LEGACY=" + directory.ToJsonString());
        Assert.Equal("OLD", (string?)directory["legacyWarehouseCode"]);
        Assert.Equal("SITE_CODE_FALLBACK", (string?)directory["warehouseOrigin"]);
        Assert.Null(directory["warehouseCd"]);
        var row = Assert.Single(directory["items"]!.AsArray())!;
        Assert.Equal(source, Guid.Parse((string)row["sourceLocationId"]!));
        Assert.Equal(code, (string?)row["locationCode"]);
        Assert.Equal("3", (string?)row["publishVersion"]);
        Assert.Null(row["sourceLocationRevision"]);
        Assert.Equal("MAPPING_UNPROVEN", (string?)row["mappingState"]);
        Assert.False((bool)row["publicationEligible"]!);
        Assert.Null(row["mapping"]);
        Assert.False(await h.Db.WmsBins.AnyAsync());
        Assert.False(await h.Db.Locations.IgnoreQueryFilters().AnyAsync(x => x.TenantId == h.Tenant));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpaceSourceIdentity_HTTP_exact_revision_and_original_hide_missing_children_partial_scope_and_revocation()
    {
        await using var h = await Seed();
        var (site, warehouse, source, input) = await SourceOriginal(h);
        var precheck = await SourceApproval(h, warehouse, source);
        var member = Assert.Single(precheck.Members);
        await Identities(h).RecordAsync(input with { Decision = member.MappingDecision });
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var path = $"api/space/site/{site}/source-identities-v1";
        var revision = $"{path}/{source.ToString("D").ToUpperInvariant()}/revisions/7";
        var lookup = $"{path}/{source}/operations/{input.OperationId}";
        async Task<JsonNode> Read(string url)
        {
            using var result = await host.Send(OperationsRequest(cookies, HttpMethod.Get, url));
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            return JsonNode.Parse(await result.Content.ReadAsStringAsync())!["data"]!;
        }
        async Task<byte[]> Hidden(string url)
        {
            using var result = await host.Send(OperationsRequest(cookies, HttpMethod.Get, url));
            Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
            return await result.Content.ReadAsByteArrayAsync();
        }
        var catalogue = await Read(path);
        output.WriteLine("SIMULATED_APPROVED=" + catalogue.ToJsonString());
        var record = await Read(revision);
        Assert.True(JsonNode.DeepEquals(record, await Read(lookup)));
        Assert.Equal("7", (string?)record["sourceLocationRevision"]);
        Assert.Equal(member.MappingDecision!.Digest, (string?)record["mapping"]!["decision"]!["digest"]);
        Assert.Equal(member.OperationalLocationId, Guid.Parse((string)record["mapping"]!["operationalLocationId"]!));
        var absent = await Hidden($"api/space/site/{Guid.NewGuid()}/source-identities-v1");
        foreach (var child in new[] { $"{path}/{source}/revisions/8", $"{path}/{source}/revisions/07",
                 $"{path}/{Guid.NewGuid()}/revisions/7", $"{path}/{source}/operations/{Guid.NewGuid()}" })
            Assert.Equal(absent, await Hidden(child));

        await using var other = await Seed();
        var second = await SourceOriginal(other);
        cookies = await Login(host, other);
        Assert.Equal(absent, await Hidden(revision));
        Assert.Equal(absent, await Hidden(lookup));
        Assert.Null((await Read($"api/space/site/{second.Site}/source-identities-v1"))["items"]![0]!["mapping"]);

        await h.Db.WmsRoleScopes.Where(s => s.RoleId == 72)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.AreaCd, "ONLY-ONE"));
        cookies = await Login(host, h);
        Assert.Equal(absent, await Hidden(revision));
        Assert.Equal(absent, await Hidden(lookup));
        await RevokeTransferAction(h, "space-site", "query");
        cookies = await Login(host, h);
        Assert.Equal(absent, await Hidden(path));
        Assert.Equal(absent, await Hidden(revision));
        Assert.Equal(absent, await Hidden(lookup));
    }
}
