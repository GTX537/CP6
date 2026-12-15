using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Platform;

[Collection("TenantManagementPostgres")]
public sealed class ReusedAuthenticationApiTests(TenantManagementPostgresFixture server, AuthenticationApiClassFixture api)
    : IClassFixture<AuthenticationApiClassFixture>
{
    [CurrentPermissionPostgresFact]
    public async Task Logout_blacklist_survives_client_disposal_without_affecting_the_next_login()
    {
        var a = await Seed();
        var b = await Seed();
        int pid;
        int[] backends;
        Dictionary<string, string> old;
        await using (var first = await api.OpenClientAsync())
        {
            pid = first.ProcessId;
            old = await Login(first, a);
            await Read(first, old, a);
            using var logout = new HttpRequestMessage(HttpMethod.Post, "api/auth/logout");
            Attach(logout, old);
            using var result = await first.Send(logout);
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            backends = await api.BackendIdsAsync();
            Assert.InRange(backends.Length, 1, OwnedChildPool.Capacity);
        }

        await using var next = await api.OpenClientAsync();
        Assert.Equal(pid, next.ProcessId);
        using var anonymous = await next.Send(new HttpRequestMessage(HttpMethod.Get, "api/auth/profile"));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var revoked = await next.Profile(old["cp6_at"]);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        await Read(next, await Login(next, b), b);
        await Read(next, await Login(next, a), a);
        Assert.NotEmpty(backends.Intersect(await api.BackendIdsAsync()));
    }

    [CurrentPermissionPostgresFact]
    public async Task Concurrent_same_name_sessions_are_distinct_and_revocation_is_current_across_clients()
    {
        var a = await Seed();
        var b = await Seed();
        await using var first = await api.OpenClientAsync();
        await using var second = await api.OpenClientAsync();
        Assert.NotSame(first, second);
        Assert.Equal(first.ProcessId, second.ProcessId);
        var sessions = await Task.WhenAll(Login(first, a), Login(second, b));
        foreach (var key in new[] { "cp6_at", "cp6_rt", "cp6_csrf" })
            Assert.False(string.Equals(sessions[0][key], sessions[1][key], StringComparison.Ordinal));
        await Task.WhenAll(Read(first, sessions[0], a), Read(second, sessions[1], b));

        await using var db = server.Context(new TenantContext { CurrentTenantId = a.TenantId });
        Assert.Equal(1, await db.Sys_RoleActions.Where(x => x.RoleId == a.RoleId && x.ActionCode == "query").ExecuteDeleteAsync());
        await using var next = await api.OpenClientAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sys/sso-config");
        Attach(request, sessions[0]);
        using var denied = await next.Send(request);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await Read(second, sessions[1], b);
    }

    private async Task<Sys_User> Seed()
    {
        var tenant = Guid.NewGuid();
        await using var db = server.Context(new TenantContext { CurrentTenantId = tenant });
        db.Sys_Tenants.Add(new() { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "复用探针" });
        db.Sys_Roles.Add(new() { RoleId = 17, RoleName = "读取配置", Enable = true });
        var menu = await db.Sys_Menus.SingleOrDefaultAsync(x => x.MenuKey == "sys-sso-config");
        if (menu == null)
        {
            menu = new() { MenuId = 9888007, MenuKey = "sys-sso-config", MenuName = "SSO", Enable = true };
            db.Sys_Menus.Add(menu);
        }
        db.Sys_RoleActions.Add(new() { RoleId = 17, MenuId = menu.MenuId, ActionCode = "query" });
        var user = new Sys_User
        {
            TenantId = tenant, UserName = "pool-probe", Enable = true, RoleId = 17,
            Password = new BCryptPasswordHasher(4).Hash(AuthenticationFixtureSessionV1.Password)
        };
        db.Sys_Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private static async Task<Dictionary<string, string>> Login(AuthenticationApiClient client, Sys_User user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/login")
        {
            Content = JsonContent.Create(new
            {
                user.UserName, AuthenticationFixtureSessionV1.Password, TenantCode = user.TenantId.ToString("N")
            })
        };
        using var response = await client.Send(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Headers.GetValues("Set-Cookie").Select(x => x.Split(';')[0].Split('=', 2))
            .Where(x => x[1].Length > 0).ToDictionary(x => x[0], x => x[1]);
    }

    private static void Attach(HttpRequestMessage request, Dictionary<string, string> cookies)
    {
        request.Headers.Add("Cookie", string.Join("; ", cookies.Select(x => x.Key + "=" + x.Value)));
        request.Headers.Add("X-CSRF-Token", cookies["cp6_csrf"]);
    }

    private static async Task Read(AuthenticationApiClient client, Dictionary<string, string> cookies, Sys_User expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/sys/sso-config");
        Attach(request, cookies);
        using var response = await client.Send(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var projection = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expected.TenantId, projection.GetProperty("tenantId").GetGuid());
        Assert.Equal(expected.Id, projection.GetProperty("actorId").GetGuid());
    }
}
