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
    // 只在隔离库注入。销售组织、动作、字段、来源和审批仍走实际查询。
    private sealed class SimulatedSalesCreation : IQuoteSalesCreationV1
    {
        internal readonly Guid Id = Guid.NewGuid();
        internal readonly DateTimeOffset Until = DateTimeOffset.UtcNow.AddMinutes(43);
        internal Func<QuoteSalesProofV1, QuoteSalesProofV1?>? Change;
        internal Action? BeforeFinal;
        internal int Holds;

        public async Task<QuoteSalesProofV1?> ReadAsync(CP6Context context, NpgsqlTransaction tx,
            QuoteSalesSubjectV1 subject, bool hold, CancellationToken ct)
        {
            Assert.Same(context.Database.GetDbConnection(), tx.Connection);
            Assert.Equal(context.CurrentTenantId, subject.Tenant);
            Assert.Equal(ScopeEnvironment, subject.Environment);
            Assert.Equal("SALES", subject.SalesOrganization);
            if (hold)
            {
                Holds++;
                await context.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock_shared(hashtextextended({subject.IntentId.ToString("D")},0))", ct);
            }
            else BeforeFinal?.Invoke();
            var proof = new QuoteSalesProofV1(subject, SalesOrderDraftOwnerV1.Owner, Id, "1", Digest(subject), Until, true, true);
            return Change == null ? proof : Change(proof);
        }
    }

    private async Task<LedgerSample> PreviewSample(Harness h) => await GrantPreview(h, await IntentSample(h));

    private static async Task<LedgerSample> GrantPreview(Harness h, LedgerSample f)
    {
        await GrantOrderWrites(h);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.preview");
        var department = Guid.NewGuid();
        h.Db.Sys_Depts.Add(new() { Id = department, DeptCode = "SALES", DeptName = "销售部", Path = $"/{department}/" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_order_owner_v1.department_mappings(id,tenant_id,code,department_id,enabled)
            VALUES({Guid.NewGuid()},{h.Tenant},'SALES',{department},true)
            """);
        var q = f.Offer.Fixture.Quote;
        var snapshot = q.Catalog.Capture();
        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var (name, fields) in snapshot.Fields) catalog.RegisterFields(name, fields);
        foreach (var (name, scope) in snapshot.Scopes) catalog.RegisterScope(name, scope.Name, scope.Supports, scope.Default);
        catalog.RegisterScope("order", "销售订单", [1, 2, 3, 4, 5], 2);
        catalog.RegisterFields("order", [new("UnitPrice", "销售单价"), new("Amount", "销售金额")]);
        catalog.Seal();
        return f with { Offer = f.Offer with { Fixture = f.Offer.Fixture with { Quote = q with { Catalog = catalog } } } };
    }

    private static FormalQuoteOwnerV1 PreviewOwner(Harness h, LedgerSample f, SimulatedSalesCreation? sales,
        AssessmentFixture? assessment = null) =>
        DirectOwner(h, f.Offer.Fixture, evidence: f.Offer.Source, assessments: assessment, salesCreation: sales);

    private static async Task<QuoteOrderSourcePreviewInputV1> PreviewInput(FormalQuoteOwnerV1 owner, LedgerSample f,
        string reference = "首批")
    {
        var prepared = await owner.PrepareOrderIntent(f.Root, 1, IntentInput(f, reference), IntentHeaders(Guid.NewGuid()), default);
        return new(prepared.Intent.OrderIntentId, "SALES");
    }

    private static async Task<QuoteOrderBookV1> PreviewBook(Harness h, LedgerSample f) =>
        (await LedgerTransaction(h.Db, () => f.Store(h.Db).Read(f.Root, default)))!;

    [CurrentPermissionPostgresFact]
    public async Task WP0412B3_C1_Two_previews_share_the_gap_and_only_committed_commands_can_be_recovered()
    {
        var probe = new IntentProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var sales = new SimulatedSalesCreation();
        var owner = PreviewOwner(h, f, sales);
        var body = await PreviewInput(owner, f);
        var key = Guid.NewGuid();
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var monitor = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var second = PreviewOwner(h with { Db = other }, f, sales);
        probe.Hold = true;
        var lead = owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(key), default);
        Task<QuoteIntentCommandV1> follow;
        try
        {
            if (await Task.WhenAny(lead, probe.Held.Task) == lead) await lead;
            await using (var tx = await monitor.Database.BeginTransactionAsync())
            {
                Assert.Null(await new MainOwnerOperationJournalV1(monitor).ReadCommitted("Main.Erp.QuoteIntent.v1",
                    QuoteIssueStoreV1.Address(h.User, key), default));
                await tx.RollbackAsync();
            }
            follow = second.PreviewOrderSource(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
            await WaitForQuoteWriter(monitor, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "");
        }
        finally { probe.Release.TrySetResult(); }
        var pair = await Task.WhenAll(lead, follow);
        var first = pair[0].Preview!;
        var next = pair[1].Preview!;
        Assert.NotEqual(first.PlanId, next.PlanId);
        Assert.Equal(Digest(first.Lines), Digest(next.Lines));
        Assert.Equal("0", Assert.Single(Assert.Single(first.Lines).Ranges).From);
        Assert.Equal(f.Seal.Content.Totals.Net, Assert.Single(first.Lines).Net);
        Assert.Equal(Digest(pair[0]), Digest(await owner.RecoverCommand(key, default)));
        Assert.Equal(Digest(pair[0]), Digest(await second.PreviewOrderSource(f.Root, 1, body, IntentHeaders(key), default)));
        var book = await PreviewBook(h, f);
        Assert.Equal(2, book.Previews.Length);
        Assert.Equal("PREPARED", Assert.Single(book.Intents).State);
        Assert.Empty(book.Claims);
        Assert.Empty(book.Set.Allocations);
        Assert.Equal(1, book.Set.AllocationSetRevision);
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_sales_order_draft_v1.roots WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
        var command = IntentApi(owner, key);
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(command,
            await command.PrepareIntent(f.Root, 1, IntentInput(f), default), 409));
        var old = IntentApi(owner, f.Decision.CommandKey);
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(old, await old.PreviewOrderSource(f.Root, 1, body, default), 409));
        await DropIntentAction(h, "order-source.preview");
        Assert.Equal(Digest(pair[0]), Digest(await owner.RecoverCommand(key, default)));
        var denied = IntentApi(owner, Guid.NewGuid());
        AcceptanceRefusal(denied, await denied.PreviewOrderSource(f.Root, 1, body, default), 404);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B3_D1_Correction_then_prepare_uses_new_evidence_and_invalidates_old_plan()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var assessments = new AssessmentFixture();
        var sales = new SimulatedSalesCreation();
        var owner = PreviewOwner(h, f, sales, assessments);
        var old = await PreviewInput(owner, f);
        var receipt = await owner.PreviewOrderSource(f.Root, 1, old, IntentHeaders(Guid.NewGuid()), default);
        var plan = receipt.Preview!;
        var query = assessments.Prepare(f.Offer, f.Decision, f.Decision.Fact, true);
        var replacement = await Correct(owner, await CorrectionPlan(owner, f.Decision, query));
        var next = await PreviewInput(owner, f, "换证后另批");
        var api = IntentApi(owner, Guid.NewGuid());
        Assert.Contains("QUOTE_PREVIEW_FACT_CHANGED", AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1,
            old with { ExpectedPlanId = plan.PlanId }, default), 412));
        var second = await owner.PreviewOrderSource(f.Root, 1, next, IntentHeaders(Guid.NewGuid()), default);
        var book = await PreviewBook(h, f);
        Assert.Equal(2, book.Previews.Length);
        var current = book.Previews.Single(p => p.PlanId == second.Preview!.PlanId);
        Assert.Equal(replacement.Fact.Digest, current.Expected.FactDigest);
        Assert.Equal(2, current.Expected.FactRevision);
        Assert.Equal(replacement.RootRevision, current.Expected.RootRevision);
        Assert.Equal(Digest(receipt), Digest(await owner.RecoverCommand(receipt.CommandKey, default)));
        await h.Db.Sys_Users.Where(u => u.Id == f.Offer.Fixture.Quote.Reviewer)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Enable, false));
        var check = next with { ExpectedPlanId = current.PlanId };
        Assert.Contains("QUOTE_APPROVER_DISABLED", AcceptanceRefusal(api,
            await api.PreviewOrderSource(f.Root, 1, check, default), 409));
        Assert.Equal(2, (await PreviewBook(h, f)).Previews.Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B3_D2_Missing_or_changing_participants_and_last_audit_leave_no_plan()
    {
        var audit = new IntentProbe();
        await using var h = await Seed(audit);
        var f = await PreviewSample(h);
        var sales = new SimulatedSalesCreation();
        var owner = PreviewOwner(h, f, sales);
        var body = await PreviewInput(owner, f);
        var api = IntentApi(owner, Guid.NewGuid());
        async Task Denied(string code, int status = 503) =>
            Assert.Contains(code, AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, body, default), status));
        f.Offer.Source.Held = false;
        await Denied("LOCK_PLAN_UNPROVEN");
        f.Offer.Source.Held = true;
        sales.Change = p => { f.Offer.Source.Authorized = false; return p; };
        await Denied("CUSTOMER_EVIDENCE_CHANGED", 412);
        f.Offer.Source.Authorized = true;
        sales.Change = null;
        sales.BeforeFinal = () => sales.Change = p => p with { Version = "2" };
        await Denied("QUOTE_SALES_CREATION_CHANGED", 412);
        sales.BeforeFinal = null;
        sales.Change = null;
        audit.FailAudit = true;
        await Denied("AUDIT_UNAVAILABLE");
        audit.FailAudit = false;
        Assert.Empty((await PreviewBook(h, f)).Previews);
        var retry = AcceptanceData<QuoteIntentCommandV1>(api, await api.PreviewOrderSource(f.Root, 1, body, default));
        Assert.NotNull(retry.Preview);
        Assert.Single((await PreviewBook(h, f)).Previews);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B3_D3_Http_member_denies_missing_gate_and_hides_subkeys_and_fields_byte_for_byte()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var body = await PreviewInput(PreviewOwner(h, f, null), f);
        var group = "preview_group_" + Guid.NewGuid().ToString("N");
        var member = "preview_member_" + Guid.NewGuid().ToString("N");
        await h.Db.Database.ExecuteSqlRawAsync(QuoteGroupGrants(group, member));
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await db.Database.OpenConnectionAsync();
        var role = $"SET ROLE {member}";
        await db.Database.ExecuteSqlRawAsync(role);
        try
        {
            var scoped = h with { Db = db };
            var url = OwnedHttpPort.Url();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls(url);
            builder.Logging.ClearProviders();
            builder.Services.AddControllers().AddApplicationPart(typeof(QuoteAcceptanceController).Assembly);
            builder.Services.AddAuthorization();
            SimulatedSalesCreation? sales = null;
            builder.Services.AddTransient(_ => PreviewOwner(scoped, f, sales));
            builder.Services.AddSingleton<IPermissionService>(new IntentHttpPermissions(scoped));
            await using var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,
                    h.User.ToString("D"))], "SIMULATED"));
                await next();
            });
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(url + "/api/main/v1/quotations/") };
            var key = Guid.NewGuid();
            var root = f.Root.ToString("D").ToUpperInvariant();
            var uri = $"{root}/versions/1/order-source-preview";
            var original = $"commands/{key:D}";
            async Task<byte[]> Send(string route, HttpStatusCode expected, object? input = null, Guid? command = null)
            {
                using var request = new HttpRequestMessage(input == null ? HttpMethod.Get : HttpMethod.Post, route);
                if (input != null)
                {
                    request.Headers.Add("Idempotency-Key", (command ?? key).ToString("D").ToUpperInvariant());
                    request.Content = JsonContent.Create(input);
                }
                using var response = await client.SendAsync(request);
                Assert.Equal(expected, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                return await response.Content.ReadAsByteArrayAsync();
            }
            await Send(uri, HttpStatusCode.BadRequest, new { body.OrderIntentId, body.SalesOrganization, amount = "1" });
            var missing = await Send(uri, HttpStatusCode.NotFound, body with { OrderIntentId = Guid.NewGuid() });
            Assert.Equal(missing, await Send(uri.Replace("/1/", "/2/"), HttpStatusCode.NotFound, body));
            Assert.Equal(missing, await Send(uri.Replace(root, Guid.NewGuid().ToString()), HttpStatusCode.NotFound, body));
            Assert.Equal(missing, await Send(uri, HttpStatusCode.NotFound, body with { ExpectedPlanId = Guid.NewGuid() }));
            Assert.Equal(missing, await Send(uri, HttpStatusCode.NotFound, body with { SalesOrganization = "OTHER" }));
            var blocked = JsonSerializer.Deserialize<JsonElement>(await Send(uri, HttpStatusCode.ServiceUnavailable, body));
            Assert.Equal("QUOTE_SALES_CREATION_UNPROVEN", blocked.GetProperty("code").GetString());
            Assert.Contains("销售", blocked.GetProperty("message").GetString());
            Assert.True(blocked.GetProperty("noEffectProven").GetBoolean());
            Assert.Equal(missing, await Send(original, HttpStatusCode.NotFound));
            Assert.Empty((await PreviewBook(h, f)).Previews);
            sales = new();
            var receipt = await Send(uri, HttpStatusCode.OK, new {
                orderIntentId = body.OrderIntentId.ToString("D").ToUpperInvariant(), body.SalesOrganization });
            Assert.Equal(receipt, await Send(original, HttpStatusCode.OK));
            Assert.Equal(receipt, await Send(uri, HttpStatusCode.OK, body));
            Assert.Equal(1, sales.Holds);
            var result = JsonSerializer.Deserialize<JsonElement>(receipt).GetProperty("data")
                .Deserialize<QuoteIntentCommandV1>(JsonSerializerOptions.Web)!;
            var check = body with { ExpectedPlanId = result.Preview!.PlanId };
            await Send(uri, HttpStatusCode.Conflict, check);
            await Send(uri, HttpStatusCode.OK, check, Guid.NewGuid());
            h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "order", FieldName = "UnitPrice", Access = 3 });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
            Assert.Equal(missing, await Send(uri, HttpStatusCode.NotFound, check, Guid.NewGuid()));
            Assert.Equal(missing, await Send(uri, HttpStatusCode.NotFound, check));
            Assert.Equal(missing, await Send(original, HttpStatusCode.NotFound));
            Assert.Equal(2, (await PreviewBook(h, f)).Previews.Length);
            await app.StopAsync();
        }
        finally { await db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B3_D4_Serialization_and_lost_commit_recover_once_and_cancel_prevents_reuse()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var owner = PreviewOwner(h, f, new());
        var body = await PreviewInput(owner, f);
        var key = Guid.NewGuid();
        var api = IntentApi(owner, key);
        probe.Armed = true;
        var problem = AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, body, default), 503);
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN", problem);
        Assert.DoesNotContain("noEffectProven", problem);
        Assert.Equal(2, probe.Attempts);
        var original = Assert.IsType<QuoteIntentCommandV1>(await owner.RecoverCommand(key, default));
        Assert.Single((await PreviewBook(h, f)).Previews);
        await owner.CancelOrderIntent(f.Root, body.OrderIntentId, new("不再转单"),
            IntentHeaders(Guid.NewGuid(), original.Intent.ETag), default, new IntentProof());
        Assert.Equal(Digest(original), Digest(await owner.RecoverCommand(key, default)));
        var next = IntentApi(owner, Guid.NewGuid());
        Assert.Contains("QUOTE_INTENT_NOT_PREPARED", AcceptanceRefusal(next,
            await next.PreviewOrderSource(f.Root, 1, body with { ExpectedPlanId = original.Preview!.PlanId }, default), 409));
        Assert.Single((await PreviewBook(h, f)).Previews);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B3_D5_Bound_control_source_writer_and_restored_department_require_new_preview()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var sales = new SimulatedSalesCreation();
        var owner = PreviewOwner(h, f, sales);
        var body = await PreviewInput(owner, f);
        var api = IntentApi(owner, Guid.NewGuid());
        var tag = f.Decision.ControlTag;
        api.Request.Headers.IfMatch = tag.Replace(f.Root.ToString("D"), Guid.NewGuid().ToString("D"));
        Assert.Contains("QUOTE_STALE", AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, body, default), 412));
        foreach (var invalid in new[] { "*", "W/" + tag, tag + "," + tag })
        {
            api.Request.Headers.IfMatch = invalid;
            AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, body, default), 400);
        }
        api.Request.Headers.IfMatch = new[] { tag, tag };
        AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, body, default), 400);
        api.Request.Headers.IfMatch = tag;
        var first = AcceptanceData<QuoteIntentCommandV1>(api, await api.PreviewOrderSource(f.Root, 1, body, default));
        var check = body with { ExpectedPlanId = first.Preview!.PlanId };
        var next = IntentApi(owner, Guid.NewGuid());
        foreach (var enabled in new[] { false, true })
        {
            Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_order_owner_v1.department_mappings SET enabled={enabled}
                WHERE tenant_id={h.Tenant} AND code='SALES'
                """));
            var result = await next.PreviewOrderSource(f.Root, 1, check, default);
            if (enabled) Assert.Contains("QUOTE_PREVIEW_AUTHORITY_CHANGED", AcceptanceRefusal(next, result, 412));
            else AcceptanceRefusal(next, result, 404);
        }
        await h.Db.Database.OpenConnectionAsync();
        await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var monitor = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var tx = await writer.Database.BeginTransactionAsync();
        var host = f.Offer.Fixture.Quote.Host;
        await host.Lock(writer, default);
        var pending = next.PreviewOrderSource(f.Root, 1, body, default);
        await WaitForQuoteWriter(monitor, ((NpgsqlConnection)writer.Database.GetDbConnection()).ProcessID,
            ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID, "advisory");
        host.IsCurrent = false;
        await tx.CommitAsync();
        Assert.Contains("QUOTE_SOURCE_STALE", AcceptanceRefusal(next, await pending, 412));
        Assert.Equal(1, sales.Holds);
        Assert.Single((await PreviewBook(h, f)).Previews);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B3_D6_Sales_denial_is_distinct_from_missing_proof_and_expiry()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var sales = new SimulatedSalesCreation();
        var owner = PreviewOwner(h, f, sales);
        var input = await PreviewInput(owner, f);
        var api = IntentApi(owner, Guid.NewGuid());
        async Task Refusal(Func<QuoteSalesProofV1, QuoteSalesProofV1?> change, int status, string code)
        {
            sales.Change = change;
            var result = AcceptanceRefusal(api, await api.PreviewOrderSource(f.Root, 1, input, default), status);
            Assert.Contains(code, result);
            Assert.Contains("noEffectProven", result);
        }
        await Refusal(_ => null, 503, "QUOTE_SALES_CREATION_UNPROVEN");
        await Refusal(p => p with { Owner = "Main.QTN", Eligible = false }, 503, "QUOTE_SALES_CREATION_UNPROVEN");
        await Refusal(p => p with { ValidUntil = f.Decision.RecordedAt }, 412, "QUOTE_SALES_CREATION_EXPIRED");
        await Refusal(p => p with { Eligible = false }, 409, "QUOTE_SALES_CREATION_DENIED");
        Assert.Empty((await PreviewBook(h, f)).Previews);
    }
}
