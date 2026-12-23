using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1050_HTTP_uses_exact_original_current_scope_and_uniform_no_store()
    {
        await using var h = await Seed();
        var p = await DirectoryPair(h);
        await AdoptionPermissions(h);
        var source = new SimulatedSpacePublisher();
        var service = Adoptions(h, source);
        var w = p.Cut.WarehouseId;
        var view = await service.ReceiveAsync(w, Delivery(source, Publication(p), p.Cut.OperationId));
        var c = AdoptionCommand(view);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D") });
        var cookies = await Login(host, h);
        var root = $"api/wms/warehouse/{w.ToString("D").ToUpperInvariant()}/space-adoptions-v1";
        var url = $"{root}/{c.CanonicalId}";
        var operation = $"{root}/operations/{c.OperationId}";
        async Task<byte[]> Call(string path, HttpStatusCode status, SpaceAdoptionCommandV1? request = null, string? tag = null)
        {
            using var message = OperationsRequest(cookies, request == null ? HttpMethod.Get : HttpMethod.Post, path,
                request == null ? null : JsonSerializer.SerializeToNode(request, JsonSerializerOptions.Web));
            if (request != null)
            {
                message.Headers.TryAddWithoutValidation("Idempotency-Key", request.OperationId.ToString("D").ToUpperInvariant());
                message.Headers.TryAddWithoutValidation("If-Match", tag ?? request.Etag);
            }
            using var response = await host.Send(message);
            Assert.Equal(status, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var inbox = await Call(root, HttpStatusCode.OK);
        Assert.Equal(c.CanonicalId, JsonNode.Parse(inbox)!["data"]!["ids"]![0]!.GetValue<Guid>());
        var preview = await Call(url + "/precheck", HttpStatusCode.OK);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(preview)!["data"], JsonSerializer.SerializeToNode(view, JsonSerializerOptions.Web)));
        await Call(url + "/commands", HttpStatusCode.PreconditionFailed, c, "W/" + c.Etag);
        await Call(url + "/commands", HttpStatusCode.BadRequest, c with { CanonicalId = Guid.NewGuid() });
        await Call(url + "/commands", HttpStatusCode.ServiceUnavailable, c);
        await NoDirectoryEffects(h);
        var applied = await service.CommandAsync(w, c);
        var saved = await Call(operation, HttpStatusCode.OK);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(saved)!["data"], JsonSerializer.SerializeToNode(applied, JsonSerializerOptions.Web)));
        // 仅在验收明确指定新目录时写出模拟发布的真实 HTTP 正文，供组件逐字段核对。
        if (Environment.GetEnvironmentVariable("CP6_WP1050_SAMPLE") is { } folder && Path.IsPathFullyQualified(folder))
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "preview.json"), preview);
            await File.WriteAllBytesAsync(Path.Combine(folder, "applied.json"), saved);
        }
        var replay = await Call(url + "/commands", HttpStatusCode.OK, c);
        Assert.Equal(saved, replay);
        var wrong = c with { SemanticDigest = new string('0', 64) };
        await Call(url + "/commands", HttpStatusCode.Conflict, wrong);
        var missing = await Call($"{root}/operations/{Guid.NewGuid()}", HttpStatusCode.NotFound);
        Assert.Equal(missing, await Call($"{root}/{Guid.NewGuid()}/precheck", HttpStatusCode.NotFound));
        await h.Db.WmsRoleScopes.Where(x => x.RoleId == 72).ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaCd, "ONE"));
        cookies = await Login(host, h);
        foreach (var path in new[] { root, operation, $"{url}/precheck", $"{root}/operations/{Guid.NewGuid()}" })
            Assert.Equal(missing, await Call(path, HttpStatusCode.NotFound));
        Assert.Equal(missing, await Call(url + "/commands", HttpStatusCode.NotFound, wrong));
        await using var foreign = await Seed();
        await LocationDraftSetup(foreign);
        cookies = await Login(host, foreign);
        Assert.Equal(missing, await Call(operation, HttpStatusCode.NotFound));
    }
}
