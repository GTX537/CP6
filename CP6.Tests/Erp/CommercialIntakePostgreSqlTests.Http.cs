using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Plm;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Controllers.Internal;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;
using static CP6.Tests.Erp.CommercialOriginalWireTests;

namespace CP6.Tests.Erp;

internal sealed class IntakeTestIdentity(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, EngineeringIntakeCallerV1 service, IcOperatorV1 actor)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Scheme.Name == CrmIdentityController.Scheme
            ? new ClaimsPrincipal(new ClaimsIdentity(new Claim[] {
                new("iss", service.Issuer), new("client_id",service.ClientId), new("sub","service:"+service.ClientId),
                new("aud","CP6.Services"), new("scope","cp6.services"), new("tenant_id",service.TenantId.ToString("D")),
                new("jti",service.TokenId.ToString("D")), new("exp",service.ExpiresAt.ToUnixTimeSeconds().ToString())
            }, Scheme.Name))
            : CurrentPermissionContextTests.Principal(actor.Actor, actor.TenantId);
        return Task.FromResult(AuthenticateResult.Success(new(user, Scheme.Name)));
    }
}

internal static class IntakeTestHost
{
    internal static async Task<WebApplication> Start(EngineeringIntakeCallerV1 caller, IcOperatorV1 actor,
        Action<IServiceCollection> register)
    {
        var port = CurrentPermissionPostgresFixture.Port + 1;
        if (port is < 55465 or > 55489 ||
            System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(x => x.Port == port))
            throw new InvalidOperationException("隔离 HTTP 端口不可用");
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        builder.Logging.ClearProviders();
        var services = builder.Services;
        services.AddSingleton(caller);
        services.AddSingleton(actor);
        services.AddSingleton(new CrmOidcOptions
        {
            Enabled = true,
            Issuer = caller.Issuer,
            AllowInsecureLoopback = true,
            ServiceClients = [new() { ClientId = caller.ClientId, TenantId = caller.TenantId, Enabled = true, AllowedScopes = ["cp6.services"] }]
        });
        services.AddScoped<ITenantContext>(_ => new TenantContext { CurrentTenantId = actor.TenantId });
        services.AddHttpContextAccessor();
        services.AddAuthentication("simulated").AddScheme<AuthenticationSchemeOptions, IntakeTestIdentity>("simulated", _ => { })
            .AddScheme<AuthenticationSchemeOptions, IntakeTestIdentity>(CrmIdentityController.Scheme, _ => { });
        services.AddAuthorization();
        services.AddControllers().AddApplicationPart(typeof(CommercialIntakeController).Assembly);
        register(services);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    internal static HttpClient Client() => new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    { BaseAddress = new Uri($"http://127.0.0.1:{CurrentPermissionPostgresFixture.Port + 1}/") };

    internal static async Task<byte[]> Post(HttpClient client, string url, byte[] body, HttpStatusCode status = HttpStatusCode.OK,
        string? tag = null, Guid? operation = null)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
        msg.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (tag != null) msg.Headers.TryAddWithoutValidation("If-Match", tag);
        if (operation != null) msg.Headers.Add("Idempotency-Key", operation.Value.ToString("D"));
        using var response = await client.SendAsync(msg);
        var answer = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return answer;
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Http_receipt_only_then_current_actor_prepares_and_reads_original()
    {
        var f = await Seed();
        var database = new NpgsqlConnectionStringBuilder(f.Db.Connection).Database!;
        await using var app = await IntakeTestHost.Start(f.Caller, f.Actor, services =>
        {
            services.AddSingleton(f.Owner);
            services.AddScoped(_ => fixture.Context(FixtureTenant, database));
        });
        try
        {
            using var client = IntakeTestHost.Client();
            const string root = "/api/main/v1/commercial-intakes/";
            var wire = FixtureOriginal("handoff");
            await f.Db.PublishAsync(wire);
            var receipt = await IntakeTestHost.Post(client, "/internal/main/v1/commercial-intakes/receive",
                wire.OriginalBytes(), HttpStatusCode.Accepted);
            Assert.Equal("{\"status\":\"SUCCESS\"}", System.Text.Encoding.UTF8.GetString(receipt));
            var candidate = Assert.Single(JsonSerializer.Deserialize<IcCandidatePageV1>(
                await IntakeTestHost.Post(client, root + "query", Data(Pending)), CommercialCanonicalV1.Json)!.Items);
            Assert.Equal(wire.BodyHash, candidate.RequestBodyHash);
            var key = candidate.Locator;
            var detail = JsonSerializer.Deserialize<IcRequestDetailV1>(await IntakeTestHost.Post(client, root + "detail",
                Data(new IcDetailQueryV1(key.HandoffId, key.RequestVersion, wire.BodyHash))), CommercialCanonicalV1.Json)!;
            var ctx = JsonSerializer.Deserialize<IcContextV1>(await IntakeTestHost.Post(client, root + "context",
                Data(new IcContextQueryV1(key.HandoffId, key.RequestVersion, detail.Reference))), CommercialCanonicalV1.Json)!;
            Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
            var operation = Guid.NewGuid();
            var decision = Decision(ctx, true);
            await IntakeTestHost.Post(client, root + "decisions", decision, HttpStatusCode.PreconditionRequired, operation: operation);
            await IntakeTestHost.Post(client, root + "decisions", decision, HttpStatusCode.BadRequest, "*", operation);
            var response = await IntakeTestHost.Post(client, root + "decisions", decision, HttpStatusCode.OK, ctx.EditEtag, operation);
            using var recovered = await client.GetAsync(root + "commands/" + operation.ToString("D"));
            Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
            var command = JsonSerializer.Deserialize<IcCommandReadV1>(await recovered.Content.ReadAsByteArrayAsync(), CommercialCanonicalV1.Json)!;
            Assert.Equal("FOUND", command.Knowledge);
            Assert.Equal(JsonSerializer.Deserialize<IcReceiptV1>(response, CommercialCanonicalV1.Json), command.Result);
            var query = new IcOriginalQueryV1("HO-ORIGINAL-QUERY/1", FixtureTenant, "MAIN_INTAKE", "MAIN-CN-01",
                new("COMMERCIAL", key.HandoffId, "1", key.IntentDigest), null, 100);
            var page = JsonSerializer.Deserialize<IcPageV1>(await IntakeTestHost.Post(client, "/internal/main/v1/crm-handoff-originals/query",
                Data(query)), CommercialCanonicalV1.Json)!;
            var item = Assert.Single(page.Results);
            var original = CommercialOriginalV1.Capture(FixtureRoute("intake"), item.BodyHash, Convert.FromBase64String(item.OriginalBodyBase64));
            Assert.Equal("26852566a548f6755e1edb94cf8b2bd5b84ead9c006386af1823954627cbd72e", original.Coordinates.BusinessDigest);
        }
        finally { await app.StopAsync(); }
    }
}

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Commercial_directory_routes_engineering_original_to_WP0560()
    {
        await using var h = await Seed();
        using var f = await PrepareIntakeHarnessAsync(h);
        var request = f.Build(await f.PrepareAsync());
        var raw = await f.PublishAsync(request);
        await f.Provider().ReceiveAsync(f.Caller, raw, default);
        var expected = await f.OriginalAsync(request);
        await using var app = await IntakeTestHost.Start(f.Caller, new(h.Tenant, Guid.NewGuid()), services =>
            services.AddScoped(_ => f.Provider()));
        try
        {
            using var client = IntakeTestHost.Client();
            var response = await IntakeTestHost.Post(client, "/internal/main/v1/crm-handoff-originals/query",
                Encode(EngineeringIntakeHarness.OriginalQuery(request)));
            var restored = EngineeringIntakeWireV1.Read<EngineeringIntakeOriginalPageV1>(response);
            Assert.Equal("FOUND", restored.Observation);
            Assert.Equal(Assert.Single(expected.Results).OriginalBodyBase64, Assert.Single(restored.Results).OriginalBodyBase64);
        }
        finally { await app.StopAsync(); }
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Http_cut_proves_empty_or_exact_results_and_refuses_stale_pages()
    {
        var f = await Seed();
        var source = FixtureOriginal("handoff").Coordinates.Source;
        var q = new IcOriginalQueryV1("HO-ORIGINAL-QUERY/1", FixtureTenant, "MAIN_INTAKE", "MAIN-CN-01",
            new("COMMERCIAL", source.HandoffId, "1", source.IntentDigest), null, 100);
        var query = Data(new { planId = Guid.NewGuid(), querySetDigest = new string('a', 64), query = q, expectedMinimumResults = Array.Empty<object>() });
        await using var app = await IntakeTestHost.Start(f.Caller, f.Actor, services => services.AddSingleton(f.Owner));
        try
        {
            using var client = IntakeTestHost.Client();
            const string root = "/internal/main/v1/crm-handoff-originals/";
            async Task<JsonElement> Cut()
            {
                using var response = JsonDocument.Parse(await IntakeTestHost.Post(client, root + "cuts", query));
                Assert.Equal("PROVEN", response.RootElement.GetProperty("knowledge").GetString());
                return response.RootElement.GetProperty("cut").Clone();
            }
            var empty = await Cut();
            Assert.Equal(0, empty.GetProperty("resultCount").GetInt32());
            Assert.Equal("0", empty.GetProperty("upperDirectorySequence").GetString());
            var ctx = await f.Open("handoff");
            await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), ctx.EditEtag, Decision(ctx, true));
            using var recheck = JsonDocument.Parse(await IntakeTestHost.Post(client, root + "cut-rechecks", Data(new { cut = empty })));
            Assert.Equal("ADVANCED", recheck.RootElement.GetProperty("knowledge").GetString());
            var current = await Cut();
            Assert.Equal(1, current.GetProperty("resultCount").GetInt32());
            var request = Data(new { cutId = current.GetProperty("cutId"), query = q, pageToken = (string?)null, maxResults = 100 });
            using var page = JsonDocument.Parse(await IntakeTestHost.Post(client, root + "cut-pages", request));
            Assert.Equal(1, page.RootElement.GetProperty("page").GetProperty("results").GetArrayLength());
            f.Source.Scope = "next-generation";
            await IntakeTestHost.Post(client, root + "cut-pages", request, HttpStatusCode.Conflict);
        }
        finally { await app.StopAsync(); }
    }
}
