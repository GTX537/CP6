using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MobileWork_label_frozen_source_unknown_or_ack_never_proves_paper_or_stock(bool ack)
    {
        using var key = RSA.Create(2048);
        await using var h = await LabelSeed("create");
        await GrantMobile(h);
        await SeedMobileOwner(h);
        var db = h.Db;
        var device = LabelDevice(h);
        var pem = key.ExportSubjectPublicKeyInfoPem();
        await db.ClientDevices.ExecuteUpdateAsync(s => s.SetProperty(x => x.PublicKey, pem)
            .SetProperty(x => x.ActivatedAt, DateTime.UtcNow));
        await using var host = await AuthenticationApiProcess.Start(db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var session = await DeviceNativeLogin(host, h, device);
        const string jobs = "api/v2/wms/label-jobs";
        Task<HttpResponseMessage> Post(string path, object body) => host.Send(OperationsRequest(cookies, HttpMethod.Post, path, body));
        var jobKey = Guid.NewGuid();
        var frozen = await WorkResult(await Post(jobs, LabelCreateInput(h, jobKey)));
        var jobNo = frozen.GetProperty("jobNo").GetString()!;
        await db.LabelTemplates.ExecuteUpdateAsync(s => s.SetProperty(x => x.TemplateBody, "新版"));
        object Create(Guid op) => new { contract = "S1-WMS-MOBILE-3", operationId = op, action = "create",
            source = new { kind = "LABEL", sourceLine = Guid.NewGuid(), scopeVersion = "1", warehouseCd = "W1",
                from = "FROM", to = "TO", labelOperationId = jobKey, purpose = "出货箱标" } };
        var create = Create(Guid.NewGuid());
        var initial = await WorkResult(await Post(WorkPath, create));
        using var duplicate = await Post(WorkPath, Create(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var task = initial.GetProperty("task");
        var taskId = task.GetProperty("id").GetGuid();
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(frozen.GetProperty("templateBody").GetString()!))).ToLowerInvariant(),
            task.GetProperty("print").GetProperty("templateDigest").GetString());
        var path = $"{WorkPath}/{taskId:D}";
        object Move(string action) => new { contract = "S1-WMS-MOBILE-3", action, operationId = Guid.NewGuid(), taskId,
            expectedTag = task.GetProperty("tag").GetString(), executionId = task.GetProperty("executionId").GetGuid(),
            executionVersion = task.GetProperty("executionVersion").GetInt32(), deviceId = device,
            completion = action != "complete" ? null : new { acceptedScanRefs = Array.Empty<Guid>(),
                profileDigest = task.GetProperty("profile").GetProperty("digest").GetString() } };
        Task<HttpResponseMessage> Native(object body)
        {
            var request = DeviceBearer(session.AccessToken, HttpMethod.Post, path, body);
            var bytes = Encoding.UTF8.GetBytes($"S1-WMS-MOBILE-3\n{h.Tenant:D}\n{h.User:D}\n")
                .Concat(JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web)).ToArray();
            request.Headers.Add("X-Mobile-Signature", Convert.ToBase64String(key.SignData(bytes,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
            return host.Send(request);
        }
        foreach (var step in new[] { "claim", "start" })
            task = (await WorkResult(await Native(Move(step)))).GetProperty("task");
        var attempt = Guid.NewGuid();
        var printing = await WorkResult(await Post($"{jobs}/{jobNo}/claim", new LabelJobCommand { OperationId = attempt,
            DeviceId = device, RowVersion = frozen.GetProperty("rowVersion").GetString()! }));
        // 打印已经领取，移动任务仍为 IN_PROGRESS。不能等第一次 complete 后才封住这些出口。
        foreach (var action in new[] { "pause", "release", "takeover", "cancel" })
        {
            var block = new { contract = "S1-WMS-MOBILE-3", action, operationId = Guid.NewGuid(), taskId,
                expectedTag = task.GetProperty("tag").GetString(), executionId = task.GetProperty("executionId").GetGuid(),
                executionVersion = task.GetProperty("executionVersion").GetInt32(), reason = "模拟换班",
                deviceId = action == "cancel" ? null : device };
            using var denied = action == "cancel" ? await Post(path, block) : await Native(block);
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
            Assert.Contains("WORK_QUERY_ORIGINAL_ONLY", await denied.Content.ReadAsStringAsync());
        }
        if (ack)
            await WorkResult(await Post($"{jobs}/{jobNo}/complete", new LabelJobCommand { OperationId = Guid.NewGuid(),
                DeviceId = device, RowVersion = printing.GetProperty("rowVersion").GetString()!, ResultMessage = "模拟网关已接收" }));
        var command = Move("complete");
        var result = await WorkResult(await Native(command));
        task = result.GetProperty("task");
        Assert.Equal("OUTCOME_UNKNOWN", result.GetProperty("outcome").GetString());
        Assert.Equal(0, result.GetProperty("dispatchCount").GetInt32());
        Assert.Equal(attempt, result.GetProperty("ownerCommandKey").GetGuid());
        Assert.Equal(ack ? "ACKNOWLEDGED" : "UNKNOWN", task.GetProperty("print").GetProperty("gateway").GetString());
        Assert.Equal("UNPROVEN", task.GetProperty("print").GetProperty("physical").GetString());
        Assert.Equal(result.GetRawText(), (await WorkResult(await Native(command))).GetRawText());
        using var resend = await Native(Move("complete"));
        Assert.Equal(HttpStatusCode.Conflict, resend.StatusCode);
        Assert.Contains("WORK_QUERY_ORIGINAL_ONLY", await resend.Content.ReadAsStringAsync());
        if (!ack)
            await WorkResult(await Post($"{jobs}/{jobNo}/complete", new LabelJobCommand { OperationId = Guid.NewGuid(),
                DeviceId = device, RowVersion = printing.GetProperty("rowVersion").GetString()!, ResultMessage = "模拟迟到回执" }));
        var op = result.GetProperty("operationId").GetGuid();
        var observed = await WorkResult(await host.Send(OperationsRequest(cookies, HttpMethod.Get, $"{WorkPath}/operations/{op:D}/outcome")));
        Assert.Equal(attempt, observed.GetProperty("ownerCommandKey").GetGuid());
        Assert.Equal("OUTCOME_UNKNOWN", observed.GetProperty("knowledge").GetString());
        Assert.Equal("ACKNOWLEDGED", observed.GetProperty("print").GetProperty("gateway").GetString());
        Assert.Equal("UNPROVEN", observed.GetProperty("print").GetProperty("physical").GetString());
        Assert.Equal(result.GetRawText(), (await WorkResult(await Native(command))).GetRawText());
        Assert.Equal(1, await db.LabelJobs.Select(x => x.AttemptCount).SingleAsync());
        Assert.Empty(await db.StockTransactions.ToArrayAsync());
    }
}
