using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Replenish;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Replenish.ReplenishPlanningValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task StockProfile_review_rejects_an_unknown_authentication_gate_trigger_before_effects()
    {
        await using var h = await Seed();
        var fixture = await RepExecutionSetup(h);
        var issued = await IssueExecution(fixture);
        var orderId = Guid.Parse(issued.Ref.Id);
        var command = Exec(issued);
        // 用无副作用的临时触发器验证写者登记。目录变更先提交，主命令从另一个事务重新读取。
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER wp1002_auth_gate_probe BEFORE UPDATE ON cp6_platform_admin_guard_v1.root
            FOR EACH ROW EXECUTE FUNCTION pg_catalog.suppress_redundant_updates_trigger()
            """);
        try
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => fixture.Owner.ExecutionAsync(orderId, "complete", command));
            Assert.Equal(422, error.Status);
            Assert.Equal("LOCK_PLAN_UNPROVEN", error.Message);
            Assert.Null(fixture.Owner.LastStockLockReceipt);
            Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_stock_move_v1.decisions WHERE tenant_id={h.Tenant}
                """).SingleAsync());
        }
        finally
        {
            await h.Db.Database.ExecuteSqlRawAsync("DROP TRIGGER wp1002_auth_gate_probe ON cp6_platform_admin_guard_v1.root");
        }
        Assert.Equal("MOVED", (await fixture.Owner.ExecutionAsync(orderId, "complete", command)).Lifecycle);
        Assert.NotNull(fixture.Owner.LastStockLockReceipt);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockProfile_review_visible_dispatch_key_conflicts_and_hidden_key_matches_missing()
    {
        await using var h = await Seed();
        var fixture = await RepExecutionSetup(h);
        var order = await RegisterExecution(fixture);
        var orderId = Guid.Parse(order.Ref.Id);
        var approved = await fixture.Reviewer.ExecutionAsync(orderId, "approve", Exec(order));
        var dispatch = Exec(approved);
        var issued = await fixture.Owner.ExecutionAsync(orderId, "dispatch", dispatch);
        var key = dispatch.Command.CommandKey;
        var saved = await fixture.Owner.OperationAsync(key);
        Assert.Equal("COMMITTED", saved.State);
        Assert.Equal(Hash(issued), Hash(Assert.IsType<RepOrderV1>(saved.Result)));

        var incoming = Exec(issued);
        var complete = incoming with { Command = incoming.Command with { CommandKey = key } };
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => fixture.Owner.ExecutionAsync(orderId, "complete", complete));
        Assert.Equal(409, conflict.Status);
        Assert.Equal("REP_COMMAND_CONFLICT", conflict.Message);

        var settings = await DocumentHostSettings(new());
        settings["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString();
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings);
        var session = await Login(host, h);
        var route = $"/api/wms/replenish/v1/orders/{orderId}/complete";
        async Task<byte[]> Complete(RepExecutionCommandV1 input, HttpStatusCode expected)
        {
            using var response = await host.Send(OperationsRequest(session, HttpMethod.Post, route, input));
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }

        var body = await Complete(complete, HttpStatusCode.Conflict);
        Assert.Equal(Encoding.UTF8.GetBytes("""{"code":409,"message":"REP_COMMAND_CONFLICT"}"""), body);
        var scopes = await h.Db.WmsRoleScopes.AsNoTracking().Where(r => r.RoleId == 72).ToArrayAsync();
        Assert.NotEmpty(scopes);
        await h.Db.WmsRoleScopes.Where(r => r.RoleId == 72).ExecuteDeleteAsync();
        var missingRoute = $"/api/wms/replenish/v1/orders/{orderId}/stock-operations/{Guid.NewGuid():D}";
        using var missing = await host.Send(OperationsRequest(session, HttpMethod.Get, missingRoute));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await missing.Content.ReadAsByteArrayAsync(), await Complete(complete, HttpStatusCode.NotFound));
        h.Db.WmsRoleScopes.AddRange(scopes);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(body, await Complete(complete, HttpStatusCode.Conflict));
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_stock_move_v1.decisions WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        Assert.Equal(Hash(saved), Hash(await fixture.Owner.OperationAsync(key)));
    }

    [CurrentPermissionPostgresFact]
    public async Task RmaPhysical_review_unregistered_queries_keep_the_wrong_application_HTTP_response()
    {
        await using var h = await Seed();
        var fixture = await PhysicalReturnSetup(h, originalRoot: true);
        var owner = fixture.Owner;
        var originalApp = fixture.Approval.Application;
        var context = await owner.ContextAsync();
        var source = (await owner.SourcesAsync(FormalSearch(context))).Items[0];
        var other = await owner.CreateAsync(Guid.NewGuid(), FormalCreate(context, source, originalApp.CustomerRef));
        Assert.NotEqual(originalApp.ApplicationId, other.ApplicationId);
        Assert.Equal(other.ApplicationId, (await owner.ReadAsync(other.ApplicationId)).ApplicationId);
        var key = Guid.NewGuid();
        var receiptContext = await owner.PhysicalReturnContextAsync(originalApp.ApplicationId);
        var work = await owner.RegisterPhysicalReturnAsync(originalApp.ApplicationId, key, PhysicalInput(receiptContext));
        var original = await owner.QueryPhysicalCommandAsync(new(originalApp.ApplicationId, key));
        Assert.Equal(work.Work.WorkId, original.Value!.Work.WorkId);

        var coordinates = Assert.Single(FormalCoordinates(h).WarehouseSites);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, new Dictionary<string, string>
        {
            ["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString(),
            ["QualitySpecification__EvidenceMode"] = "DEMO",
            ["RmaApplication__WarehouseSites__0__TenantId"] = h.Tenant.ToString(),
            ["RmaApplication__WarehouseSites__0__WarehouseId"] = coordinates.WarehouseId.ToString(),
            ["RmaApplication__WarehouseSites__0__SiteId"] = coordinates.SiteId.ToString()
        });
        var session = await DocumentReviewerLogin(host, h, h.User);
        async Task<byte[]> Query(Guid command, HttpStatusCode expected)
        {
            using var request = FormalRequest(session, HttpMethod.Post, "api/wms/rma/v1/physical/commands/query",
                new RmaPhysicalCommandQueryV1(other.ApplicationId, command));
            request.Headers.Remove("X-Correlation-Id");
            request.Headers.Add("X-Correlation-Id", "WP10-02-COORD-VERIFY");
            using var response = await host.Send(request);
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }

        var body = await Query(key, HttpStatusCode.Forbidden);
        using var problem = JsonDocument.Parse(body);
        Assert.Equal("OBJECT_FORBIDDEN", problem.RootElement.GetProperty("code").GetString());
        // 总控在已核实的主线树以相同关联号运行该请求，原始正文的摘要固定。
        Assert.Equal("2f06588e675b00306ad834ba92c10345b8be4e90824cab0a27302c8d0d894ee7",
            Convert.ToHexStringLower(SHA256.HashData(body)));
        using var missing = JsonDocument.Parse(await Query(Guid.NewGuid(), HttpStatusCode.OK));
        Assert.Equal("NOT_OBSERVED", missing.RootElement.GetProperty("status").GetString());
    }
}
