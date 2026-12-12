using System.Net;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task EstimateCalc2_WP0408_saved_draft_has_one_explainable_run_and_exact_tiers()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var owner = fixture.Estimate;
        var body = EmptyDraft(fixture.SourceFixture.Day) with
        {
            ProductType = "SERVICE", MaterialDisposition = "NONE_CONFIRMED",
            NoMaterialReason = "隔离模拟：纯服务", Quantities = ["1", "3"]
        };
        var created = await owner.CreateFullDraftAsync(Guid.NewGuid(), new("PRICE-L", "BPA", body));
        var policy = fixture.Policies[0];
        var currency = await Bind("CURRENCY", policy.Currency);
        var unit = await Bind("UOM", policy.OutputUnit);
        body = body with { Currency = currency, OutputUnit = unit };
        var saved = await owner.SaveFullDraftAsync(created.EstimateId, Guid.NewGuid(), (await Draft()).ETag, body);
        var roles = new EstimateDraftDependenciesV2(currency, unit, unit, null, null, null);
        var charged = await owner.RecordDraftAssumptionAsync(created.EstimateId, Guid.NewGuid(), saved.ETag,
            new("RATE", "0.0000005", "隔离模拟费率", null, roles));
        var rate = (await Draft()).Bindings.Single(x => x.Kind == "RATE_ASSUMPTION").Reference;
        var zero = await owner.RecordDraftAssumptionAsync(created.EstimateId, Guid.NewGuid(), charged.ETag,
            new("RATE", "0", "隔离模拟无偿服务", "隔离模拟政策明确免收", roles));
        var zeroRate = (await Draft()).Bindings.Single(x => x.Kind == "RATE_ASSUMPTION" && x.Reference != rate).Reference;
        var firstLine = Guid.NewGuid();
        var secondLine = Guid.NewGuid();
        body = body with
        {
            CostLines =
            [
                new(firstLine, "服务", "OTHER", "逐件服务", null, null, "PER_OUTPUT", "1", "隔离模拟", unit, null, rate, null),
                new(secondLine, "免收", "OTHER", "免收服务", null, null, "PER_OUTPUT", "1", "隔离模拟", unit, null, zeroRate, null)
            ]
        };
        saved = await owner.SaveFullDraftAsync(created.EstimateId, Guid.NewGuid(), zero.ETag, body);
        var inputDigest = CommercialCanonicalV1.Digest("EST-DRAFT-2", new
        {
            body, bindings = new[] { currency, unit, rate, zeroRate }.OrderBy(x => x.BindingId).ToArray()
        });
        var formulaDigest = CommercialCanonicalV1.Digest("EST-FORMULA-2", new
        {
            version = "EST-CALC-2", inputSchema = "EST-GENERAL/2", profileRevision = "1", costScale = 6, usageScale = 12,
            rounding = "HALF_EVEN", amountRule = "QUANTITY_X_ROUNDED_PRICE", perLotRule = "ONCE_PER_QUANTITY_SCENARIO",
            dimensionalProfile = "PAPER_SHEET", fx = false
        });
        var input = new
        {
            expectedDraftRevision = saved.DraftRevision, expectedInputDigest = inputDigest,
            formulaVersion = "EST-CALC-2", expectedFormulaDigest = formulaDigest, reason = "隔离模拟"
        };
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ASPNETCORE_URLS"] = OwnedHttpPort.Url(55475) });
        var auth = await Login(host, h);
        var path = $"/api/main/v2/estimates/{created.EstimateId:D}/calculations";
        var intent = Guid.NewGuid();
        var run = await Calculate(intent);
        var runId = run.GetProperty("reference").GetProperty("runId").GetGuid();
        Assert.Equal(runId, (await Calculate(intent)).GetProperty("reference").GetProperty("runId").GetGuid());
        Assert.Equal(runId, (await Calculate(Guid.NewGuid())).GetProperty("reference").GetProperty("runId").GetGuid());
        var tiers = run.GetProperty("result").GetProperty("tiers").EnumerateArray().ToArray();
        Assert.Equal(new[] { "0", "0.000002" }, tiers.Select(x => x.GetProperty("totalCost").GetString()));
        Assert.All(tiers, tier =>
        {
            Assert.Equal(JsonValueKind.Null, tier.GetProperty("proposedAmount").ValueKind);
            Assert.Equal(JsonValueKind.Null, tier.GetProperty("suggestedPrice").ValueKind);
            Assert.Equal(JsonValueKind.Null, tier.GetProperty("proposedPrice").ValueKind);
            Assert.Equal(JsonValueKind.Null, tier.GetProperty("grossMarginPercent").ValueKind);
            Assert.Equal(new[] { firstLine, secondLine }, tier.GetProperty("lines").EnumerateArray()
                .Select(x => x.GetProperty("lineId").GetGuid()));
        });
        using var get = OperationsRequest(auth, HttpMethod.Get, $"{path}/{runId:D}");
        using var found = await host.Send(get);
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        using var recovered = await Get($"/api/main/v2/estimates/commands/{intent.ToString("D").ToUpperInvariant()}");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        using var absentRun = await Get($"{path}/{Guid.NewGuid():D}");
        using var absentRoot = await Get($"/api/main/v2/estimates/{Guid.NewGuid():D}/calculations/{runId:D}");
        using var absentKey = await Get($"/api/main/v2/estimates/commands/{Guid.NewGuid():D}");
        Assert.Equal(HttpStatusCode.NotFound, absentRun.StatusCode);
        var missing = await absentRun.Content.ReadAsByteArrayAsync();
        Assert.Equal(missing, await absentRoot.Content.ReadAsByteArrayAsync());
        Assert.Equal(missing, await absentKey.Content.ReadAsByteArrayAsync());
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = EstimateSheetPriceOwnerV2.Resource, ScopeType = 4 });
        await h.Db.SaveChangesAsync();
        using var hiddenRun = await Get($"{path}/{runId:D}");
        using var hiddenKey = await Get($"/api/main/v2/estimates/commands/{intent:D}");
        using var hiddenReplayRequest = OperationsRequest(auth, HttpMethod.Post, path, input);
        hiddenReplayRequest.Headers.Add("Idempotency-Key", intent.ToString("D"));
        hiddenReplayRequest.Headers.TryAddWithoutValidation("If-Match", saved.ETag);
        using var hiddenReplay = await host.Send(hiddenReplayRequest);
        foreach (var hidden in new[] { hiddenRun, hiddenKey, hiddenReplay })
        {
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            Assert.Equal(missing, await hidden.Content.ReadAsByteArrayAsync());
        }

        async Task<HttpResponseMessage> Get(string uri)
        {
            using var request = OperationsRequest(auth, HttpMethod.Get, uri);
            return await host.Send(request);
        }

        async Task<JsonElement> Calculate(Guid command)
        {
            using var request = OperationsRequest(auth, HttpMethod.Post, path, input);
            request.Headers.Add("Idempotency-Key", command.ToString("D"));
            request.Headers.TryAddWithoutValidation("If-Match", saved.ETag);
            using var response = await host.Send(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK,
                $"计算状态 {(int)response.StatusCode}，错误码 {ReadErrorCode(bytes)}");
            using var result = JsonDocument.Parse(bytes);
            return result.RootElement.GetProperty("data").Clone();
        }

        Task<EstimateFullDraftV2> Draft() => owner.ReadFullDraftAsync(created.EstimateId, null);

        async Task<EstimatePriceBindingRefV2> Bind(string kind, EstimatePriceSourceRefV2 source)
        {
            var read = await owner.LookupDraftSourceAsync(created.EstimateId,
                new(kind, Guid.Parse(source.Id), source.Version, null, null, null));
            await owner.BindDraftSourceAsync(created.EstimateId, Guid.NewGuid(), (await Draft()).ETag,
                new(read.Context, read.Candidate.CandidateId, null));
            return (await Draft()).Bindings.Single(x => x.Kind == kind).Reference;
        }
    }

    private static string ReadErrorCode(byte[] body)
    {
        if (body.Length == 0) return "无正文";
        using var response = JsonDocument.Parse(body);
        var root = response.RootElement;
        return root.TryGetProperty("errorCode", out var code) || root.TryGetProperty("code", out code)
            ? code.ToString() : "无错误码";
    }
}
