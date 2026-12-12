using System.Net;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public Task EstimateCalc2_R1_approved_fin_zero_retains_exact_policy_and_basis() =>
        ExerciseManufacturingRatePublication((h, host, ledger, policy, basis, rate) =>
            CheckFinZero(h, host, ledger, policy, basis, rate, ZeroCase.Approved));

    [CurrentPermissionPostgresFact]
    public Task EstimateCalc2_R1_withdrawn_fin_basis_rejects_new_binding_and_saved_zero_run() =>
        ExerciseManufacturingRatePublication((h, host, ledger, policy, basis, rate) =>
            CheckFinZero(h, host, ledger, policy, basis, rate, ZeroCase.WithdrawnBasis));

    [CurrentPermissionPostgresFact]
    public Task EstimateCalc2_R1_committed_policy_withdrawal_wins_before_calculation_decision() =>
        ExerciseManufacturingRatePublication((h, host, ledger, policy, basis, rate) =>
            CheckFinZero(h, host, ledger, policy, basis, rate, ZeroCase.ConcurrentPolicyWithdrawal));

    private enum ZeroCase { Approved, WithdrawnBasis, ConcurrentPolicyWithdrawal }

    private async Task CheckFinZero(Harness h, AuthenticationApiProcess host, Guid ledger, Guid policy, Guid basis,
        Guid rate, ZeroCase scenario)
    {
        await ProvisionWorkspace(h, primaryLegal: "SIM-LE");
        await EngineeringAction(h, SheetPricePreflightV1.Resource, "query");
        foreach (var action in new[] { "query", "add", "edit" })
            await EngineeringAction(h, EstimateSheetPriceOwnerV2.Resource, action);
        await GrantUomProfile(h);
        await GrantCurrencyPolicy(h);
        var output = (await MakeUnit(Units(h), BaseUnit("CASE", "COUNT", 4))).Reference;
        var hours = (await MakeUnit(Units(h), BaseUnit("PERSON_HOUR", "TIME", 6))).Reference;
        var currency = (await MakeCurrency(Currencies(h), CurrencyInput("CNY") with { MinorDigits = 2 })).Reference;
        var auth = await Login(host, h);
        const string estimates = "/api/main/v2/estimates";
        var body = EmptyDraft(new(2026, 7, 1)) with
        {
            ProductType = "SERVICE", MaterialDisposition = "NONE_CONFIRMED",
            NoMaterialReason = "隔离模拟服务无材料", Quantities = ["1", "4"]
        };
        var created = await Read(HttpMethod.Post, estimates, new EstimateDraftCreateV2("SIM-LE", "BPA", body), write: true);
        var id = created.GetProperty("data").GetProperty("estimateId").GetGuid();
        var path = $"{estimates}/{id:D}";
        var currencyBinding = await Bind(new("CURRENCY", currency.Id, currency.Version, null, null, null));
        var outputBinding = await Bind(new("UOM", output.Id, output.Version, null, null, null));
        var hourBinding = await Bind(new("UOM", hours.Id, hours.Version, null, null, null));
        body = body with { Currency = currencyBinding, OutputUnit = outputBinding };
        await Save();
        var roles = new EstimateDraftDependenciesV2(currencyBinding, hourBinding, outputBinding, null, null, null);
        var rateLookup = new EstimateSourceQueryV2("RATE", rate, "4", null, null, roles);
        var rateBinding = await Bind(rateLookup);
        body = body with
        {
            CostLines = [new(Guid.NewGuid(), "SIM-R1-FIN", "OTHER", "隔离模拟批准零人工费率", null, null,
                "PER_OUTPUT", "1.5", "模拟每件人工小时", hourBinding, null, rateBinding, null)]
        };
        await Save();
        var head = (await Read(HttpMethod.Get, $"{path}/edit")).GetProperty("calculation");
        var model = head.GetProperty("model");
        var command = new EstimateCalculateV2(head.GetProperty("draftRevision").GetInt64(),
            head.GetProperty("inputDigest").GetString()!, model.GetProperty("formulaVersion").GetString()!,
            model.GetProperty("formulaDigest").GetString()!, "复核 WP1139 批准零费率");
        var tag = head.GetProperty("eTag").GetString()!;
        var key = Guid.NewGuid();

        if (scenario == ZeroCase.Approved)
        {
            var result = (await Read(HttpMethod.Post, $"{path}/calculations", command, write: true, etag: tag, key: key)).GetProperty("data");
            var tiers = result.GetProperty("result").GetProperty("tiers").EnumerateArray().ToArray();
            Assert.Equal(new[] { "1", "4" }, tiers.Select(tier => tier.GetProperty("quantity").GetString()));
            Assert.All(tiers, tier =>
            {
                var line = Assert.Single(tier.GetProperty("lines").EnumerateArray());
                Assert.Equal("0", line.GetProperty("rateAmount").GetString());
                Assert.Equal("0", line.GetProperty("cost").GetString());
                Assert.Equal(rateBinding.BindingId, line.GetProperty("rateBinding").GetProperty("bindingId").GetGuid());
            });
            var binding = Assert.Single(result.GetProperty("bindings").EnumerateArray(), x => x.GetProperty("kind").GetString() == "RATE");
            var evidence = binding.GetProperty("value").GetProperty("zeroRateApproval");
            var policyApproval = await h.Db.Database.SqlQuery<Guid>($"""
                SELECT approval_id AS "Value" FROM cp6_fin_mfg_v1.policies
                WHERE (tenant_id,ledger_id,version_id)=({h.Tenant},{ledger},{policy})
                """).SingleAsync();
            var basisApproval = await h.Db.Database.SqlQuery<Guid>($"""
                SELECT approval_id AS "Value" FROM cp6_fin_mfg_v1.rate_bases
                WHERE (tenant_id,ledger_id,id)=({h.Tenant},{ledger},{basis})
                """).SingleAsync();
            AssertEvidence(evidence.GetProperty("policy"), policyApproval, policy, "ZERO_RATE_POLICY");
            AssertEvidence(evidence.GetProperty("basis"), basisApproval, basis, "ZERO_RATE_BASIS");
            Assert.Equal(1, await CountCalcRuns(h.Db, h.Tenant, id));
            return;
        }

        if (scenario == ZeroCase.WithdrawnBasis)
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_fin_mfg_v1.rate_bases SET enabled=false
                WHERE (tenant_id,ledger_id,id)=({h.Tenant},{ledger},{basis})
                """);
            await AssertStale(await Send(HttpMethod.Post, $"{path}/lookups", rateLookup));
            await AssertStale(await Send(HttpMethod.Post, $"{path}/calculations", command, write: true, etag: tag, key: key));
        }
        else
        {
            await using var revoker = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await using var transaction = await revoker.Database.BeginTransactionAsync();
            await revoker.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_fin_mfg_v1.policies SET enabled=false
                WHERE (tenant_id,ledger_id,version_id)=({h.Tenant},{ledger},{policy})
                """);
            var pid = ((NpgsqlConnection)revoker.Database.GetDbConnection()).ProcessID;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var pending = Send(HttpMethod.Post, $"{path}/calculations", command, write: true, etag: tag, key: key, ct: timeout.Token);
            while (!await h.Db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM pg_catalog.pg_stat_activity
                  WHERE {pid}=ANY(pg_catalog.pg_blocking_pids(pid))) AS "Value"
                """).SingleAsync(timeout.Token))
                await Task.Delay(25, timeout.Token);
            Assert.False(pending.IsCompleted);
            Assert.Equal(0, await CountCalcRuns(h.Db, h.Tenant, id));
            await transaction.CommitAsync(timeout.Token);
            await AssertStale(await pending);
        }

        Assert.Equal(0, await CountCalcRuns(h.Db, h.Tenant, id));
        using var absent = await Send(HttpMethod.Get, $"{estimates}/commands/{key:D}");
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        var original = (await Read(HttpMethod.Get, $"{path}/edit")).GetProperty("data");
        Assert.Contains(original.GetProperty("bindings").EnumerateArray(),
            x => x.GetProperty("reference").GetProperty("bindingId").GetGuid() == rateBinding.BindingId);

        static void AssertEvidence(JsonElement evidence, Guid approvalId, Guid originalVersion, string purpose)
        {
            Assert.Equal("Main.Fin.ManufacturingRate.v1", evidence.GetProperty("owner").GetString());
            Assert.Equal(approvalId, Guid.Parse(evidence.GetProperty("id").GetString()!));
            Assert.Equal(originalVersion, Guid.Parse(evidence.GetProperty("version").GetString()!));
            Assert.Matches("^[0-9a-f]{64}$", evidence.GetProperty("digest").GetString()!);
            Assert.Equal(purpose, evidence.GetProperty("purpose").GetString());
        }

        static async Task AssertStale(HttpResponseMessage response)
        {
            using (response)
            {
                var content = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode == HttpStatusCode.PreconditionFailed, $"{(int)response.StatusCode} {content}");
                Assert.Contains("EST_SOURCE_STALE", content);
            }
        }

        async Task Save() => await Read(HttpMethod.Put, $"{path}/draft", body, write: true, etag: await CurrentTag());

        async Task<string> CurrentTag() =>
            (await Read(HttpMethod.Get, $"{path}/edit")).GetProperty("calculation").GetProperty("eTag").GetString()!;

        async Task<EstimatePriceBindingRefV2> Bind(EstimateSourceQueryV2 query)
        {
            var lookup = (await Read(HttpMethod.Post, $"{path}/lookups", query)).GetProperty("data");
            var candidate = lookup.GetProperty("candidate").GetProperty("candidateId").GetGuid();
            await Read(HttpMethod.Post, $"{path}/bindings",
                new EstimateSourceSelectionV2(lookup.GetProperty("context").GetString()!, candidate, null), write: true, etag: await CurrentTag());
            var bindings = (await Read(HttpMethod.Get, $"{path}/edit")).GetProperty("data").GetProperty("bindings").EnumerateArray().ToArray();
            var reference = bindings[^1].GetProperty("reference");
            return new(reference.GetProperty("bindingId").GetGuid(), reference.GetProperty("digest").GetString()!);
        }

        async Task<JsonElement> Read(HttpMethod method, string uri, object? data = null, bool write = false,
            string? etag = null, Guid? key = null)
        {
            using var response = await Send(method, uri, data, write, etag, key);
            var content = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) Assert.Fail($"{uri}: {(int)response.StatusCode} {content}");
            using var json = JsonDocument.Parse(content);
            return json.RootElement.Clone();
        }

        async Task<HttpResponseMessage> Send(HttpMethod method, string uri, object? data = null, bool write = false,
            string? etag = null, Guid? key = null, CancellationToken ct = default)
        {
            using var request = OperationsRequest(auth, method, uri, data);
            if (write) request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString("D"));
            if (etag is not null) request.Headers.TryAddWithoutValidation("If-Match", etag);
            return await host.Send(request, ct);
        }
    }
}
