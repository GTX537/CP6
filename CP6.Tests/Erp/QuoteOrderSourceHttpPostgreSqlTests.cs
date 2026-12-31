using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class OrderSourceHttp(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        internal static async Task<OrderSourceHttp> Start(Harness h, Func<FormalQuoteOwnerV1> owner)
        {
            var url = OwnedHttpPort.Url();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls(url);
            builder.Logging.ClearProviders();
            builder.Services.AddControllers().AddApplicationPart(typeof(QuoteAcceptanceController).Assembly);
            builder.Services.AddAuthorization();
            builder.Services.AddTransient(_ => owner());
            builder.Services.AddSingleton<IPermissionService>(new IntentHttpPermissions(h));
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,
                    h.User.ToString("D"))], "SIMULATED"));
                await next();
            });
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();
            return new(app, new() { BaseAddress = new Uri(url + "/api/main/v1/quotations/") });
        }

        internal async Task<byte[]> Send(Guid key, HttpStatusCode expected, LedgerSample? sample = null,
            QuoteIntentCommandV1? plan = null, object? body = null, string? control = null, string? intent = null,
            string? path = null)
        {
            var target = sample == null ? $"commands/{key:D}" :
                $"{sample.Root.ToString("D").ToUpperInvariant()}/versions/1/{path ?? "order-source-requests"}";
            using var request = new HttpRequestMessage(sample == null ? HttpMethod.Get : HttpMethod.Post, target);
            if (sample != null)
            {
                request.Headers.Add("Idempotency-Key", key.ToString("D").ToUpperInvariant());
                request.Headers.TryAddWithoutValidation("If-Match", control ?? sample.Decision.ControlTag);
                if (path == null) request.Headers.TryAddWithoutValidation("X-Intent-If-Match", intent ?? plan!.Intent.ETag);
                request.Content = JsonContent.Create(body ?? new
                {
                    orderIntentId = plan!.Intent.OrderIntentId.ToString("D").ToUpperInvariant(),
                    planId = plan.Preview!.PlanId
                });
            }
            using var response = await client.SendAsync(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.True(expected == response.StatusCode, $"预期 {(int)expected}，实得 {(int)response.StatusCode}，" +
                (response.IsSuccessStatusCode ? "成功回执" : System.Text.Encoding.UTF8.GetString(bytes)));
            Assert.True(response.Headers.CacheControl?.NoStore);
            return bytes;
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private static async Task<QuoteIntentCommandV1> SourcePlan(FormalQuoteOwnerV1 owner, LedgerSample f,
        string reference = "首批") => await owner.PreviewOrderSource(f.Root, 1,
        await PreviewInput(owner, f, reference), IntentHeaders(Guid.NewGuid()), default);

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_A1_Uses_original_plan_once_and_keeps_the_sales_source_and_adoption()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        f.Offer.Source.Expires = DateTimeOffset.UtcNow.AddMinutes(2);
        var plan = await SourcePlan(owner, f);
        f.Offer.Source.Expires = DateTimeOffset.UtcNow.AddMinutes(10);
        var before = await h.Db.Orders.CountAsync();
        var group = "source_group_" + Guid.NewGuid().ToString("N");
        var member = "source_member_" + Guid.NewGuid().ToString("N");
        var grants = QuoteGroupGrants(group, member) + $" GRANT INSERT ON main_bp.use_receipts TO {group};";
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await db.Database.OpenConnectionAsync();
        var setRole = $"SET ROLE {member}";
        await db.Database.ExecuteSqlRawAsync(setRole);
        var scoped = h with { Db = db };
        await using var api = await OrderSourceHttp.Start(scoped, () => SalesQuote(scoped, f));
        var key = Guid.NewGuid();
        var first = await api.Send(key, HttpStatusCode.OK, f, plan);
        Assert.Equal(first, await api.Send(key, HttpStatusCode.OK));
        Assert.Equal(first, await api.Send(key, HttpStatusCode.OK, f, plan));
        await db.Database.ExecuteSqlRawAsync("RESET ROLE");
        var order = JsonSerializer.Deserialize<JsonElement>(first).GetProperty("data").GetProperty("order");
        var book = await PreviewBook(h, f);
        var claim = Assert.Single(book.Claims);
        Assert.Equal(claim.OrderId, order.GetProperty("orderId").GetGuid());
        Assert.Equal(claim.SourceDigest, order.GetProperty("sourceDigest").GetString());
        Assert.Equal(claim.ReceiptId, order.GetProperty("receiptId").GetGuid());
        Assert.Equal(claim.AllocationId, Assert.Single(book.Set.Allocations).AllocationId);
        Assert.Equal(plan.Preview!.PlanId, claim.PlanId);
        Assert.Equal(2, book.Set.AllocationSetRevision);
        Assert.Equal(before + 1, await h.Db.Orders.CountAsync());
        Assert.Equal(3, await UseReceiptCount(h));
        Assert.Equal("DRAFT", await h.Db.Orders.AsNoTracking().Where(x => x.Id == claim.OrderId)
            .Select(x => x.OrderStatus).SingleAsync());
        var impacts = new QuoteFactImpactV1(h.Db, ScopeEnvironment, new(h.Db, ScopeEnvironment, "REAL", f.Offer.Fixture.Quote.Protection));
        var inventory = await LedgerTransaction(h.Db, () => impacts.Read(f.Decision, default));
        FormalQuoteOwnerV1.CheckAdoptions(inventory, book);
        Assert.Equal(2, inventory.Revision);
        Assert.Equal(claim.OrderId, Assert.Single(inventory.Orders).OrderId);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_B1_Same_gap_waits_for_commit_and_never_silently_reallocates()
    {
        var probe = new IntentProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var first = await SourcePlan(SalesQuote(h, f), f, "订单一");
        var second = await SourcePlan(SalesQuote(h, f), f, "订单二");
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var monitor = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var right = h with { Db = other };
        await using var leftApi = await OrderSourceHttp.Start(h, () => SalesQuote(h, f));
        await using var rightApi = await OrderSourceHttp.Start(right, () => SalesQuote(right, f));
        probe.Hold = true;
        var lead = leftApi.Send(Guid.NewGuid(), HttpStatusCode.OK, f, first);
        Task<byte[]> follow;
        try
        {
            if (await Task.WhenAny(lead, probe.Held.Task) == lead) await lead;
            Assert.False(await monitor.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_sales_order_draft_v1.quote_sources WHERE tenant_id={h.Tenant}) AS "Value"
                """).SingleAsync());
            follow = rightApi.Send(Guid.NewGuid(), HttpStatusCode.PreconditionFailed, f, second);
            await WaitForQuoteWriter(monitor, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "");
        }
        finally { probe.Release.TrySetResult(); }
        await lead;
        Assert.Contains("QUOTE_PREVIEW_ALLOCATION_CHANGED", System.Text.Encoding.UTF8.GetString(await follow));
        var book = await PreviewBook(h, f);
        Assert.Equal(first.Preview!.PlanId, Assert.Single(book.Claims).PlanId);
        Assert.Single(book.Set.Allocations);
        Assert.Equal(3, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_C1_Wrong_targets_cannot_consume_the_plan_or_collide_with_hidden_commands()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var plan = await SourcePlan(owner, f);
        var other = await SourcePlan(owner, f, "另一个意图");
        await using var api = await OrderSourceHttp.Start(h, () => SalesQuote(h, f));
        var key = Guid.NewGuid();
        foreach (var invalid in new[] { "*", "W/" + plan.Intent.ETag, plan.Intent.ETag + "," + plan.Intent.ETag })
            await api.Send(key, HttpStatusCode.BadRequest, f, plan, intent: invalid);
        foreach (var invalid in new[] { "*", "W/" + f.Decision.ControlTag, f.Decision.ControlTag + "," + f.Decision.ControlTag })
            await api.Send(key, HttpStatusCode.BadRequest, f, plan, control: invalid);
        var headers = SourceHeaders(f, plan, key);
        foreach (var invalid in new[] { headers with { IfMatch = [.. headers.IfMatch, .. headers.IfMatch] },
                     headers with { Keys = [.. headers.Keys, .. headers.Keys] }, headers with { Fact = ["*"] },
                     headers with { Intent = [.. headers.Intent, .. headers.Intent] } })
            Assert.Equal(400, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.RequestOrderSource(f.Root, 1, OrderBody(plan), invalid, default))).Status);
        await api.Send(key, HttpStatusCode.PreconditionFailed, f, plan, intent: other.Intent.ETag);
        await api.Send(key, HttpStatusCode.PreconditionFailed, f, plan,
            control: f.Decision.ControlTag.Replace(f.Root.ToString("D"), Guid.NewGuid().ToString("D")));
        await api.Send(f.Decision.CommandKey, HttpStatusCode.Conflict, f, plan);
        await api.Send(plan.CommandKey, HttpStatusCode.Conflict, f, plan);
        Assert.Empty((await PreviewBook(h, f)).Claims);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_C4_Old_preview_rejects_new_input_before_and_after_the_order_with_identical_errors()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var plan = await SourcePlan(SalesQuote(h, f), f);
        await using var api = await OrderSourceHttp.Start(h, () => SalesQuote(h, f));
        var command = Guid.NewGuid();
        var input = new { plan.Intent.OrderIntentId, salesOrganization = "SALES", plan.Preview!.PlanId };
        async Task<byte[]> OldErrors()
        {
            var response = await api.Send(command, HttpStatusCode.BadRequest, f, plan, input, path: "order-source-preview");
            var problem = JsonSerializer.Deserialize<JsonElement>(response);
            // MVC 每次都会产生新的请求跟踪号。比较完整的字段错误正文，状态及缓存头另由 Send 核对。
            var errors = problem.GetProperty("errors");
            Assert.True(errors.TryGetProperty("$.planId", out _));
            return System.Text.Encoding.UTF8.GetBytes(errors.GetRawText());
        }
        var before = await OldErrors();
        var original = await api.Send(command, HttpStatusCode.OK, f, plan);
        Assert.Equal(before, await OldErrors());
        Assert.Equal(original, await api.Send(command, HttpStatusCode.OK));
        Assert.Single((await PreviewBook(h, f)).Claims);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412C2_D4_Http_lost_commit_recovered_read_only_and_not_found_bytes_match()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var plan = await SourcePlan(SalesQuote(h, f), f);
        await using var api = await OrderSourceHttp.Start(h, () => SalesQuote(h, f));
        var key = Guid.NewGuid();
        var absent = await api.Send(key, HttpStatusCode.NotFound);
        var extra = new { plan.Intent.OrderIntentId, plan.Preview!.PlanId, unitPrice = "1" };
        await api.Send(key, HttpStatusCode.BadRequest, f, plan, extra);
        var missing = new { plan.Intent.OrderIntentId, planId = Guid.NewGuid() };
        Assert.Equal(absent, await api.Send(key, HttpStatusCode.NotFound, f, plan, missing));
        probe.Armed = true;
        var unknown = await api.Send(key, HttpStatusCode.ServiceUnavailable, f, plan);
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN", System.Text.Encoding.UTF8.GetString(unknown));
        Assert.Equal(2, probe.Attempts);
        await DropIntentAction(h, "order-source.prepare");
        var original = await api.Send(key, HttpStatusCode.OK);
        Assert.Equal(original, await api.Send(key, HttpStatusCode.OK, f, plan));
        Assert.Equal("COMMITTED", Assert.Single((await PreviewBook(h, f)).Intents).State);
        await DropIntentAction(h, "customer.evidence.read");
        Assert.Equal(absent, await api.Send(key, HttpStatusCode.NotFound));
        Assert.Equal(absent, await api.Send(key, HttpStatusCode.NotFound, f, plan));
        Assert.Equal(absent, await api.Send(Guid.NewGuid(), HttpStatusCode.NotFound));
    }
}
