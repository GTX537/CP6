using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Entity.DomainModels.Fin;
using CP6.Entity.DomainModels.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1139_legacy_closed_rate_body_and_list_keep_original_contract()
    {
        await using var h = await Seed();
        await GrantNativeCostCollect(h);
        await GrantLegacyAuthorityAction(h, "fin-cost", "view");
        var ledger = Guid.NewGuid();
        var rateId = Guid.Parse("e3a9685e-e859-485b-ad75-b9aab98b9871");
        var centerVersion = Guid.Parse("369c0162-f098-4415-8038-240d129d2726");
        var center = new CostCenter { Id = Guid.Parse("891f26a0-510d-40fc-aa3e-826efdbee46b"), Code = "SIM39-OLD",
            Name = "隔离模拟旧中心", Type = CostCenterType.Process };
        var workCenter = new WorkCenter { Id = Guid.Parse("a910573e-fc5f-4611-88d5-080c85d06846"), WgCd = "SIM39OLD",
            WgName = "隔离模拟旧工作中心", Creator = "price-owner" };
        var step = new ProductProcess { Id = Guid.Parse("c968bcae-869b-4d5f-853c-495d2ab80e48"),
            ProductCd = "SIM-WP1139-OLD", ProcessCd = "PRINT", TaskCd = "01", WgCd = workCenter.WgCd };
        h.Db.CostCenters.Add(center);
        h.Db.WorkCenters.Add(workCenter);
        h.Db.ProductMasters.Add(new() { ProductCd = step.ProductCd, ItemCd = step.ProductCd, Creator = "price-owner" });
        h.Db.ProductProcesses.Add(step);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var policy = Guid.NewGuid();
        var basis = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({h.Tenant},{ledger},'wp1139-legacy-simulated','REAL','SIM-OLD','SIM-BOOK','CNY','2026-05-01');
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({h.Tenant},{ledger},{h.User});
            INSERT INTO cp6_fin_mfg_v1.center_versions(tenant_id,ledger_id,root_id,version_id,version,code,name,valid_from,approval_id)
            VALUES ({h.Tenant},{ledger},{center.Id},{centerVersion},1,{center.Code},{center.Name},'2026-06-01',{Guid.NewGuid()});
            INSERT INTO cp6_fin_mfg_v1.policies(tenant_id,ledger_id,version_id,approval_id,currency,currency_scale,rounding,
                rate_date_basis,valuation,variance,valid_from)
            VALUES ({h.Tenant},{ledger},{policy},{Guid.NewGuid()},'CNY',2,'HALF_UP','APPROVED_ACCOUNTING_DATE',
                'STANDARD_OUTPUT_WITH_VARIANCE','VAR_TO_EXPENSE','2026-06-01');
            INSERT INTO cp6_fin_mfg_v1.rate_bases(tenant_id,ledger_id,id,policy_version_id,approval_id,work_center_id,operation_id,valid_from)
            VALUES ({h.Tenant},{ledger},{basis},{policy},{Guid.NewGuid()},{workCenter.Id},{step.Id},'2026-06-01');
            INSERT INTO cp6_fin_mfg_v1.rate_heads(tenant_id,ledger_id,work_center_id,operation_id)
            VALUES ({h.Tenant},{ledger},{workCenter.Id},{step.Id});
            INSERT INTO cp6_fin_mfg_v1.rate_versions(tenant_id,ledger_id,id,work_center_id,operation_id,center_id,center_version_id,
                policy_version_id,basis_id,labor_rate,overhead_rate,valid_from,maker)
            VALUES ({h.Tenant},{ledger},{rateId},{workCenter.Id},{step.Id},{center.Id},{centerVersion},
                {policy},{basis},1.125,3.25,'2026-06-01',{h.User});
            """);
        var environment = new Dictionary<string, string>(IamUserAssignmentsPostgreSqlTests.IdentityEnvironment(h.Tenant))
        {
            ["FinanceCosting__EnvironmentId"] = "wp1139-legacy-simulated",
        };
        var range = Environment.GetEnvironmentVariable("CP6_TEST_OWNED_HTTP_PORTS");
        if (range != null)
            environment["ASPNETCORE_URLS"] = "http://127.0.0.1:" + range.Split('-')[0];
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, environment);
        var cookies = await Login(host, h);
        using var request = OperationsRequest(cookies, HttpMethod.Post, "/api/fin/cost/owner-v1/rates", new
        {
            commandId = Guid.Parse("471c3d23-3924-4b12-9ec9-1a7156a1287c"), previousRateId = (Guid?)null,
            currency = "CNY", draft = new { workCenterId = Guid.Parse("803974c5-2c09-4dc5-bbae-2dd779f2d76e") },
        });
        using var response = await host.Send(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = Assert.IsType<JsonObject>(JsonNode.Parse(await response.Content.ReadAsStringAsync()));
        Assert.IsType<JsonObject>(body["errors"]);
        // ASP.NET 每个请求生成自己的 traceId。其余 HTTP 问题正文逐字节对照。
        body.Remove("traceId");
        var proof = Environment.GetEnvironmentVariable("CP6_WP1139_LEGACY_RATE_PROOF");
        if (proof != null)
            await File.WriteAllTextAsync(proof, body.ToJsonString());

        using var options = await host.Send(OperationsRequest(cookies, HttpMethod.Get,
            "/api/fin/cost/v1/options?legalEntityKey=SIM-OLD&ledgerKey=SIM-BOOK"));
        Assert.Equal(HttpStatusCode.OK, options.StatusCode);
        using var scope = JsonDocument.Parse(await options.Content.ReadAsByteArrayAsync());
        var context = scope.RootElement.GetProperty("contextToken").GetGuid().ToString("D");
        using var list = OperationsRequest(cookies, HttpMethod.Get,
            "/api/fin/cost/owner-v1/rate-maintenance?search=SIM39OLD&businessDate=2026-05-01");
        list.Headers.Add("X-Finance-Context", context);
        using var listed = await host.Send(list);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var raw = await listed.Content.ReadAsByteArrayAsync();
        using var json = JsonDocument.Parse(raw);
        var row = Assert.Single(json.RootElement.GetProperty("versions").EnumerateArray());
        Assert.Equal(rateId, row.GetProperty("rateId").GetGuid());
        Assert.Equal("1.12500000", row.GetProperty("laborRate").GetString());
        Assert.False(row.TryGetProperty("managed", out _));
        Assert.False(row.TryGetProperty("basisId", out _));
        if (proof != null)
            await File.WriteAllBytesAsync(proof + ".maintenance.json", raw);
    }
}
