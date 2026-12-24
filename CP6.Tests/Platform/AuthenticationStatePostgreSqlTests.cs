using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CP6.Core.Utilities;
using CP6.WebApi.Controllers.Sys;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Entity.DTOs.Client;
using Microsoft.IdentityModel.Tokens;

namespace CP6.Tests.Platform;

[Collection("TenantManagementPostgres")]
public sealed partial class AuthenticationStatePostgreSqlTests(TenantManagementPostgresFixture server,
    AuthenticationApiClassFixture api) : IClassFixture<AuthenticationApiClassFixture>
{
    [CurrentPermissionPostgresFact]
    public async Task Actual_Program_rejects_old_access_after_password_change()
    {
        var user = await Seed();
        await using var db = server.Context(new TenantContext { CurrentTenantId = user.TenantId });
        await using var host = await api.OpenClientAsync();
        var token = await host.LoginToken(user);
        using (var valid = await host.Profile(token)) Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        await db.Sys_Users.Where(x => x.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Password, "changed"));
        using var rejected = await host.Profile(token);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }

    [CurrentPermissionPostgresFact]
    public async Task Actual_Program_preserves_Web_native_pending_and_restricted_contracts()
    {
        var user = await Seed(); var tenant = new TenantContext { CurrentTenantId = user.TenantId };
        await using var db = server.Context(tenant);
        const string password = "Original1!Pwd";
        await db.Sys_Users.Where(x => x.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Password, new BCryptPasswordHasher(4).Hash(password)));
        await using var host = await api.OpenClientAsync();
        var login = new { user.UserName, Password = password, TenantCode = "auth_" + user.TenantId.ToString("N") };
        using var web = await host.Send(new HttpRequestMessage(HttpMethod.Post, "api/auth/login") { Content = JsonContent.Create(login) });
        Assert.Equal(HttpStatusCode.OK, web.StatusCode);
        var cookies = Cookies(web); Assert.True(cookies.ContainsKey("cp6_at") && cookies.ContainsKey("cp6_rt"));
        using (var profile = await host.Profile(cookies["cp6_at"])) Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        using var refreshRequest = new HttpRequestMessage(HttpMethod.Post, "api/auth/refresh");
        refreshRequest.Headers.Add("Cookie", string.Join("; ", cookies.Select(x => x.Key + "=" + x.Value)));
        refreshRequest.Headers.Add("X-CSRF-Token", cookies["cp6_csrf"]);
        using var refreshed = await host.Send(refreshRequest); Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.NotEqual(cookies["cp6_rt"], Cookies(refreshed)["cp6_rt"]);
        var webBody = await refreshed.Content.ReadAsStringAsync(); Assert.DoesNotContain("accessToken", webBody); Assert.DoesNotContain("refreshToken", webBody);
        var client = new ClientContextDto { ClientKind = "Windows", DeviceId = "owned-device", AppVersion = "1.0.0" };
        using var nativeLogin = await host.Send(new HttpRequestMessage(HttpMethod.Post, "api/client-auth/login")
            { Content = JsonContent.Create(new NativeLoginRequest { UserName = user.UserName, Password = password, TenantCode = login.TenantCode, Client = client }) });
        Assert.Equal(HttpStatusCode.OK, nativeLogin.StatusCode); Assert.False(nativeLogin.Headers.Contains("Set-Cookie"));
        var session = (await nativeLogin.Content.ReadFromJsonAsync<NativeAuthResult>())!.Session!;
        using var nativeRefresh = await host.Send(new HttpRequestMessage(HttpMethod.Post, "api/client-auth/refresh")
            { Content = JsonContent.Create(new NativeRefreshRequest { RefreshToken = session.RefreshToken, Client = client }) });
        Assert.Equal(HttpStatusCode.OK, nativeRefresh.StatusCode); Assert.False(nativeRefresh.Headers.Contains("Set-Cookie"));
        var rotated = (await nativeRefresh.Content.ReadFromJsonAsync<TokenSessionDto>())!;
        using (var profile = await host.Profile(rotated.AccessToken)) Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        await db.Sys_Users.Where(x => x.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.MustChangePassword, true));
        using var restricted = await host.Send(new HttpRequestMessage(HttpMethod.Post, "api/auth/login") { Content = JsonContent.Create(login) });
        Assert.Equal(HttpStatusCode.OK, restricted.StatusCode);
        using (var profile = await host.Profile(Cookies(restricted)["cp6_at"])) Assert.Equal(HttpStatusCode.Forbidden, profile.StatusCode);
        await db.Sys_Tenants.Where(x => x.Id == user.TenantId).ExecuteUpdateAsync(s => s.SetProperty(x => x.TwoFactorMode, 2));
        using var pending = await host.Send(new HttpRequestMessage(HttpMethod.Post, "api/auth/login") { Content = JsonContent.Create(login) });
        Assert.Equal(HttpStatusCode.OK, pending.StatusCode);
        var pendingCookies = Cookies(pending); Assert.False(pendingCookies.ContainsKey("cp6_at")); Assert.False(pendingCookies.ContainsKey("cp6_rt"));
        using (var profile = await host.Profile(pendingCookies["cp6_2fa"])) Assert.Equal(HttpStatusCode.Unauthorized, profile.StatusCode);
        async Task<HttpResponseMessage> PendingPost(string path, object body)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Cookie", string.Join("; ", pendingCookies.Select(x => x.Key + "=" + x.Value)));
            request.Headers.Add("X-CSRF-Token", pendingCookies["cp6_csrf"]); return await host.Send(request);
        }
        using var setup = await PendingPost("api/auth/2fa/setup", new { }); Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        var secret = (await setup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!;
        var code = new OtpNet.Totp(OtpNet.Base32Encoding.ToBytes(secret)).ComputeTotp();
        using var enrolled = await PendingPost("api/auth/2fa/enroll", new { code }); Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        Assert.True(Cookies(enrolled).ContainsKey("cp6_at"));
        using (var profile = await host.Profile(Cookies(enrolled)["cp6_at"])) Assert.Equal(HttpStatusCode.Forbidden, profile.StatusCode); // Still restricted.
    }

    [CurrentPermissionPostgresFact]
    public async Task Actual_Program_requires_original_proof_and_current_enabled_tenant_and_account()
    {
        var user = await Seed(); var tenant = new TenantContext { CurrentTenantId = user.TenantId };
        await using var db = server.Context(tenant); await using var host = await api.OpenClientAsync();
        using (var noProof = await host.Profile(host.Token(user, ""))) Assert.Equal(HttpStatusCode.Unauthorized, noProof.StatusCode);
        var token = await host.LoginToken(user);
        await db.Sys_Tenants.Where(x => x.Id == user.TenantId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, false));
        using (var disabled = await host.Profile(token)) Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
        await db.Sys_Tenants.Where(x => x.Id == user.TenantId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, true));
        await db.Sys_Users.Where(x => x.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, false));
        using (var disabled = await host.Profile(token)) Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
    }

    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rotation_preserves_original_proof_and_concurrent_loser_does_not_revoke_winner(bool family)
    {
        var user = await Seed(); var tenant = new TenantContext { CurrentTenantId = user.TenantId };
        await using var issuer = server.Context(tenant); var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["CrmOidc:Enabled"] = family.ToString() }).Build();
        var source = new RefreshTokenService(issuer, Options.Create(new SecurityOptions()), tenant, config);
        var raw = await AuthenticationFixtureSessionV1.IssueAsync(issuer, source, user); await AuthenticationFixtureSessionV1.IssueAsync(issuer, source, user);
        var barrier = new ObserveBoth();
        await using var first = server.Context(tenant, null, barrier); await using var second = server.Context(tenant, null, barrier);
        async Task<(string? Raw, string? Error)> Attempt(CP6Context db)
        {
            try { return ((await new RefreshTokenService(db, Options.Create(new SecurityOptions()), tenant, config).RotateAsync(raw, null, null)).newToken, null); }
            catch (InvalidOperationException error) { return (null, error.Message); }
        }
        var results = await Task.WhenAll(Attempt(first), Attempt(second)).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Single(results, x => x.Raw != null); Assert.Equal("E-SEC-007", Assert.Single(results, x => x.Error != null).Error);
        await using var read = server.Context(tenant);
        var rows = await read.Sys_RefreshTokens.IgnoreQueryFilters().Where(x => x.UserId == user.Id).ToListAsync();
        Assert.Equal(2, rows.Count(x => x.RevokedAt == null)); Assert.All(rows, x => Assert.Equal(AuthSessionVersion.For(user), x.AuthenticationVersion));
        if (family) Assert.Equal(2, await read.Sys_BrowserSessions.IgnoreQueryFilters().CountAsync(x => x.UserId == user.Id));
    }

    [CurrentPermissionPostgresFact]
    public async Task Pending_and_rejected_completion_retries_preserve_other_sessions_but_true_reuse_is_separate()
    {
        var user = await Seed(); var tenant = new TenantContext { CurrentTenantId = user.TenantId };
        await using var db = server.Context(tenant); var service = new RefreshTokenService(db, Options.Create(new SecurityOptions()), tenant);
        var raw = await AuthenticationFixtureSessionV1.IssueAsync(db, service, user); var healthy = await AuthenticationFixtureSessionV1.IssueAsync(db, service, user);
        var (next, _) = await service.RotateForCompletionAsync(raw, null, null, RefreshTokenClientContext.Web);
        Assert.Equal("E-SEC-007", (await Assert.ThrowsAsync<InvalidOperationException>(() => service.RotateAsync(raw, null, null))).Message);
        Assert.Equal("E-SEC-007", (await Assert.ThrowsAsync<InvalidOperationException>(() => service.RotateAsync(next, null, null))).Message);
        await service.RejectCompletionAsync(next);
        Assert.Equal("E-SEC-007", (await Assert.ThrowsAsync<InvalidOperationException>(() => service.RotateAsync(raw, null, null))).Message);
        await using var read = server.Context(tenant);
        var rejected = await read.Sys_RefreshTokens.IgnoreQueryFilters().SingleAsync(x => x.UserId == user.Id && x.CompletionRejectedAtUtc != null);
        Assert.NotNull(rejected.RevokedAt); Assert.Equal(DateTimeKind.Utc, rejected.CompletionRejectedAtUtc!.Value.Kind);
        var (valid, _) = await service.RotateAsync(healthy, null, null);
        Assert.Equal("E-SEC-008", (await Assert.ThrowsAsync<InvalidOperationException>(() => service.RotateAsync(healthy, null, null))).Message);
        Assert.False(await read.Sys_RefreshTokens.IgnoreQueryFilters().AnyAsync(x => x.UserId == user.Id && x.RevokedAt == null));
    }

    [CurrentPermissionPostgresFact]
    public async Task Missing_original_version_and_wrong_client_do_not_revoke_other_sessions()
    {
        var user = await Seed(); var tenant = new TenantContext { CurrentTenantId = user.TenantId };
        await using var db = server.Context(tenant); var service = new RefreshTokenService(db, Options.Create(new SecurityOptions()), tenant);
        var raw = await AuthenticationFixtureSessionV1.IssueAsync(db, service, user); await AuthenticationFixtureSessionV1.IssueAsync(db, service, user);
        Assert.Equal("E-SEC-024", (await Assert.ThrowsAsync<InvalidOperationException>(() => service.RotateAsync(raw, null, null,
            new RefreshTokenClientContext("Windows", "device", "1")))).Message);
        await db.Sys_RefreshTokens.IgnoreQueryFilters().Where(x => x.UserId == user.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.AuthenticationVersion, (string?)null));
        Assert.Equal("E-SEC-007", (await Assert.ThrowsAsync<InvalidOperationException>(() => service.RotateAsync(raw, null, null))).Message);
        Assert.Equal(2, await db.Sys_RefreshTokens.IgnoreQueryFilters().CountAsync(x => x.UserId == user.Id && x.RevokedAt == null));
        Assert.False(await db.Sys_RefreshTokens.IgnoreQueryFilters().AnyAsync(x => x.UserId == user.Id && x.AuthenticationVersion != null));
    }

    private static Dictionary<string,string> Cookies(HttpResponseMessage response) => response.Headers.GetValues("Set-Cookie")
        .Select(x => x.Split(';')[0].Split('=', 2)).GroupBy(x => x[0]).Select(x => x.Last())
        .Where(x => x[1].Length > 0).ToDictionary(x => x[0], x => x[1]);

    private sealed class ObserveBoth : DbCommandInterceptor
    {
        private int observed; private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("Sys_RefreshTokens") && command.CommandText.Contains("@__hash") && !command.CommandText.Contains("FOR UPDATE"))
            {
                if (Interlocked.Increment(ref observed) == 2) ready.TrySetResult();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            return result;
        }
    }

    [TenantManagementPostgresTheory]
    [InlineData("password", "Web")]
    [InlineData("factor", "Windows")]
    [InlineData("disabled", "Android")]
    [InlineData("tenant", "Web")]
    [InlineData("tenant_disabled", "Web")]
    [InlineData("restricted", "Web")]
    public async Task Refresh_rejects_changed_original_state_without_rotating(string change, string kind)
    {
        var user = await Seed(); var tenant = new TenantContext { CurrentTenantId = user.TenantId };
        await using var db = server.Context(tenant);
        if (change == "factor")
        {
            user.TwoFactorEnabled = true; user.TwoFactorSecret = "JBSWY3DPEHPK3PXP";
            await db.Sys_Users.Where(x => x.Id == user.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.TwoFactorEnabled, true).SetProperty(x => x.TwoFactorSecret, user.TwoFactorSecret));
            // The baseline login occurs after this setup, so read the database-owned revision.
            // Subsequent changes below must still be rejected against this original login proof.
            user = await db.Sys_Users.AsNoTracking().SingleAsync(x => x.Id == user.Id);
        }
        var service = new RefreshTokenService(db, Options.Create(new SecurityOptions()), tenant);
        var client = new RefreshTokenClientContext(kind, kind == "Web" ? null : "device", "1");
        var raw = await AuthenticationFixtureSessionV1.IssueAsync(db, service, user, client);
        await using (var writer = server.Context(tenant))
        {
            var users = writer.Sys_Users.Where(x => x.Id == user.Id);
            if (change == "password") await users.ExecuteUpdateAsync(s => s.SetProperty(x => x.Password, "changed"));
            if (change == "factor") await users.ExecuteUpdateAsync(s => s.SetProperty(x => x.TwoFactorSecret, "changed"));
            if (change == "disabled") await users.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, false));
            if (change == "tenant") await users.ExecuteUpdateAsync(s => s.SetProperty(x => x.TenantId, TenantContext.DefaultTenant));
            if (change == "tenant_disabled") await writer.Sys_Tenants.Where(x => x.Id == user.TenantId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, false));
            if (change == "restricted") await users.ExecuteUpdateAsync(s => s.SetProperty(x => x.MustChangePassword, true));
        }
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RotateAsync(raw, null, null, client));
        Assert.Equal("E-SEC-007", error.Message);
        await using var read = server.Context(tenant);
        var row = Assert.Single(await read.Sys_RefreshTokens.IgnoreQueryFilters().Where(x => x.UserId == user.Id).ToListAsync());
        Assert.Null(row.RevokedAt); Assert.Null(row.ReplacedByTokenHash);
    }

    private async Task<Sys_User> Seed()
    {
        var tenant = Guid.NewGuid(); await using var db = server.Context(new TenantContext { CurrentTenantId = tenant });
        db.Sys_Tenants.Add(new Sys_Tenant { Id = tenant, TenantCode = "auth_" + tenant.ToString("N"), TenantName = "auth" });
        var user = new Sys_User { Id = Guid.NewGuid(), TenantId = tenant, UserName = "auth-user", Password = new BCryptPasswordHasher(4).Hash(AuthenticationFixtureSessionV1.Password), Enable = true };
        db.Sys_Users.Add(user); await db.SaveChangesAsync(); return user;
    }
}

internal class AuthenticationApiClient(int processId, Func<HttpClient> createClient, string secret) : IAsyncDisposable
{
    private readonly HttpClient client = createClient();
    internal int ProcessId => processId;
    internal AuthenticationApiClient NewClient() => new(processId, createClient, secret);
    internal Uri Origin => client.BaseAddress!;
    internal Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct = default) => client.SendAsync(request, ct);
    internal Task<HttpResponseMessage> SendHeaders(HttpRequestMessage request, CancellationToken ct = default) =>
        client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    internal string Token(Sys_User user, string? version = null) => JwtHelper.GenerateToken(user.Id.ToString(), user.UserName,
        secret, "auth-state-component", "auth-state-component", 5, user.TenantId,
        mustChangePassword: user.MustChangePassword, isPlatformAdmin: user.IsPlatformAdmin, authenticationVersion: version ?? AuthSessionVersion.For(user));
    internal string TokenWithTestTenant(string token, string? tenant, string? issuer = null)
    {
        var handler = new JwtSecurityTokenHandler();
        var original = handler.ReadJwtToken(token);
        var claims = original.Claims.Where(claim => claim.Type is not ("tenant_id" or "iss" or "aud" or "nbf" or "exp")).ToList();
        if (tenant is not null) claims.Add(new Claim("tenant_id", tenant));
        var signing = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256);
        return handler.WriteToken(new JwtSecurityToken(issuer ?? original.Issuer, original.Audiences.Single(), claims,
            expires: original.ValidTo, signingCredentials: signing));
    }
    internal async Task<string> LoginToken(Sys_User user)
    {
        using var response = await client.PostAsJsonAsync("api/auth/login", new { user.UserName,
            Password = AuthenticationFixtureSessionV1.Password, TenantCode = "auth_" + user.TenantId.ToString("N") });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("cp6_at=", StringComparison.Ordinal)).Split(';')[0][7..];
    }
    internal Task<HttpResponseMessage> Profile(string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "api/auth/profile");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    public virtual ValueTask DisposeAsync()
    {
        client.Dispose();
        return ValueTask.CompletedTask;
    }
}

// 独立启动真实 Program 的调用方仍拥有子进程。类夹具只借出客户端，不交出进程控制权。
internal sealed class AuthenticationApiProcess(Process process, Func<HttpClient> createClient, string secret, Action saveLog)
    : AuthenticationApiClient(process.Id, createClient, secret)
{
    internal static async Task<AuthenticationApiProcess> Start(string connection, IReadOnlyDictionary<string,string>? environment = null,
        bool allowAutoRedirect = true, string? serverCertificateThumbprint = null, TimeSpan? requestTimeout = null)
    {
        const string sourceFixture = "CP6_FIXTURE_APPROVED_INITIAL_IDENTITY_SOURCE";
        if (environment?.GetValueOrDefault(sourceFixture) == "true")
            await PrepareApprovedInitialIdentityFixture(connection, environment);
        var directory = Path.Combine(Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!, "actual-api", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var executable = FixturePlatform.ExecutablePath(Environment.GetEnvironmentVariable("DOTNET_ROOT")!,
            "dotnet", OperatingSystem.IsWindows());
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(AuthController).Assembly.Location);
        start.ArgumentList.Add("--contentRoot"); start.ArgumentList.Add(directory);
        foreach (var pair in new Dictionary<string,string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development", ["ASPNETCORE_URLS"] = OwnedHttpPort.Url(),
            ["Database__Provider"] = "PostgreSql", ["ConnectionStrings__DefaultConnection"] = connection,
            ["ConnectionStrings__Redis"] = "", ["Startup__SkipDatabaseInitialization"] = "true", ["Startup__SkipHostedServices"] = "true",
            ["JWT__Secret"] = secret, ["JWT__Issuer"] = "auth-state-component", ["JWT__Audience"] = "auth-state-component",
            ["Logging__LogLevel__Default"] = "Warning", ["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information",
            ["Security__Cookie__Secure"] = "false", ["Security__Csrf__Enabled"] = "true", ["CrmOidc__Enabled"] = "false"
            , ["Space__Files__RootPath"] = Path.Combine(directory, "space-files")
        }) start.Environment[pair.Key] = pair.Value;
        if (environment != null) foreach (var pair in environment)
            if (pair.Key != sourceFixture) start.Environment[pair.Key] = pair.Value;
        var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new StringBuilder(); var child = new Process { StartInfo = start, EnableRaisingEvents = true };
        string? firstError = null;
        void Read(string? line)
        {
            if (line == null) return;
            if (WeeklyObservation.Enabled && !ready.Task.IsCompleted) WeeklyObservation.Run("host.output", () =>
            {
                var category = line switch
                {
                    _ when line.Contains("Address already in use", StringComparison.OrdinalIgnoreCase) => "ADDRESS_IN_USE",
                    _ when line.Contains("SocketException", StringComparison.Ordinal) => "SOCKET",
                    _ when line.Contains("NpgsqlException", StringComparison.Ordinal) => "DATABASE",
                    _ when line.Contains("Unhandled exception", StringComparison.OrdinalIgnoreCase) => "UNHANDLED",
                    _ when line.Contains("fail:", StringComparison.OrdinalIgnoreCase) => "HOST_FAILURE",
                    _ => null
                };
                if (category != null) Interlocked.CompareExchange(ref firstError, category, null);
            });
            lock(log) log.AppendLine(line.Replace(connection, "[owned connection]").Replace(secret, "[key]"));
            var at = line.IndexOf("Now listening on: ", StringComparison.Ordinal);
            if (at >= 0) ready.TrySetResult(line[(at + "Now listening on: ".Length)..].Trim());
        }
        child.OutputDataReceived += (_, e) => Read(e.Data); child.ErrorDataReceived += (_, e) => Read(e.Data);
        child.Exited += (_, _) => ready.TrySetException(new InvalidOperationException("Owned API exited before readiness."));
        try
        {
            if (!child.Start()) throw new InvalidOperationException("Owned API failed to start.");
            child.BeginOutputReadLine(); child.BeginErrorReadLine();
            var url = await ready.Task.WaitAsync(TimeSpan.FromSeconds(40));
            WeeklyObservation.Run("host.ready", () => WeeklyObservation.Record("host.ready", new { child.Id, firstError }));
            var origin = new Uri(url);
            var timeout = requestTimeout ?? OwnedTestTimeout.Get(OwnedTestTimeout.HttpSeconds, 30);
            HttpClient CreateClient()
            {
                var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = allowAutoRedirect };
                if (serverCertificateThumbprint is not null)
                    handler.ServerCertificateCustomValidationCallback = (request, certificate, _, _) =>
                        request.RequestUri is { IsLoopback: true, Scheme: "https" } && certificate?.Thumbprint == serverCertificateThumbprint;
                return new HttpClient(handler) { BaseAddress = origin, Timeout = timeout };
            }
            return new AuthenticationApiProcess(child, CreateClient, secret,
                () => { lock(log) File.WriteAllText(Path.Combine(directory, "runtime.log"), log.ToString()); });
        }
        catch
        {
            var exited = child.HasExited;
            if (!exited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
            var record = CaptureExit(child, "host.startup.exit", exited, firstError);
            child.Dispose();
            lock(log) File.WriteAllText(Path.Combine(directory, "startup.log"), log.ToString());
            record?.Invoke();
            throw;
        }
    }

    private static async Task PrepareApprovedInitialIdentityFixture(string connection, IReadOnlyDictionary<string,string> environment)
    {
        // 显式测试输入：按每个场景最终配置准备已批准的模拟初始来源，不覆盖既有批准版本。
        // 标记不传入产品进程；生产没有自动认领历史来源的配置开关。
        var config = new ConfigurationBuilder().AddInMemoryCollection(environment.ToDictionary(x=>x.Key.Replace("__",":"),x=>(string?)x.Value)).Build();
        var identity = CP6.WebApi.Configuration.CrmIdentityConfiguration.BindOptions(config);
        if (!identity.Enabled) return;
        var oidc = config.GetSection("CrmOidc").Get<CP6.WebApi.Services.CrmOidcOptions>()!;
        var bundle = CP6.Core.Services.CrmIdentity.CrmIdentityRuntime.ReadBundleDigest(
            Path.Combine(AppContext.BaseDirectory, "contracts/events/platform"), identity.AccountServiceSources);
        await using var db = new Npgsql.NpgsqlConnection(connection); await db.OpenAsync();
        foreach (var (tenant, region) in identity.Tenants)
        {
            var organization = oidc.Organizations.Single(x=>x.TenantId==tenant && x.CrmEnabled);
            var clients = oidc.ServiceClients.Where(x=>x.TenantId==tenant && x.Enabled).Select(x=>x.ClientId).Order(StringComparer.Ordinal).ToArray();
            var source = new CP6.Core.Services.CrmIdentity.IdentitySourceBindingV1(tenant,organization.Slug,oidc.Issuer,region,clients,
                identity.ProjectionReaderClientIds.Where(clients.Contains).Order(StringComparer.Ordinal).ToArray(),bundle);
            var bytes = CP6.Core.Services.CrmIdentity.IdentitySourceAuthorityV1.Bytes(source);
            await using var insert = new Npgsql.NpgsqlCommand("""
                INSERT INTO cp6_identity_source_v1.registrations(tenant_id,revision,binding_bytes,binding_hash)
                VALUES(@tenant,0,@bytes,sha256(@bytes)) ON CONFLICT(tenant_id) DO NOTHING
                """,db);
            insert.Parameters.AddWithValue("tenant",tenant); insert.Parameters.AddWithValue("bytes",bytes);
            await insert.ExecuteNonQueryAsync();
        }
    }
    // 释放前只取快照，原清理和日志都结束后再追加观测。
    private static Action? CaptureExit(Process child, string stage, bool exited, string? firstError)
    {
        if (!WeeklyObservation.Enabled) return null;
        try
        {
            var snapshot = new { child.Id, child.ExitCode, exited, firstError };
            return () => WeeklyObservation.Record(stage, snapshot);
        }
        catch (Exception) { return () => WeeklyObservation.Record("观测失败", stage); }
    }

    private Action? recordStop;
    internal async Task StopAsync()
    {
        var exited = process.HasExited;
        if (!exited) process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync();
        recordStop = CaptureExit(process, "host.stop", exited, null);
    }
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync(); await StopAsync(); process.Dispose();
        saveLog();
        recordStop?.Invoke();
    }
}
