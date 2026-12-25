using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<byte[]> IpqcDenial(ControllerBase api, Func<Task<IActionResult>> invoke, int status)
    {
        var mvc = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var completed = new ActionExecutedContext(mvc, [], api);
        await new OrderOwnerResultAttribute().OnActionExecutionAsync(new ActionExecutingContext(mvc, [],
            new Dictionary<string, object?>(), api), async () =>
        {
            try { completed.Result = await invoke(); }
            catch (Exception e) { completed.Exception = e; }
            return completed;
        });
        Assert.Equal("no-store", mvc.HttpContext.Response.Headers.CacheControl.ToString());
        var result = Assert.IsType<ObjectResult>(completed.Result);
        Assert.Equal(status, result.StatusCode);
        return JsonSerializer.SerializeToUtf8Bytes(result.Value, JsonSerializerOptions.Web);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0905_read_gate_missing_scope_action_revision_and_source_same_body()
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        await using var h = await SeedForDatabase(database);
        var f = await PrepareExecution(h);
        var start = await SendExecution(f, 0, "START");
        await ApplyExecution(f, start);
        await ApplyExecution(f, await SendExecution(f, 0, "REPORT", "100"));
        var key = new IpqcSourceKeyV1(f.Root, "EXEC", start.Fact.Id, "2");
        var api = new QualityInspectionController(null!);
        IpqcOwnerV1 Owner(Harness session) => new(session.Db, ExecutionAuthority(session), ScopeFence(session), new("DEMO"),
            f.Other(session), Policies(session, new ContentStore()), new IpqcParticipantV1(session.Db));
        var owner = Owner(h);
        Task<byte[]> Missing(IpqcOwnerV1 reader, IpqcSourceKeyV1 source) => IpqcDenial(api,
            () => api.ResolveIpqc(reader, new(Guid.NewGuid(), source), default), 404);
        foreach (var action in new[] { "query", "ipqc.resolve", "ipqc.bind" })
            await EngineeringAction(h, OperationsOwnerV1.Quality, action);
        var absent = await Missing(owner, key with { RootId = Guid.NewGuid() });
        Assert.Equal(absent, await Missing(owner, key with { Revision = "99" }));
        Assert.Equal(absent, await Missing(owner, key with { SourceId = Guid.NewGuid() }));
        Assert.Equal(absent, await IpqcDenial(api, () => api.IpqcTask(f.Root, Guid.NewGuid(), "2", owner, default), 404));
        Assert.Equal(absent, await IpqcDenial(api, () => api.IpqcOriginal(f.Root, Guid.NewGuid(), owner, default), 404));
        Assert.Equal(absent, await IpqcDenial(api, () => api.IpqcResolution(f.Root, Guid.NewGuid(), owner, default), 404));
        var missingMapping = await IpqcDenial(api, () => api.ResolveIpqc(owner, new(Guid.NewGuid(), key), default), 409);
        Assert.Equal("MAPPING_NOT_CONFIGURED", JsonDocument.Parse(missingMapping).RootElement.GetProperty("message").GetString());
        f.Source.Visible = false;
        Assert.Equal(absent, await Missing(owner, key));
        f.Source.Visible = true;
        await PolicyReadScope(h, OperationsOwnerV1.Quality, 4);
        Assert.Equal(absent, await Missing(owner, key));
        await PolicyReadScope(h, OperationsOwnerV1.Quality, 5);
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == OperationsOwnerV1.Quality);
        await h.Db.Sys_RoleActions.Where(r => r.MenuId == menu.MenuId && r.RoleId == 72 && r.ActionCode == "ipqc.resolve")
            .ExecuteDeleteAsync();
        Assert.Equal(absent, await Missing(owner, key));
        await EngineeringAction(h, OperationsOwnerV1.Quality, "ipqc.resolve");
        await h.Db.Sys_Menus.Where(m => m.MenuId == menu.MenuId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false));
        Assert.Equal(absent, await Missing(owner, key));
        await using var foreign = await SeedForDatabase(database);
        foreach (var resource in new[] { OperationsOwnerV1.Mes, OperationsOwnerV1.Production, OperationsOwnerV1.Quality })
            await EngineeringAction(foreign, resource, "query");
        await EngineeringAction(foreign, OperationsOwnerV1.Quality, "ipqc.resolve");
        Assert.Equal(absent, await Missing(Owner(foreign), key));
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_ipqc_v1.commands WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }
}
