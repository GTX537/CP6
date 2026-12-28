using System.Net;
using System.Text.Json;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SpacePubHttp_preview_reservation_seal_lookup_and_original_preserve_current_read_gate()
    {
        await using var f = await PrepareSeal();
        var settings = SpaceDesignSettings(f.H.Tenant, f.Input.SiteId);
        settings["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D");
        await using var host = await AuthenticationApiProcess.Start(f.H.Db.Database.GetConnectionString()!, settings);
        var actor = await Login(host, f.H);
        async Task<byte[]> Send(string path, HttpStatusCode expected, object? body = null, string? key = null)
        {
            using var request = OperationsRequest(actor, body == null ? HttpMethod.Get : HttpMethod.Post,
                PublicationPath + path, body);
            if (key != null) request.Headers.Add("Idempotency-Key", key);
            using var response = await host.Send(request);
            Assert.True(response.StatusCode == expected, await OperationsFailure(response));
            return await response.Content.ReadAsByteArrayAsync();
        }

        const HttpStatusCode ok = HttpStatusCode.OK, hidden = HttpStatusCode.NotFound;
        static JsonElement Read(byte[] bytes) => JsonSerializer.Deserialize<JsonElement>(bytes);
        var version = f.Input.VersionId.ToString("D");
        var reservation = $"versions/{version}/reservation";
        var operation = $"operations/lookup?operationKind=SOURCE_FREEZE&targetKey=source-version:{version.ToUpperInvariant()}&operationKey=";
        var before = await f.State();
        var preview = Read(await Send("previews?limit=1", ok, f.Input));
        var ticket = preview.GetProperty("previewId").GetString()!;
        var digest = preview.GetProperty("previewDigest").GetString()!;
        var page = $"previews/{ticket}/items?limit=1";
        Assert.Equal(digest, Read(await Send(page, ok)).GetProperty("previewDigest").GetString());
        var context = Read(await Send("reservations", ok, new { previewId = ticket, previewDigest = digest }));
        Assert.Equal(f.Reservation.ContextRef, context.GetProperty("contextRef").GetString());
        Assert.Equal(f.Reservation.Identity.PublicationId, Read(await Send(reservation, ok)).GetProperty("publicationId").GetGuid());
        var body = f.Body with { PreviewId = ticket };
        var unavailable = Read(await Send("publications", HttpStatusCode.ServiceUnavailable, body, "no-source"));
        Assert.Equal("SOURCE_APPROVAL_UNAVAILABLE", unavailable.GetProperty("code").GetString());
        var missing = await Send(operation + "no-source", hidden);
        Assert.Equal(missing, await Send($"versions/{Guid.NewGuid():D}/reservation", hidden));
        Assert.Equal(missing, await Send($"publications/{Guid.NewGuid():D}", hidden));
        Assert.Equal(before, await f.State());

        // 隔离服务提供已提交批准，正式宿主仍无批准来源。后续读取只依赖当前读权。
        var result = (await f.Submit("order-A/07", body)).Result;
        var original = $"publications/{result.PublicationId:D}";
        var lookup = operation + "order-A%2F07";
        await RevokeTransferAction(f.H, "space", "source:publish");
        await RevokeTransferAction(f.H, "space", "model:publish");
        var sealedState = await f.State();
        foreach (var receipt in new[] { Read(await Send(lookup, ok)), Read(await Send("publications", ok, body, "order-A/07")) })
        {
            Assert.Equal(result.BindingId, receipt.GetProperty("bindingId").GetGuid());
            Assert.Equal(result.PublicationId, receipt.GetProperty("publicationId").GetGuid());
            Assert.Equal("FROZEN", receipt.GetProperty("state").GetString());
            Assert.Equal("AWAITING_DELIVERY_AUTHORIZATION", receipt.GetProperty("transport").GetString());
            Assert.Equal("UNKNOWN", receipt.GetProperty("wmsAdoption").GetString());
            Assert.Equal("UNKNOWN", receipt.GetProperty("runtime").GetString());
        }
        var view = Read(await Send(original, ok));
        Assert.Equal(result.ManifestDigest, view.GetProperty("result").GetProperty("manifestDigest").GetString());
        var target = Assert.Single(view.GetProperty("targets").EnumerateArray());
        Assert.Equal(f.Input.TargetDefinitionRef.TargetId, target.GetProperty("targetId").GetGuid());
        Assert.NotEmpty(target.GetProperty("raw").GetBytesFromBase64());
        Assert.Equal(missing, await Send("publications", hidden, body, "new-key"));
        Assert.Equal(missing, await Send("reservations", hidden, new { previewId = ticket, previewDigest = digest }));
        await RevokeTransferAction(f.H, "space", "model:read");
        foreach (var path in new[] { lookup, operation + "missing", original, reservation, page })
            Assert.Equal(missing, await Send(path, hidden));
        Assert.Equal(missing, await Send("previews", hidden, f.Input));
        Assert.Equal(missing, await Send("publications", hidden, body with { Reason = "改稿" }, "order-A/07"));
        Assert.Equal(sealedState, await f.State());
    }
}
