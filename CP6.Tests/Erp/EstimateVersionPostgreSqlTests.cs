using System.Net;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<(EstimateFullDraftV2 Draft, EstimateCalculationRunV2 Run)> SealSource(
        EstimateSheetPriceFixture fixture, EstimatePriceSourceRefV2? product = null, EstimatePriceSourceRefV2? main = null,
        EstimatePriceSourceRefV2? customer = null)
    {
        var owner = fixture.Estimate;
        var body = EmptyDraft(fixture.SourceFixture.Day) with
        {
            ProductType = "SERVICE", MaterialDisposition = "NONE_CONFIRMED",
            NoMaterialReason = "隔离模拟纯服务", Quantities = ["1", "3"]
        };
        var id = (await owner.CreateFullDraftAsync(Guid.NewGuid(), new("PRICE-L", "BPA", body))).EstimateId;
        if (main != null)
        {
            var source = await owner.LookupDraftSourceAsync(id,new("MAIN",Guid.Parse(main.Id),main.Version,null,null,null));
            await owner.BindDraftSourceAsync(id,Guid.NewGuid(),(await Draft()).ETag,
                new(source.Context,source.Candidate.CandidateId,"SIMULATED-MAIN-VERSION"));
        }
        var currency = await Bind("CURRENCY", fixture.Policies[0].Currency);
        var unit = await Bind("UOM", fixture.Policies[0].OutputUnit);
        body = body with { Currency = currency, OutputUnit = unit, Product = product == null ? null : await Bind("PRODUCT", product) };
        if (customer != null) body = body with { Customer = await Bind("CUSTOMER", customer) };
        var saved = await owner.SaveFullDraftAsync(id, Guid.NewGuid(), (await Draft()).ETag, body);
        var roles = new EstimateDraftDependenciesV2(currency, unit, unit, null, null, null);
        await owner.RecordDraftAssumptionAsync(id, Guid.NewGuid(), saved.ETag,
            new("RATE", "1.2", "隔离模拟费率", null, roles));
        var original = await Draft();
        var rate = original.Bindings.Single(x => x.Kind == "RATE_ASSUMPTION").Reference;
        body = body with { CostLines = [new(Guid.NewGuid(), "服务", "OTHER", "逐件服务", null, null,
            "PER_OUTPUT", "1", "隔离模拟", unit, null, rate, null)] };
        await owner.SaveFullDraftAsync(id, Guid.NewGuid(), original.ETag, body);
        var draft = await Draft();
        var result = await owner.CalculateFullDraftAsync(id, Guid.NewGuid(), draft.ETag,
            CalculationRequest(EstimateSheetPriceOwnerV2.DescribeCalculation(draft)));
        return (draft, result.Run);

        Task<EstimateFullDraftV2> Draft() => owner.ReadFullDraftAsync(id, null);
        async Task<EstimatePriceBindingRefV2> Bind(string kind, EstimatePriceSourceRefV2 source)
        {
            var lookup = await owner.LookupDraftSourceAsync(id, new(kind, Guid.Parse(source.Id), source.Version, null, null, null));
            await owner.BindDraftSourceAsync(id, Guid.NewGuid(), (await Draft()).ETag,
                new(lookup.Context, lookup.Candidate.CandidateId, null));
            return (await Draft()).Bindings.Single(x => x.Kind == kind).Reference;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateVersion_WP0409_http_recovery_proves_full_seal_and_withdraw_intents()
    {
        await using var h = await Seed();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => server.Context(new TenantContext { CurrentTenantId = h.Tenant }));
        services.AddDataProtection().PersistKeysToDbContext<CP6Context>().SetApplicationName("CP6");
        await using var provider = services.BuildServiceProvider();
        var f = await PrepareEstimateSheetPrices(h, provider.GetRequiredService<IDataProtectionProvider>(), materialCount: 1);
        var (draft, run) = await SealSource(f);
        var id = draft.EstimateId;
        var seal = (await PrepareSeal(f.Estimate, draft, run, "核对回执")) with { Reason = "理由甲 \"一\"\\二" };
        var key = Guid.NewGuid();
        var first = (await f.Estimate.SealAsync(id, key, draft.ETag, seal)).Receipt;
        var other = seal with { Reason = "理由乙" };
        Assert.Equal("KEY_REUSED_WITH_DIFFERENT_INTENT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            f.Estimate.SealAsync(id, key, draft.ETag, other))).Message);
        var withdraw = new EstimateWithdrawV2(first.Version, 1, "WITHDRAW", "撤回甲");
        var withdrawKey = Guid.NewGuid();
        var tag = first.Control.ETag;
        var second = (await f.Estimate.WithdrawAsync(id, 1, withdrawKey, tag, withdraw)).Receipt;
        var changed = withdraw with { Reason = "撤回乙" };
        Assert.Equal("KEY_REUSED_WITH_DIFFERENT_INTENT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            f.Estimate.WithdrawAsync(id, 1, withdrawKey, tag, changed))).Message);

        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ASPNETCORE_URLS"] = OwnedHttpPort.Url(55475) });
        var auth = await Login(host, h);
        var sealProof = await Proof(first);
        var withdrawProof = await Proof(second);
        Assert.Equal(Expected(key, "SEAL", null, draft.ETag, seal), sealProof);
        Assert.NotEqual(Expected(key, "SEAL", null, draft.ETag, other), sealProof);
        Assert.NotEqual(Expected(key, "SEAL", null, tag, seal), sealProof);
        Assert.NotEqual(Expected(key, "SEAL", null, draft.ETag, seal with { AcknowledgedAssumptions = [] }), sealProof);
        Assert.Equal(Expected(withdrawKey, "WITHDRAW", 1, tag, withdraw), withdrawProof);
        Assert.NotEqual(Expected(withdrawKey, "WITHDRAW", 1, tag, changed), withdrawProof);
        Assert.NotEqual(Expected(withdrawKey, "WITHDRAW", 2, tag, withdraw), withdrawProof);
        Assert.NotEqual(Expected(withdrawKey, "SEAL", 1, tag, withdraw), withdrawProof);
        Assert.NotEqual(Expected(key, "WITHDRAW", 1, tag, withdraw), withdrawProof);

        string Expected<T>(Guid commandKey, string operation, long? number, string etag, T body) =>
            CommercialCanonicalV1.Digest("EST-VERSION-RECOVERY-2", new { commandKey, operation, id, number, etag,
                hash = CommercialCanonicalV1.Digest("EST-VERSION-COMMAND-2", body) });

        async Task<string> Proof(EstimateVersionReceiptV2 receipt)
        {
            using var request = OperationsRequest(auth, HttpMethod.Get,
                $"/api/main/v2/estimates/commands/{receipt.CommandKey.ToString("D").ToUpperInvariant()}");
            using var response = await host.Send(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            var envelope = doc.RootElement;
            Assert.Equal(receipt.ReceiptHash, envelope.GetProperty("data").GetProperty("receiptHash").GetString());
            Assert.True(envelope.TryGetProperty("versionIntentDigest", out var proof), "A19 缺少完整请求指纹");
            return Assert.IsType<string>(proof.GetString());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateVersion_WP0409_http_acknowledgements_history_and_hidden_children()
    {
        await using var h = await Seed();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped(_ => server.Context(new TenantContext { CurrentTenantId = h.Tenant }));
        services.AddDataProtection().PersistKeysToDbContext<CP6Context>().SetApplicationName("CP6");
        await using var provider = services.BuildServiceProvider();
        var fixture = await PrepareEstimateSheetPrices(h, provider.GetRequiredService<IDataProtectionProvider>(), materialCount: 1);
        var (draft, run) = await SealSource(fixture);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ASPNETCORE_URLS"] = OwnedHttpPort.Url(55475) });
        var auth = await Login(host, h);
        var root = $"/api/main/v2/estimates/{draft.EstimateId:D}";
        var preview = await Post("/seal-preview", new { expectedDraftRevision = draft.DraftRevision, run = run.Reference,
            purposeNote = "仅供参考" });
        var disclosure = preview.GetProperty("disclosure").GetProperty("digest").GetString();
        var confirmations = preview.GetProperty("requiredAssumptionAcknowledgements");
        Assert.Equal(1, confirmations.GetArrayLength());
        object Input(object assumptions, string? digest, string reason = "记录估算依据") => new { expectedDraftRevision = draft.DraftRevision,
            plan = preview.GetProperty("plan"), acknowledgedAssumptions = assumptions,
            acknowledgedDisclosureDigest = digest, reason };
        var seal = Input(confirmations, disclosure);
        await Post("/versions", Input(Array.Empty<object>(), disclosure), Guid.NewGuid(), draft.ETag, 422);
        await Post("/versions", Input(confirmations, new string('0',64)), Guid.NewGuid(), draft.ETag, 422);
        await Post("/versions", seal, Guid.NewGuid(), $"\"EST-DRAFT:{Guid.NewGuid():D}:{draft.DraftRevision}\"", 412);
        var key = Guid.NewGuid();
        var created = await Post("/versions", seal, key, draft.ETag);
        Assert.Equal("APPLIED", created.GetProperty("outcome").GetString());
        var version = created.GetProperty("version");
        Assert.Equal(1, version.GetProperty("versionNo").GetInt32());
        await Post("/versions", Input(confirmations, disclosure, "同键不同正文"), key, draft.ETag, 409);
        Assert.Equal(created.GetRawText(), (await Post("/versions", seal, key, draft.ETag)).GetRawText());
        var repeated = await Post("/versions", seal, Guid.NewGuid(), draft.ETag);
        Assert.Equal("NO_CHANGE", repeated.GetProperty("outcome").GetString());
        Assert.Equal(version.GetRawText(), repeated.GetProperty("version").GetRawText());
        var command = $"/api/main/v2/estimates/commands/{key.ToString("D").ToUpperInvariant()}";
        var path = root + "/versions/1";
        Assert.Equal(created.GetRawText(), (await Read(command)).GetRawText());
        var read = await Read(path);
        var content = read.GetProperty("version");
        Assert.False(content.GetProperty("result").GetProperty("isApprovedPrice").GetBoolean());
        Assert.Equal("OWNER_REQUIRED", content.GetProperty("result").GetProperty("quoteReadiness").GetString());
        var withdraw = new { version, expectedControlRevision = 1, action = "WITHDRAW", reason = "停止新采用" };
        await Post("/versions/1/control", withdraw, Guid.NewGuid(), $"\"EST-CONTROL:{Guid.NewGuid():D}:1:1\"", 412);
        await Post("/versions/1/control", withdraw, Guid.NewGuid(), $"\"EST-CONTROL:{draft.EstimateId:D}:1:1\"");
        var historical = await Read(path);
        Assert.Equal("WITHDRAWN", historical.GetProperty("control").GetProperty("state").GetString());
        Assert.Equal(content.GetRawText(), historical.GetProperty("version").GetRawText());
        var missing = await Hidden(root + "/versions/999");
        Assert.Equal(missing, await Hidden($"/api/main/v2/estimates/commands/{Guid.NewGuid():D}"));
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = EstimateSheetPriceOwnerV2.Resource, ScopeType = 4 });
        await h.Db.SaveChangesAsync();
        Assert.Equal(missing, await Hidden(path));
        Assert.Equal(missing, await Hidden(command));
        using var replay = OperationsRequest(auth, HttpMethod.Post, root + "/versions", seal);
        replay.Headers.Add("Idempotency-Key", key.ToString("D"));
        replay.Headers.TryAddWithoutValidation("If-Match", draft.ETag);
        using var hidden = await host.Send(replay);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(missing, await hidden.Content.ReadAsByteArrayAsync());

        async Task<JsonElement> Post(string tail, object input, Guid? intent = null, string? tag = null, int status = 200)
        {
            using var request = OperationsRequest(auth, HttpMethod.Post, root + tail, input);
            if (intent != null) request.Headers.Add("Idempotency-Key", intent.Value.ToString("D"));
            if (tag != null) request.Headers.TryAddWithoutValidation("If-Match", tag);
            using var response = await host.Send(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.True((int)response.StatusCode == status, $"{tail} 预期 {status}，实际 {(int)response.StatusCode}，{ReadErrorCode(bytes)}");
            if (status == 409) Assert.Equal("KEY_REUSED_WITH_DIFFERENT_INTENT",JsonDocument.Parse(bytes).RootElement.GetProperty("message").GetString());
            return status == 200 ? JsonDocument.Parse(bytes).RootElement.GetProperty("data").Clone() : default;
        }
        async Task<JsonElement> Read(string uri)
        {
            using var request = OperationsRequest(auth, HttpMethod.Get, uri);
            using var response = await host.Send(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync()).RootElement.GetProperty("data").Clone();
        }
        async Task<byte[]> Hidden(string uri)
        {
            using var request = OperationsRequest(auth, HttpMethod.Get, uri);
            using var response = await host.Send(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }
    }
}
