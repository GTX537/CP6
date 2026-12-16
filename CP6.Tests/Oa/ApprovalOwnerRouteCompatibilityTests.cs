using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp1212_legacy_closed_decision_rejects_route_fields_before_lookup()
    {
        await using var harness = await Seed();
        await EngineeringAction(harness, "oa-form-catalog", "submit");
        var menuId = await harness.Db.Sys_Menus.Where(menu => menu.MenuKey == "oa-form-catalog")
            .Select(menu => menu.MenuId).SingleAsync();
        if (!await harness.Db.Sys_RoleMenus.AnyAsync(item => item.MenuId == menuId && item.RoleId == 72))
            harness.Db.Sys_RoleMenus.Add(new() { MenuId = menuId, RoleId = 72 });
        await harness.Db.SaveChangesAsync();
        await using var host = await AuthenticationApiProcess.Start(harness.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ScopeAuthorization__EnvironmentId"] = ScopeEnvironment.ToString("D") });
        var cookies = await Login(host, harness);
        const string path = "/api/oa/tasks/12a012a0-1122-3344-5566-778899aabbcc/decision";
        using var request = BoundRequest(cookies, path, new { decision = "approve", primaryWriter = "PERSISTENT" });
        var body = await request.Content!.ReadAsByteArrayAsync();
        using var response = await host.Send(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = JsonNode.Parse(await response.Content.ReadAsByteArrayAsync())!.AsObject();
        problem.Remove("traceId");
        using var legacy = BoundRequest(cookies, "/api/wf/approval/submit",
            new { bizType = "PLM_ITER_REVIEW", bizId = "original", formSnapshot = new { } });
        using var denied = await host.Send(legacy);
        Assert.Equal(HttpStatusCode.Gone, denied.StatusCode);
        var evidence = new { path, requestHash = Convert.ToHexString(SHA256.HashData(body)), status = (int)response.StatusCode,
            problem, retired = (int)denied.StatusCode };
        var root = Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!;
        await File.WriteAllBytesAsync(Path.Combine(root, "wp1212-closed.json"), JsonSerializer.SerializeToUtf8Bytes(evidence));
        Assert.False(await harness.Db.Wf_FlowInstances.AnyAsync());
    }
}
