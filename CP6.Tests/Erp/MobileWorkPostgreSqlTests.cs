using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string WorkPath = "api/v2/wms/tasks/work-tasks";
    private static object WorkCreate(Guid operationId, Guid sourceLine, string product = "P1") => new
    {
        contract = "S1-WMS-MOBILE-3", operationId, action = "create",
        source = new { kind = "MOVE", sourceLine, scopeVersion = "1", warehouseCd = "W1",
            from = "FROM", to = "TO", product, quantity = "12.12345678", uom = "EA" }
    };

    private static async Task<JsonElement> WorkResult(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        using (response)
        {
            Assert.True(response.StatusCode == status, $"{response.StatusCode} {await OperationsFailure(response)}");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var value = doc.RootElement;
            return (value.TryGetProperty("data", out var data) ? data : value).Clone();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task MobileWork_original_full_body_business_root_and_current_disclosure()
    {
        await using var h = await Seed();
        await SeedMobileOwner(h);
        await GrantMobile(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var operation = Guid.NewGuid();
        var line = Guid.NewGuid();
        Task<HttpResponseMessage> Send(object body) => host.Send(OperationsRequest(cookies, HttpMethod.Post, WorkPath, body));
        Task<HttpResponseMessage> Read(Guid key) => host.Send(OperationsRequest(cookies, HttpMethod.Get,
            $"{WorkPath}/operations/{key:D}".Replace(key.ToString(), key.ToString().ToUpperInvariant())));
        var input = WorkCreate(operation, line);
        var created = await WorkResult(await Send(input));
        Assert.Equal("PENDING", created.GetProperty("task").GetProperty("status").GetString());
        Assert.Equal(operation, created.GetProperty("operationId").GetGuid());
        Assert.Equal(created.GetRawText(), (await WorkResult(await Send(input))).GetRawText());
        Assert.Equal(created.GetRawText(), (await WorkResult(await Read(operation))).GetRawText());
        using var changed = await Send(WorkCreate(operation, line, "OTHER"));
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        using var duplicate = await Send(WorkCreate(Guid.NewGuid(), line));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var missing = await Read(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await h.Db.WmsRoleScopes.ExecuteDeleteAsync();
        using var hidden = await Read(operation);
        Assert.Equal(missing.StatusCode, hidden.StatusCode);
        Assert.Equal(await missing.Content.ReadAsByteArrayAsync(), await hidden.Content.ReadAsByteArrayAsync());
        using var hiddenConflict = await Send(WorkCreate(operation, line, "OTHER"));
        Assert.Equal(missing.StatusCode, hiddenConflict.StatusCode);
        Assert.Empty(await h.Db.StockTransactions.ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task MobileWork_native_claim_scan_generation_original_and_zero_dispatch()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        await using var h = await DeviceLifecycleSeed(key.ExportSubjectPublicKeyInfoPem());
        h.Db.Locations.AddRange(new() { WarehouseCd = "W1", LocationCd = "FROM", AreaCd = "A" },
            new() { WarehouseCd = "W1", LocationCd = "TO", AreaCd = "A" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var native = await DeviceNativeLogin(host, h, "D1");
        var create = WorkCreate(Guid.NewGuid(), Guid.NewGuid());
        var first = await WorkResult(await host.Send(OperationsRequest(cookies, HttpMethod.Post, WorkPath, create)));
        var task = first.GetProperty("task");
        var taskId = task.GetProperty("id").GetGuid();
        var path = $"{WorkPath}/{taskId:D}";
        object Input(string action, string device = "D1", object? scan = null, object? completion = null, string? reason = null)
            => new { contract = "S1-WMS-MOBILE-3", operationId = Guid.NewGuid(), action, taskId,
                expectedTag = task.GetProperty("tag").GetString(), deviceId = device,
                executionId = task.GetProperty("executionId").GetGuid(),
                executionVersion = task.GetProperty("executionVersion").GetInt32(), scan, completion, reason };
        Task<HttpResponseMessage> Send(object body, bool sign = true)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web);
            var request = DeviceBearer(native.AccessToken, HttpMethod.Post, path, body);
            if (sign)
            {
                var message = System.Text.Encoding.UTF8.GetBytes($"S1-WMS-MOBILE-3\n{h.Tenant:D}\n{h.User:D}\n").Concat(bytes).ToArray();
                request.Headers.Add("X-Mobile-Signature", Convert.ToBase64String(key.SignData(message,
                    System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1)));
            }
            return host.Send(request);
        }
        async Task<JsonElement> Apply(object input)
        {
            var result = await WorkResult(await Send(input));
            task = result.GetProperty("task");
            return result;
        }
        using var forged = await Send(Input("claim", "D2"));
        Assert.False(forged.IsSuccessStatusCode);
        using var unsigned = await Send(Input("claim"), false);
        Assert.False(unsigned.IsSuccessStatusCode);
        var claim = Input("claim");
        var otherClaim = Input("claim");
        var claimed = await Apply(claim);
        var lost = JsonSerializer.SerializeToElement(otherClaim, JsonSerializerOptions.Web).GetProperty("operationId").GetGuid();
        using var absent = await host.Send(OperationsRequest(cookies, HttpMethod.Get, $"{WorkPath}/operations/{lost:D}"));
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        Assert.Equal("CLAIMED", task.GetProperty("status").GetString());
        Assert.Equal(1, task.GetProperty("executionVersion").GetInt32());
        using var other = await Send(otherClaim);
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal(claimed.GetRawText(), (await WorkResult(await Send(claim))).GetRawText());
        await Apply(Input("start"));
        var profile = task.GetProperty("profile").GetProperty("digest").GetString();
        object Scan(string number, string step, string raw) => Input("scan", scan: new
        { clientScanNo = number, step, raw, profileDigest = profile, inputKind = step == "QUANTITY" ? "MANUAL" : "BARCODE" });
        var scans = new List<Guid>();
        var firstScan = Scan("01", "FROM", "FROM");
        var observation = await Apply(firstScan);
        Assert.Equal(observation.GetRawText(), (await WorkResult(await Send(firstScan))).GetRawText());
        scans.Add(observation.GetProperty("scanId").GetGuid());
        var repeated = await Apply(Scan("01", "FROM", "FROM"));
        Assert.Equal("SCAN_RETRANSMISSION", repeated.GetProperty("outcome").GetString());
        Assert.Equal(scans[0], repeated.GetProperty("scanId").GetGuid());
        using var clash = await Send(Scan("01", "FROM", "TO"));
        Assert.Equal(HttpStatusCode.Conflict, clash.StatusCode);
        using var partial = await Send(Scan("02", "PRODUCT", "P1|WRONG"));
        Assert.False(partial.IsSuccessStatusCode);
        using var longCode = await Send(Scan("02", "PRODUCT", new string('X', 513)));
        Assert.Equal(HttpStatusCode.BadRequest, longCode.StatusCode);
        foreach (var (number, step, raw) in new[] { ("02", "PRODUCT", "P1"), ("03", "TO", "TO"), ("04", "QUANTITY", "3") })
            scans.Add((await Apply(Scan(number, step, raw))).GetProperty("scanId").GetGuid());
        object Complete(string qty) => Input("complete", completion: new { acceptedScanRefs = scans.ToArray(), quantity = qty, profileDigest = profile });
        using var staleProfile = await Send(Input("complete", completion: new
            { acceptedScanRefs = scans.ToArray(), quantity = "3", profileDigest = new string('a', 64) }));
        Assert.Equal(HttpStatusCode.Conflict, staleProfile.StatusCode);
        Assert.Contains("WORK_PROFILE_CHANGED", await staleProfile.Content.ReadAsStringAsync());
        using var wrong = await Send(Complete("5"));
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        var fenced = await Apply(Complete("3"));
        Assert.Equal("REQUIRED_FENCED", fenced.GetProperty("outcome").GetString());
        Assert.Equal(0, fenced.GetProperty("dispatchCount").GetInt32());
        Assert.Equal("IN_PROGRESS", task.GetProperty("status").GetString());
        await Apply(Input("pause", reason: "暂离"));
        using var paused = await Send(Scan("05", "PRODUCT", "P1"));
        Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);
        await Apply(Input("release", reason: "交班"));
        await Apply(Input("claim"));
        Assert.Equal(2, task.GetProperty("executionVersion").GetInt32());
        await Apply(Input("start"));
        using var oldNumber = await Send(Scan("01", "FROM", "FROM"));
        Assert.Equal(HttpStatusCode.Conflict, oldNumber.StatusCode);
        using var oldScans = await Send(Complete("3"));
        Assert.Equal(HttpStatusCode.Conflict, oldScans.StatusCode);
        await h.Db.ClientDevices.Where(x => x.DeviceId == "D1").ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Disabled"));
        using var revoked = await Send(Scan("06", "FROM", "FROM"));
        Assert.False(revoked.IsSuccessStatusCode);
        var original = await WorkResult(await host.Send(OperationsRequest(cookies, HttpMethod.Get,
            $"{WorkPath}/operations/{claimed.GetProperty("operationId").GetGuid():D}")));
        Assert.Equal(claimed.GetRawText(), original.GetRawText());
        Assert.Empty(await h.Db.StockTransactions.ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task MobileWork_two_real_actors_claim_same_revision_exactly_one_wins()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        await using var h = await DeviceLifecycleSeed(key.ExportSubjectPublicKeyInfoPem());
        h.Db.Locations.AddRange(new() { WarehouseCd = "W1", LocationCd = "FROM", AreaCd = "A" },
            new() { WarehouseCd = "W1", LocationCd = "TO", AreaCd = "A" });
        var second = await h.Db.Sys_Users.SingleAsync(x => x.UserName == "pin-target");
        var random = Guid.NewGuid().ToString("N") + "Ab!";
        second.Password = new CP6.Core.Services.Sys.BCryptPasswordHasher(4).Hash(random);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var native = await DeviceNativeLogin(host, h, "D1");
        using var login = await host.Send(new HttpRequestMessage(HttpMethod.Post, "api/client-auth/login")
        {
            Content = JsonContent.Create(new { tenantCode = h.Tenant.ToString("N"), userName = second.UserName,
                password = random, client = new { clientKind = "Windows", deviceId = "D2", appVersion = "1.0.0" } })
        });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var competitor = (await login.Content.ReadFromJsonAsync<CP6.Entity.DTOs.Client.NativeAuthResult>())!.Session!;
        var created = await WorkResult(await host.Send(OperationsRequest(cookies, HttpMethod.Post, WorkPath,
            WorkCreate(Guid.NewGuid(), Guid.NewGuid()))));
        var task = created.GetProperty("task");
        var id = task.GetProperty("id").GetGuid();
        var path = $"{WorkPath}/{id:D}";
        Task<HttpResponseMessage> Claim(Guid actor, string device, string token)
        {
            var body = new { contract = "S1-WMS-MOBILE-3", action = "claim", operationId = Guid.NewGuid(), taskId = id,
                expectedTag = task.GetProperty("tag").GetString(), executionId = Guid.Empty, executionVersion = 0, deviceId = device };
            var request = DeviceBearer(token, HttpMethod.Post, path, body);
            var message = System.Text.Encoding.UTF8.GetBytes($"S1-WMS-MOBILE-3\n{h.Tenant:D}\n{actor:D}\n")
                .Concat(JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web)).ToArray();
            request.Headers.Add("X-Mobile-Signature", Convert.ToBase64String(key.SignData(message,
                System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1)));
            return host.Send(request);
        }
        var replies = await Task.WhenAll(Claim(h.User, "D1", native.AccessToken), Claim(second.Id, "D2", competitor.AccessToken));
        using var one = replies[0];
        using var two = replies[1];
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, replies.Select(x => x.StatusCode).Order().ToArray());
        var current = await WorkResult(await host.Send(OperationsRequest(cookies, HttpMethod.Get, path)));
        Assert.Equal(1, current.GetProperty("executionVersion").GetInt32());
        Assert.Equal("CLAIMED", current.GetProperty("status").GetString());
    }
}
