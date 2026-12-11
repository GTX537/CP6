using System.Data.Common;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using CP6.Core.Persistence;
using CP6.Core.Persistence.Tenancy;
using CP6.Core.Services.Common;
using CP6.Core.Services.CrmIdentity;
using CP6.Core.Services.Sys;
using CP6.WebApi.Configuration;
using CP6.WebApi.Controllers.Internal;
using CP6.WebApi.Controllers.Sys;
using CP6.WebApi.Services;
using CP6.WebApi.Services.IdentityDirectoryTenancy;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using CP6.Tests.Platform;
using Moq;

namespace CP6.Tests.Persistence.Tenancy;

// Actual product registration, source verifier, authority and controller. Only the isolated
// issuer key/PG data and unavailable browser-only dependencies are fixtures.
internal sealed class IdentityDirectoryConfiguredHttpHost : IAsyncDisposable
{
    internal sealed class Reader(Guid tenant, string login, string password, string clientId)
    {
        internal Guid Tenant { get; } = tenant;
        internal string Login { get; } = login;
        internal string Password { get; } = password;
        internal string ClientId { get; } = clientId;
    }
    private readonly WebApplication _app;
    private readonly TenantManagementPostgresFixture _postgres;
    private readonly CrmOidcCrypto _signer;
    private readonly OwnerQueryGuard _owner;
    private readonly RequestCounters _requests;
    internal HttpClient Client { get; }
    internal CrmOidcOptions Options { get; }
    internal CrmIdentityRuntime Runtime { get; }
    internal IdentityDirectoryTenantHost Host { get; }
    internal IReadOnlyDictionary<string, string> BaselineSecrets { get; private set; } = new Dictionary<string, string>();
    internal int OwnerQueries => _owner.Calls;
    internal string RequestDiagnostics => $"received={_requests.Received}; aborted={_requests.Aborted}; completed={_requests.Completed}";
    private IdentityDirectoryConfiguredHttpHost(WebApplication app, HttpClient client, TenantManagementPostgresFixture postgres,
        CrmOidcOptions options, CrmIdentityRuntime runtime, IdentityDirectoryTenantHost host, OwnerQueryGuard owner, RequestCounters requests)
    { _app = app; Client = client; _postgres = postgres; Options = options; Runtime = runtime; Host = host; _owner = owner; _requests = requests; _signer = new(options); }

    internal static Task<IdentityDirectoryConfiguredHttpHost> Start(IdentityDirectoryConfiguredPostgresFixture postgres,
        IReadOnlyDictionary<string, string?>? overrides = null, TimeProvider? clock = null, bool baselineTokens = false)
        => Start(postgres.Server, postgres.Identity, IdentityDirectoryPostgresFixture.Runtime(),
            [new(TenantStorageContext.A, "directory_a", postgres.PasswordA, "reader-a"),
             new(TenantStorageContext.B, "directory_b", postgres.PasswordB, "reader-b")],
            overrides, clock, baselineTokens);

    internal static async Task<IdentityDirectoryConfiguredHttpHost> Start(TenantManagementPostgresFixture postgres,
        IdentityDirectoryDatabaseIdentity identity, CrmIdentityRuntime runtime, Reader[] readers,
        IReadOnlyDictionary<string, string?>? overrides = null, TimeProvider? clock = null, bool baselineTokens = false)
    {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = "configured-directory-fixture" };
        var options = new CrmOidcOptions
        {
            Enabled = true, Issuer = runtime.Options.Issuer, ActiveKeyId = key.KeyId,
            Keys = [new() { Kid = key.KeyId, Pem = rsa.ExportRSAPrivateKeyPem() }],
            Organizations = readers.Select(r =>
                new CrmOidcOrganization { TenantId = r.Tenant, Slug = r.Tenant.ToString("N"), Region = runtime.Options.Tenants[r.Tenant], CrmEnabled = true }).ToList(),
            ServiceClients = readers.Select(x => (x.ClientId, x.Tenant)).Append((ClientId: "not-reader", Tenant: readers[0].Tenant))
                .Select(x => new CrmOidcServiceClient { ClientId = x.ClientId, TenantId = x.Tenant, Enabled = true, AllowedScopes = ["cp6.services"] }).ToList()
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders();
        await using var control = postgres.Context(new TenantContext { CurrentTenantId = readers[0].Tenant });
        var now = (clock ?? TimeProvider.System).GetUtcNow(); const string p = IdentityDirectoryConfigurationTests.Prefix;
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = control.Database.GetConnectionString(), ["Database:Provider"] = "PostgreSql",
            ["CrmIdentity:Enabled"] = "true",
            [p + "Enabled"] = "true", [p + "HostId"] = "main", [p + "Revision"] = "r1", [p + "ValidFromUtc"] = now.AddHours(-1).ToString("O"),
            [p + "ValidUntilUtc"] = now.AddHours(1).ToString("O"), [p + "Server"] = identity.Server, [p + "Port"] = identity.Port.ToString(),
            [p + "Database"] = identity.Database, [p + "DatabaseOid"] = identity.DatabaseOid.ToString(),
            [p + "SystemIdentifier"] = identity.SystemIdentifier, [p + "InstallationId"] = identity.InstallationId.ToString("D"),
            [p + "Fingerprint"] = identity.Fingerprint, [p + "SslMode"] = "Disable"
        };
        for (var i = 0; i < readers.Length; i++)
        {
            var reader = readers[i];
            values["CrmIdentity:Tenants:" + reader.Tenant.ToString("D")] = runtime.Options.Tenants[reader.Tenant];
            values[$"CrmIdentity:ProjectionReaderClientIds:{i}"] = reader.ClientId;
            values[p + $"Tenants:{i}:TenantId"] = reader.Tenant.ToString("D");
            values[p + $"Tenants:{i}:Login"] = reader.Login;
            values[p + $"Tenants:{i}:Password"] = reader.Password;
            values[p + $"Tenants:{i}:CredentialVersion"] = "v1";
            values[p + $"Clients:{i}:ClientId"] = reader.ClientId;
            values[p + $"Clients:{i}:RegistrationVersion"] = "v1";
        }
        if (overrides is not null) foreach (var (name, value) in overrides) values[name] = value;
        builder.Configuration.Sources.Clear(); builder.Configuration.AddInMemoryCollection(values);
        builder.WebHost.UseUrls(OwnedHttpPort.Url());
        var owner = new OwnerQueryGuard(); builder.Services.AddSingleton(options);
        if (clock is not null) builder.Services.AddSingleton(clock);
        builder.Services.AddScoped<ITenantContext>(_ => new TenantContext());
        builder.Services.AddScoped(sp => postgres.Context(sp.GetRequiredService<ITenantContext>(), null, owner));
        builder.Services.AddScoped<ICrmOidcServiceDirectory, CrmOidcDirectory>();
        builder.Services.AddSingleton(Mock.Of<ITokenBlacklistService>(MockBehavior.Strict));
        builder.Services.AddSingleton(Mock.Of<IPasswordPolicyService>(MockBehavior.Strict));
        builder.Services.AddCrmIdentityEvents(builder.Configuration, options, new(DatabaseProvider.PostgreSql));
        builder.Services.RemoveAll<IHostedService>();
        builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        // Keep the actual JWT claims validator; replace only remote JWKS with the fixture public key.
        builder.Services.PostConfigure<JwtBearerOptions>(CrmIdentityController.Scheme, bearer =>
        {
            var signing = new OpenIdConnectConfiguration { Issuer = options.Issuer }; signing.SigningKeys.Add(key);
            bearer.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(signing); bearer.MapInboundClaims = false;
        });
        var controllers = builder.Services.AddControllers().AddApplicationPart(typeof(CrmIdentityController).Assembly);
        Dictionary<string, string> secrets = [];
        if (baselineTokens)
        {
            // The local two-process test uses the actual C2 controller, tenant directory and token
            // record writer. Browser-only dependencies are unused strict fixtures.
            foreach (var client in options.ServiceClients)
            { var secret = CrmOidcCrypto.RandomToken(); secrets.Add(client.ClientId, secret); client.SecretSha256 = CrmOidcCrypto.Hash(secret); }
            controllers.ConfigureApplicationPartManager(manager => manager.FeatureProviders.Add(new BaselineControllersOnly()));
            controllers.AddControllersAsServices(); builder.Services.AddHttpContextAccessor();
            builder.Services.RemoveAll<CrmOidcController>();
            builder.Services.AddSingleton<CrmOidcCrypto>();
            builder.Services.AddScoped(sp =>
            {
                CrmOidcServiceTokens.TryDecodeBasic(sp.GetRequiredService<IHttpContextAccessor>().HttpContext!.Request.Headers.Authorization, out var clientId, out _);
                var tenant = options.ServiceClients.SingleOrDefault(c => c.ClientId == clientId)?.TenantId ?? readers[0].Tenant;
                return new TokenEndpointDatabase(postgres.Context(new TenantContext { CurrentTenantId = tenant }));
            });
            builder.Services.AddScoped(sp =>
            {
                var db = sp.GetRequiredService<TokenEndpointDatabase>().Database;
                var crypto = sp.GetRequiredService<CrmOidcCrypto>();
                var directory = new CrmOidcDirectory(db, new TenantContext(), Mock.Of<ITokenBlacklistService>(MockBehavior.Strict),
                    Mock.Of<IPasswordPolicyService>(MockBehavior.Strict), options);
                var tokenRuntime = sp.GetRequiredService<CrmIdentityRuntime>();
                return new CrmOidcController(options, crypto, Mock.Of<ICrmOidcGrantStore>(MockBehavior.Strict), directory,
                    builder.Configuration, Mock.Of<ITokenBlacklistService>(MockBehavior.Strict), Mock.Of<IAuthCookieWriter>(MockBehavior.Strict),
                    new CrmOidcServiceTokens(options, crypto, directory, records: new CrmServiceTokenRecordStore(db, tokenRuntime)));
            });
        }
        var app = builder.Build(); var requests = new RequestCounters();
        // 此宿主夹具显式准备获准的初始来源；生产宿主不自动接纳已有目录的新配置。
        await using (var sourceSetup = await control.Database.BeginTransactionAsync())
        {
            var configuredSource = app.Services.GetRequiredService<CrmIdentityRuntime>();
            await IdentityDirectoryPostgresFixture.EnrollFixtureSource(control, configuredSource);
            await sourceSetup.CommitAsync();
        }
        app.Use(async (context, next) =>
        {
            // Explicit local TLS-termination fixture only. This does not verify TLS/deployment;
            // production CRM has no HTTP option and never sends a forwarded-proto assertion.
            if (baselineTokens && context.Request.Path == "/connect/token") context.Request.Scheme = "https";
            Interlocked.Increment(ref requests.Received);
            using var aborted = context.RequestAborted.Register(() => Interlocked.Increment(ref requests.Aborted));
            try { await next(context); } finally { Interlocked.Increment(ref requests.Completed); }
        });
        app.UseAuthentication(); app.UseAuthorization(); app.MapControllers();
        try
        {
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            return new(app, new HttpClient { BaseAddress = new(address),
                Timeout = OwnedTestTimeout.Get(OwnedTestTimeout.HttpSeconds, 20) }, postgres, options,
                app.Services.GetRequiredService<CrmIdentityRuntime>(), app.Services.GetRequiredService<IdentityDirectoryTenantHost>(), owner, requests)
                { BaselineSecrets = secrets };
        }
        catch { await app.DisposeAsync(); throw; }
    }
    internal async Task<(string Token, string Jti)> Token(Guid tenant, string? client = null, bool record = true,
        string audience = "CP6.Services", DateTimeOffset? expiry = null, string? tenantClaim = null, bool duplicateTenant = false)
    {
        client ??= tenant == TenantStorageContext.A ? "reader-a" : "reader-b";
        var id = Guid.NewGuid().ToString("D"); var expires = expiry ?? DateTimeOffset.UtcNow.AddMinutes(5);
        List<Claim> claims = [new("sub", "service:" + client), new("client_id", client), new("tenant_id", tenantClaim ?? tenant.ToString("D")), new("jti", id), new("scope", "cp6.services")];
        if (duplicateTenant) claims.Add(new("tenant_id", tenant.ToString("D")));
        using var historical = expires < DateTimeOffset.UtcNow ? new CrmOidcCrypto(Options, new SigningClock(expires.AddMinutes(-1))) : null;
        var token = (historical ?? _signer).Sign(audience, claims, expires, "at+jwt");
        if (record)
        {
            await using var db = _postgres.Context(new TenantContext { CurrentTenantId = tenant });
            await new CrmServiceTokenRecordStore(db, Runtime).RecordAsync(Options.Issuer, client, tenant, id, expires, default);
        }
        return (token, id);
    }
    internal async Task<HttpResponseMessage> Get(string path, string? token, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await Client.SendAsync(request, ct);
    }
    public async ValueTask DisposeAsync()
    { Client.Dispose(); await _app.StopAsync(); await _app.DisposeAsync(); _signer.Dispose(); }
    private sealed class SigningClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private sealed class BaselineControllersOnly : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            foreach (var controller in feature.Controllers.ToArray())
                if (controller.AsType() != typeof(CrmIdentityController) && controller.AsType() != typeof(CrmOidcController))
                    feature.Controllers.Remove(controller);
        }
    }
    private sealed class TokenEndpointDatabase(CP6.Core.EFDbContext.CP6Context database) : IDisposable
    { internal CP6.Core.EFDbContext.CP6Context Database => database; public void Dispose() => database.Dispose(); }
    private sealed class RequestCounters { internal int Received, Aborted, Completed; }
    private sealed class OwnerQueryGuard : DbCommandInterceptor
    {
        private int _calls;
        internal int Calls => Volatile.Read(ref _calls);
        private Exception Rejected() { Interlocked.Increment(ref _calls); return new InvalidOperationException("OWNER_DIRECTORY_QUERY_FORBIDDEN"); }
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r) => throw Rejected();
        public override InterceptionResult<int> NonQueryExecuting(DbCommand c, CommandEventData e, InterceptionResult<int> r) => throw Rejected();
        public override InterceptionResult<object> ScalarExecuting(DbCommand c, CommandEventData e, InterceptionResult<object> r) => throw Rejected();
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<DbDataReader> r, CancellationToken ct = default) => throw Rejected();
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<int> r, CancellationToken ct = default) => throw Rejected();
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand c, CommandEventData e, InterceptionResult<object> r, CancellationToken ct = default) => throw Rejected();
    }
}
