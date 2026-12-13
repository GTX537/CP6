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
        if (actor.Actor == Guid.Empty) return Task.FromResult(AuthenticateResult.NoResult());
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
        CP6.WebApi.Configuration.ErpIntegrationConfiguration.AddErpIntegration(services,
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), new(), new(CP6.Core.Persistence.DatabaseProvider.PostgreSql));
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

public sealed partial class CommercialIntakePostgreSqlTests
{
    private const string ReceiveUrl = "/internal/main/v1/commercial-intakes/receive";
    private const string IntakeUrl = "/api/main/v1/commercial-intakes/";

    private Task<WebApplication> HttpHost(Flow f) => IntakeTestHost.Start(f.Caller, f.Actor, services =>
    {
        services.AddSingleton(f.Owner);
        services.AddScoped(_ => fixture.Context(FixtureTenant, new NpgsqlConnectionStringBuilder(f.Db.Connection).Database!));
    });

    private static void CheckProblem(byte[] body, int status, string code, Guid? operation = null,
        string knowledge = "NOT_STARTED", string action = "NONE")
    {
        using var json = JsonDocument.Parse(body);
        var error = json.RootElement;
        Assert.Equal(["code", "commitKnowledge", "fieldCodes", "nextAction", "operationId", "status", "traceId"],
            error.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(status, error.GetProperty("status").GetInt32());
        Assert.Equal(code, error.GetProperty("code").GetString());
        Assert.Matches("^[a-zA-Z0-9_-]{1,128}$", error.GetProperty("traceId").GetString()!);
        Assert.Equal(operation?.ToString("D"), error.GetProperty("operationId").GetString());
        Assert.Equal(knowledge, error.GetProperty("commitKnowledge").GetString());
        Assert.Equal(action, error.GetProperty("nextAction").GetString());
        foreach (var field in error.GetProperty("fieldCodes").EnumerateArray())
        {
            Assert.Equal(["code", "path"], field.EnumerateObject().Select(x => x.Name).Order().ToArray());
            Assert.Matches("^[A-Z_]+$", field.GetProperty("code").GetString()!);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_http_ack_only_after_durable_receive_or_quarantine()
    {
        var f = await Seed();
        await using var host = await HttpHost(f);
        try
        {
            using var client = IntakeTestHost.Client();
            f.Db.Clock.Utc = Start.AddMinutes(4);
            var input = FixtureBytes("handoff-supplement");
            Assert.Equal("""{"status":"SUCCESS"}"""u8.ToArray(),
                await IntakeTestHost.Post(client, ReceiveUrl, input, HttpStatusCode.Accepted));
            Assert.Equal("""{"status":"DROP"}"""u8.ToArray(),
                await IntakeTestHost.Post(client, ReceiveUrl, [.. input, 32], HttpStatusCode.Conflict));
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_quarantine_v1"));
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1 where state='WAITING_PREDECESSOR'"));
            Assert.Equal("""{"status":"DROP"}"""u8.ToArray(),
                await IntakeTestHost.Post(client, ReceiveUrl, "{}"u8.ToArray(), HttpStatusCode.BadRequest));
            Assert.Equal("""{"status":"DROP"}"""u8.ToArray(),
                await IntakeTestHost.Post(client, ReceiveUrl, new byte[1024 * 1024 + 1], HttpStatusCode.RequestEntityTooLarge));
        }
        finally { await host.StopAsync(); }
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_http_retry_when_transport_commit_cannot_be_confirmed()
    {
        var f = await Seed();
        var loseAck = false;
        var queue = new Queue(f.Db.Connection, () =>
        {
            if (!loseAck) return;
            loseAck = false;
            throw new TimeoutException();
        });
        var owner = new CommercialIntakeService(queue, Protection(f.Db), f.Source, f.Db.Clock);
        await using var host = await HttpHost(f with { Owner = owner });
        try
        {
            using var client = IntakeTestHost.Client();
            f.Source.OnVerify = () => throw new TimeoutException();
            var input = FixtureBytes("handoff");
            Assert.Equal("""{"status":"RETRY"}"""u8.ToArray(),
                await IntakeTestHost.Post(client, ReceiveUrl, input, HttpStatusCode.ServiceUnavailable));
            Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1"));
            f.Source.OnVerify = null;
            loseAck = true;
            Assert.Equal("""{"status":"RETRY"}"""u8.ToArray(),
                await IntakeTestHost.Post(client, ReceiveUrl, input, HttpStatusCode.ServiceUnavailable));
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1"));
            Assert.Equal("""{"status":"SUCCESS"}"""u8.ToArray(),
                await IntakeTestHost.Post(client, ReceiveUrl, input, HttpStatusCode.Accepted));
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_inbox_v1"));
        }
        finally { await host.StopAsync(); }
    }

    private static async Task<IcCandidatePageV1> Candidates(HttpClient client, IcCandidateQueryV1 query)
    {
        var bytes = await IntakeTestHost.Post(client, IntakeUrl + "query", Data(query));
        using var doc = JsonDocument.Parse(bytes);
        foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray())
            Assert.Equal(["canReadDetail", "locator", "receivedAt", "requestBodyHash", "safeCode", "slotVersion", "state"],
                item.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal).ToArray());
        return JsonSerializer.Deserialize<IcCandidatePageV1>(bytes, CommercialCanonicalV1.Json)!;
    }

    private static async Task<IcContextQueryV1> ReadBlocked(HttpClient client, IcCandidateItemV1 item, string code)
    {
        Assert.True(item.CanReadDetail);
        Assert.Equal(code, item.SafeCode);
        var key = item.Locator;
        var input = new IcDetailQueryV1(key.HandoffId, key.RequestVersion, item.RequestBodyHash);
        var detail = JsonSerializer.Deserialize<IcRequestDetailV1>(await IntakeTestHost.Post(client,
            IntakeUrl + "detail", Data(input)), CommercialCanonicalV1.Json)!;
        Assert.Equal(item.State, detail.RequestState);
        Assert.Equal(key, detail.Locator);
        Assert.Equal(item.ReceivedAt, detail.ReceivedAt);
        Assert.Equal(item.RequestBodyHash, detail.Reference.RequestBodyHash);
        Assert.Equal(["VIEW_HISTORY"], detail.AvailableActions);
        Assert.Contains(code, detail.BlockingCodes);
        var prepare = new IcContextQueryV1(key.HandoffId, key.RequestVersion, detail.Reference);
        CheckProblem(await IntakeTestHost.Post(client, IntakeUrl + "context", Data(prepare),
            HttpStatusCode.PreconditionFailed), 412, "STALE", action: "REFRESH_CONTEXT");
        return prepare;
    }

    [CurrentPermissionPostgresFact]
    public async Task S_candidates_bound_waiter_is_unique_read_only_and_old_reference_expires_on_promotion()
    {
        var f = await Seed();
        var first = await f.Open("handoff");
        var second = FixtureOriginal("handoff-supplement");
        f.Db.Clock.Utc = Start.AddMinutes(3);
        await using var host = await HttpHost(f);
        try
        {
            using var client = IntakeTestHost.Client();
            await IntakeTestHost.Post(client, ReceiveUrl, second.OriginalBytes(), HttpStatusCode.Accepted);
            var filter = Pending with { States = ["WAITING"] };
            var waiting = Assert.Single((await Candidates(client, filter)).Items);
            Assert.Equal("WAITING", waiting.State);
            Assert.Equal(second.BodyHash, waiting.RequestBodyHash);
            Assert.Equal("1", waiting.SlotVersion);
            var old = await ReadBlocked(client, waiting, "WAITING_PREDECESSOR");
            var alias = System.Text.Json.Nodes.JsonNode.Parse(second.OriginalBytes())!;
            alias["eventId"] = Guid.NewGuid();
            await IntakeTestHost.Post(client, ReceiveUrl, Data(alias), HttpStatusCode.Accepted);
            alias["eventId"] = Guid.NewGuid();
            alias["supersession"]!["priorMainReceiptId"] = "OTHER";
            await IntakeTestHost.Post(client, ReceiveUrl, Data(alias), HttpStatusCode.Conflict);
            Assert.Equal(waiting, Assert.Single((await Candidates(client, filter)).Items));
            Assert.Empty((await Candidates(client, filter with { States = ["CONFLICT"] })).Items);
            Assert.Empty((await Candidates(client, filter with { ReceivedTo = waiting.ReceivedAt.AddSeconds(-1) })).Items);
            Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
            f.Source.Legal = ["MAIN-CN-02"];
            Assert.Empty((await Candidates(client, Pending with { States = [] })).Items);
            CheckProblem(await IntakeTestHost.Post(client, IntakeUrl + "detail",
                Data(new IcDetailQueryV1(old.HandoffId, "2", second.BodyHash)), HttpStatusCode.NotFound),
                404, "REQUEST_NOT_AVAILABLE");
            f.Source.Legal = ["MAIN-CN-01"];
            // 按原证据时间恢复前驱，后继在下一次到期领取时提升。
            f.Db.Clock.Utc = Start;
            await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first, true));
            f.Db.Clock.Utc = waiting.ReceivedAt.AddSeconds(1);
            Assert.Equal("RECEIVED", await f.Owner.ResumeWaitingAsync(f.Caller, Guid.Parse(second.Coordinates.EventId)));
            Assert.Empty((await Candidates(client, filter)).Items);
            var current = Assert.Single((await Candidates(client, Pending)).Items);
            Assert.Equal("RECEIVED", current.State);
            Assert.Equal(waiting.RequestBodyHash, current.RequestBodyHash);
            Assert.Equal(waiting.ReceivedAt, current.ReceivedAt);
            CheckProblem(await IntakeTestHost.Post(client, IntakeUrl + "context", Data(old), HttpStatusCode.PreconditionFailed),
                412, "STALE", action: "REFRESH_CONTEXT");
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        }
        finally { await host.StopAsync(); }
    }

    [CurrentPermissionPostgresFact]
    public async Task S_candidates_waiting_and_predecessor_conflict_share_one_stable_position_across_pages()
    {
        var f = await Seed();
        var first = await f.Open("handoff");
        for (var i = 0; i < 29; i++)
            await f.Owner.ReceiveAsync(f.Caller, Variant("MAIN-CN-01", h: Guid.NewGuid()));
        f.Db.Clock.Utc = Start.AddMinutes(3);
        var later = System.Text.Json.Nodes.JsonNode.Parse(FixtureBytes("handoff-supplement"))!;
        later["supersession"]!["priorMainReceiptId"] = "WRONG";
        var bytes = Data(later);
        await using var host = await HttpHost(f);
        try
        {
            using var client = IntakeTestHost.Client();
            await IntakeTestHost.Post(client, ReceiveUrl, bytes, HttpStatusCode.Accepted);
            var all = Pending with { States = [] };
            var firstPage = await Candidates(client, all);
            var next = all with { Cursor = Assert.IsType<string>(firstPage.NextCursor) };
            var last = await Candidates(client, next);
            Assert.Null(last.NextCursor);
            Assert.Single(last.Items);
            var combined = firstPage.Items.Concat(last.Items).ToArray();
            Assert.Equal(31, combined.Select(i => i.Locator).Distinct().Count());
            Assert.Equal("WAITING", combined.First().State);
            Assert.Equal(combined.Skip(1).OrderBy(i => i.Locator.HandoffId).ToArray(), combined.Skip(1).ToArray());
            f.Db.Clock.Utc = Start;
            await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first, true));
            var before = await Candidates(client, all);
            f.Db.Clock.Utc = Start.AddMinutes(4);
            Assert.Equal("PREDECESSOR_CONFLICT", await f.Owner.ResumeWaitingAsync(f.Caller, later["eventId"]!.GetValue<Guid>()));
            CheckProblem(await IntakeTestHost.Post(client, IntakeUrl + "query", Data(all with { Cursor = before.NextCursor }),
                HttpStatusCode.Conflict), 409, "CURSOR_STALE", action: "REFRESH_CONTEXT");
            var conflict = Assert.Single((await Candidates(client, all with { States = ["CONFLICT"] })).Items);
            Assert.Equal(combined[0].Locator, conflict.Locator);
            Assert.Equal("CONFLICT", conflict.State);
            await ReadBlocked(client, conflict, "PREDECESSOR_CONFLICT");
            Assert.Empty((await Candidates(client, all with { States = ["WAITING"] })).Items);
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
        }
        finally { await host.StopAsync(); }
    }

    [CurrentPermissionPostgresFact]
    public async Task S_candidates_first_delivery_after_wrong_predecessor_is_a_bound_conflict_without_effect()
    {
        var f = await Seed();
        var first = await f.Open("handoff");
        await f.Owner.DecideAsync(f.Actor, Guid.NewGuid(), first.EditEtag, Decision(first, true));
        f.Db.Clock.Utc = Start.AddMinutes(4);
        var later = System.Text.Json.Nodes.JsonNode.Parse(FixtureBytes("handoff-supplement"))!;
        later["supersession"]!["priorMainReceiptId"] = "WRONG";
        var bytes = Data(later);
        await using var host = await HttpHost(f);
        try
        {
            using var client = IntakeTestHost.Client();
            for (var i = 0; i < 2; i++)
                await IntakeTestHost.Post(client, ReceiveUrl, bytes, HttpStatusCode.Conflict);
            var item = Assert.Single((await Candidates(client, Pending with { States = ["CONFLICT"] })).Items);
            Assert.Equal(CommercialOriginalV1.Hash(bytes), item.RequestBodyHash);
            await ReadBlocked(client, item, "PREDECESSOR_CONFLICT");
            var query = S13() with { Request = new("COMMERCIAL", first.Locator.HandoffId, "2", item.Locator.IntentDigest) };
            var facts = await f.Owner.InspectAsync(f.Caller, query);
            Assert.Equal("CONFLICT", Assert.Single(facts.Aliases).State);
            Assert.Equal("UNPROVEN", facts.Results.Observation);
            Assert.False(facts.Results.NoEffectProven);
            Assert.Empty(facts.Results.Results);
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_quarantine_v1"));
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1"));
        }
        finally { await host.StopAsync(); }
    }

    [CurrentPermissionPostgresFact]
    public async Task S_candidates_unrooted_delivery_is_hidden_until_verified_resume_under_the_bound_root()
    {
        var f = await Seed();
        f.Db.Clock.Utc = Start.AddMinutes(3);
        var wire = FixtureOriginal("handoff-supplement");
        var source = wire.Coordinates.Source;
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ReceiveAsync(f.Caller, wire.OriginalBytes()));
        var filter = Pending with { States = ["WAITING"] };
        var query = new IcDetailQueryV1(source.HandoffId, "2", wire.BodyHash);
        Assert.Empty((await f.Owner.QueryAsync(f.Actor, filter)).Items);
        Assert.Equal("REQUEST_NOT_AVAILABLE", (await Assert.ThrowsAsync<CommercialProtocolException>(
            () => f.Owner.DetailAsync(f.Actor, query))).Code);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_handoff_v1"));
        await f.Owner.ReceiveAsync(f.Caller, FixtureBytes("handoff"));
        var before = await f.Owner.QueryAsync(f.Actor, filter);
        Assert.Empty(before.Items);
        f.Db.Clock.Utc = f.Db.Clock.Utc.AddSeconds(1);
        Assert.Equal("WAITING_PREDECESSOR", await f.Owner.ResumeWaitingAsync(f.Caller, Guid.Parse(wire.Coordinates.EventId)));
        var after = await f.Owner.QueryAsync(f.Actor, filter);
        Assert.NotEqual(before.QueryGeneration, after.QueryGeneration);
        Assert.Equal(wire.BodyHash, Assert.Single(after.Items).RequestBodyHash);
        f.Source.Visible = Sections[1..];
        var hidden = await f.Owner.DetailAsync(f.Actor, query);
        Assert.Equal("REDACTED", hidden.Requirement.Visibility);
        Assert.Null(hidden.Requirement.Value);
        Assert.DoesNotContain("PREPARE_DECISION", hidden.AvailableActions);
        Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_request_v1 where v=2"));
    }

    [CurrentPermissionPostgresFact]
    public async Task S_detail_hash_conflict_requires_visible_original_and_preserves_command_preconditions()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        var op = Guid.NewGuid();
        var wrong = Data(new IcDetailQueryV1(ctx.Locator.HandoffId, "1", new string('0', 64)));
        await using var host = await HttpHost(f);
        try
        {
            using var client = IntakeTestHost.Client();
            CheckProblem(await IntakeTestHost.Post(client, IntakeUrl + "decisions", Decision(ctx, true),
                HttpStatusCode.PreconditionFailed, "\"changed\"", op), 412, "STALE", op, action: "REFRESH_CONTEXT");
            f.Source.Legal = ["MAIN-CN-02"];
            CheckProblem(await IntakeTestHost.Post(client, IntakeUrl + "detail", wrong, HttpStatusCode.NotFound),
                404, "REQUEST_NOT_AVAILABLE");
            f.Source.Legal = ["MAIN-CN-01"];
            CheckProblem(await IntakeTestHost.Post(client, IntakeUrl + "detail", wrong, HttpStatusCode.Conflict),
                409, "ORIGINAL_REQUEST_CHANGED", action: "REFRESH_CONTEXT");
            Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
        }
        finally { await host.StopAsync(); }
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_http_problems_bind_strong_preconditions_limits_and_current_rights()
    {
        var f = await Seed();
        var context = await f.Open("handoff");
        var op = Guid.NewGuid();
        var body = Decision(context, true);
        await using var host = await HttpHost(f);
        try
        {
            using var client = IntakeTestHost.Client();
            var tag = context.EditEtag;
            async Task Error(int status, string code, string? match, byte[]? input = null, string action = "NONE") =>
                CheckProblem(await IntakeTestHost.Post(client, IntakeUrl + "decisions", input ?? body,
                    (HttpStatusCode)status, match, op), status, code, op, action: action);
            await Error(428, "IF_MATCH_REQUIRED", null, action: "REFRESH_CONTEXT");
            foreach (var bad in new[] { "*", "W/" + tag, tag + ", " + tag, "\"not strong\"" })
                await Error(400, "IF_MATCH_INVALID", bad);
            await Error(412, "STALE", "\"changed\"", action: "REFRESH_CONTEXT");
            await Error(413, "CONTRACT_BODY_SIZE", tag, new byte[256 * 1024 + 1]);
            await Error(422, "COMMAND_INVALID", tag, Decision(context));
            var tooLong = JsonSerializer.Deserialize<IcDecisionV1>(body, CommercialCanonicalV1.Json)! with { Reason = new string('a', 1001) };
            await Error(422, "COMMAND_INVALID", tag, Data(tooLong));
            await Error(400, "CONTRACT_INVALID", tag, "{}"u8.ToArray());
            CheckProblem(await IntakeTestHost.Post(client, IntakeUrl + "detail",
                Data(new IcDetailQueryV1(Guid.NewGuid(), "1", context.Detail.RequestBodyHash)), HttpStatusCode.NotFound),
                404, "REQUEST_NOT_AVAILABLE");
            using var malformed = await client.GetAsync(IntakeUrl + "commands/bad-id");
            CheckProblem(await malformed.Content.ReadAsByteArrayAsync(), 400, "COMMAND_INVALID");
            await ChangeAction(f, "decide");
            await Error(403, "FORBIDDEN", tag);
            Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_command_v1"));
        }
        finally { await host.StopAsync(); }
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_http_unknown_never_retries_or_rejects_and_original_key_recovers()
    {
        var f = await Seed();
        var context = await f.Open("handoff");
        var op = Guid.NewGuid();
        var body = Decision(context, true);
        var attempts = 0;
        f.Source.OnDecision = _ => { attempts++; throw new TimeoutException(); };
        await using var host = await HttpHost(f);
        try
        {
            using var client = IntakeTestHost.Client();
            async Task<IcCommandReadV1> Original() => JsonSerializer.Deserialize<IcCommandReadV1>(
                await client.GetByteArrayAsync(IntakeUrl + "commands/" + op), CommercialCanonicalV1.Json)!;
            async Task<byte[]> Send(byte[] bytes, int status) => await IntakeTestHost.Post(client,
                IntakeUrl + "decisions", bytes, (HttpStatusCode)status, context.EditEtag, op);
            CheckProblem(await Send(body, 503), 503, "OUTCOME_UNKNOWN", op, "UNKNOWN", "QUERY_ORIGINAL");
            Assert.Equal(1, attempts);
            Assert.Equal("IN_PROGRESS", (await Original()).Knowledge);
            Assert.Equal(0, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
            f.Source.OnDecision = null;
            var answer = JsonSerializer.Deserialize<IcReceiptV1>(await Send(body, 200), CommercialCanonicalV1.Json);
            Assert.Equal(answer, (await Original()).Result);
            CheckProblem(await Send(Decision(context), 409), 409, "COMMAND_CONFLICT", op, "COMMITTED", "QUERY_ORIGINAL");
            await ChangeAction(f, "result");
            using var denied = await client.GetAsync(IntakeUrl + "commands/" + op);
            CheckProblem(await denied.Content.ReadAsByteArrayAsync(), 403, "FORBIDDEN", op);
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
        }
        finally { await host.StopAsync(); }
    }
}

public sealed partial class CommercialIntakePostgreSqlTests
{
    [Fact]
    public async Task Revised_auth_missing_identity_uses_closed_problem_before_owner_dispatch()
    {
        var actor = new IcOperatorV1(FixtureTenant, Guid.Empty);
        await using var host = await IntakeTestHost.Start(new(FixtureTenant, "fixture", "crm", Guid.NewGuid(),
            DateTimeOffset.UtcNow.AddMinutes(5)), actor, _ => { });
        try
        {
            using var client = IntakeTestHost.Client();
            CheckProblem(await IntakeTestHost.Post(client, IntakeUrl + "query", Data(Pending),
                HttpStatusCode.Unauthorized), 401, "UNAUTHENTICATED");
        }
        finally { await host.StopAsync(); }
    }

    [CurrentPermissionPostgresFact]
    public async Task Revised_auth_lost_after_commit_reply_is_unknown_until_http_original_read()
    {
        var f = await Seed();
        var ctx = await f.Open("handoff");
        var op = Guid.NewGuid();
        var loseReply = false;
        var attempts = 0;
        f.Source.OnDecision = _ => { attempts++; loseReply = true; return Task.CompletedTask; };
        // 持久事务提交后在释放本次连接时模拟丢答。后续读取使用独立连接。
        var queue = new Queue(f.Db.Connection, () =>
        {
            if (!loseReply) return;
            loseReply = false;
            throw new TimeoutException();
        });
        var owner = new CommercialIntakeService(queue, Protection(f.Db), f.Source, f.Db.Clock);
        await using var host = await HttpHost(f with { Owner = owner });
        try
        {
            using var client = IntakeTestHost.Client();
            var response = await IntakeTestHost.Post(client, IntakeUrl + "decisions", Decision(ctx, true),
                HttpStatusCode.ServiceUnavailable, ctx.EditEtag, op);
            Assert.Equal(1, attempts);
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_decision_v1"));
            CheckProblem(response, 503, "OUTCOME_UNKNOWN", op, "UNKNOWN", "QUERY_ORIGINAL");
            var known = JsonSerializer.Deserialize<IcCommandReadV1>(await client.GetByteArrayAsync(
                IntakeUrl + "commands/" + op), CommercialCanonicalV1.Json)!;
            Assert.Equal("FOUND", known.Knowledge);
            Assert.Equal(op, known.Result!.OperationId);
            Assert.Equal(1, await f.Db.CountAsync("select count(*) from erp_integration.ic_outbox_v1"));
        }
        finally { await host.StopAsync(); }
    }
}
